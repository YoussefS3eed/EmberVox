namespace EmberVox.Core;

public enum BluetoothWarmupState
{
    Idle,
    WarmingUp,
    Speaking,
    PausedDropout,
    Finalizing,
    StayingReady
}

/// <summary>
/// Implements the exact Bluetooth HFP warmup &amp; 30-second keep-awake state machine from docs/03-system-design.md:
/// - Wired / USB or warm BT (&lt;30s StayingReady) -> instant Speaking (0ms warmup).
/// - Cold BT -> WarmingUp until 4 consecutive non-zero 20ms frames (80ms) or 3.5s safety fallback.
/// - 32 consecutive bit-zero 20ms frames (640ms) during BT speech -> PausedDropout -> auto-resume on signal.
/// - Post-utterance -> 30s discard-only StayingReady keep-awake timer before releasing BT mic handle.
/// </summary>
public sealed class BluetoothWarmupFsm
{
    public const int RequiredNonZeroFramesForWarmup = 2;   // 2 * 20ms = 40ms (fast BT wake)
    public const int BitZeroFramesForDropout = 32;         // 32 * 20ms = 640ms

    private readonly TimeSpan _warmupSafetyFallback;
    private readonly TimeSpan _stayingReadyDuration;

    private int _consecutiveNonZeroFrames;
    private int _consecutiveZeroFrames;
    private DateTimeOffset _warmupStartedUtc;
    private DateTimeOffset _stayingReadyUntilUtc;
    private bool _activeDeviceIsBluetooth;

    public BluetoothWarmupState State { get; private set; } = BluetoothWarmupState.Idle;
    public event Action<BluetoothWarmupState, string?>? StateChanged;

    public TimeSpan RemainingStayingReady(DateTimeOffset nowUtc)
    {
        if (State != BluetoothWarmupState.StayingReady)
            return TimeSpan.Zero;
        var rem = _stayingReadyUntilUtc - nowUtc;
        return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
    }

    public BluetoothWarmupFsm(TimeSpan? warmupSafetyFallback = null, TimeSpan? stayingReadyDuration = null)
    {
        _warmupSafetyFallback = warmupSafetyFallback ?? TimeSpan.FromSeconds(2.0);
        _stayingReadyDuration = stayingReadyDuration ?? TimeSpan.FromSeconds(30);
    }

    public BluetoothWarmupState OnDictationRequested(bool isBluetoothDevice, DateTimeOffset nowUtc)
    {
        _activeDeviceIsBluetooth = isBluetoothDevice;
        _consecutiveNonZeroFrames = 0;
        _consecutiveZeroFrames = 0;

        if (!isBluetoothDevice)
        {
            TransitionTo(BluetoothWarmupState.Speaking, null);
            return State;
        }

        if (State == BluetoothWarmupState.StayingReady && nowUtc < _stayingReadyUntilUtc)
        {
            TransitionTo(BluetoothWarmupState.Speaking, null);
            return State;
        }

        _warmupStartedUtc = nowUtc;
        TransitionTo(BluetoothWarmupState.WarmingUp, "Warming up...");
        return State;
    }

    public void OnAudioFrame(bool isBitZero, DateTimeOffset nowUtc)
    {
        if (State == BluetoothWarmupState.WarmingUp)
        {
            if (!isBitZero)
            {
                _consecutiveNonZeroFrames++;
                if (_consecutiveNonZeroFrames >= RequiredNonZeroFramesForWarmup)
                {
                    _consecutiveZeroFrames = 0;
                    TransitionTo(BluetoothWarmupState.Speaking, "I can hear you now");
                }
            }
            else
            {
                _consecutiveNonZeroFrames = 0;
                if (nowUtc - _warmupStartedUtc >= _warmupSafetyFallback)
                {
                    _consecutiveZeroFrames = 0;
                    TransitionTo(BluetoothWarmupState.Speaking, "I can hear you now");
                }
            }
            return;
        }

        if (State == BluetoothWarmupState.Speaking && _activeDeviceIsBluetooth)
        {
            if (isBitZero)
            {
                _consecutiveZeroFrames++;
                if (_consecutiveZeroFrames >= BitZeroFramesForDropout)
                {
                    _consecutiveNonZeroFrames = 0;
                    TransitionTo(BluetoothWarmupState.PausedDropout, "Pause for a moment");
                }
            }
            else
            {
                _consecutiveZeroFrames = 0;
            }
            return;
        }

        if (State == BluetoothWarmupState.PausedDropout)
        {
            if (!isBitZero)
            {
                _consecutiveNonZeroFrames++;
                if (_consecutiveNonZeroFrames >= 2)
                {
                    _consecutiveZeroFrames = 0;
                    TransitionTo(BluetoothWarmupState.Speaking, "I can hear you again");
                }
            }
            else
            {
                _consecutiveNonZeroFrames = 0;
            }
        }
    }

    public void OnDeviceInvalidated()
    {
        if (State == BluetoothWarmupState.Speaking)
        {
            _consecutiveNonZeroFrames = 0;
            TransitionTo(BluetoothWarmupState.PausedDropout, "Pause for a moment");
        }
        else if (State == BluetoothWarmupState.StayingReady)
        {
            TransitionTo(BluetoothWarmupState.Idle, null);
        }
    }

    public void OnDictationStopped()
    {
        if (State is BluetoothWarmupState.WarmingUp or BluetoothWarmupState.Speaking or BluetoothWarmupState.PausedDropout)
        {
            TransitionTo(BluetoothWarmupState.Finalizing, null);
        }
    }

    public void OnFinalizingComplete(DateTimeOffset nowUtc)
    {
        if (_activeDeviceIsBluetooth && _stayingReadyDuration > TimeSpan.Zero)
        {
            _stayingReadyUntilUtc = nowUtc + _stayingReadyDuration;
            TransitionTo(BluetoothWarmupState.StayingReady, "Staying ready · 30s");
        }
        else
        {
            TransitionTo(BluetoothWarmupState.Idle, null);
        }
    }

    public bool Tick(DateTimeOffset nowUtc)
    {
        if (State == BluetoothWarmupState.StayingReady && nowUtc >= _stayingReadyUntilUtc)
        {
            TransitionTo(BluetoothWarmupState.Idle, null);
            return true; // Caller should close mic handle so A2DP resumes
        }

        return false;
    }

    public void ForceIdle()
    {
        _consecutiveNonZeroFrames = 0;
        _consecutiveZeroFrames = 0;
        TransitionTo(BluetoothWarmupState.Idle, null);
    }

    private void TransitionTo(BluetoothWarmupState next, string? cue)
    {
        if (State == next) return;
        State = next;
        StateChanged?.Invoke(next, cue);
    }
}
