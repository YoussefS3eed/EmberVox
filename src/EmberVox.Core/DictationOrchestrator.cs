using EmberVox.Platform.Abstractions;
using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using EmberVox.Storage;

namespace EmberVox.Core;

public sealed class DictationOrchestrator : IAsyncDisposable
{
    private readonly IAudioCaptureService _audio;
    private readonly IGlobalHotkeyService _hotkeys;
    private readonly ITextInjectionService _injector;
    private readonly EncryptedHistoryStore _store;
    private readonly Func<HybridDictationRouter> _routerFactory;
    private readonly Func<EmberVoxSettings> _getSettings;
    private readonly Func<IReadOnlyList<VocabEntry>> _getVocab;

    private readonly BluetoothWarmupFsm _fsm = new();
    private readonly object _bufferLock = new();
    private readonly List<float> _recordedSamples = new(16000 * 30);
    private readonly System.Threading.Timer _keepAwakeTimer;

    private bool _isCapturingSpeech;
    private bool _isHandsFree;
    private DateTimeOffset _sessionStartUtc;
    private DateTimeOffset _lastVoiceActivityUtc;
    private string _activeAppName = "Desktop";
    private nint _targetHwnd;
    private float _maxSessionRms;
    private CancellationTokenSource? _activeTranscribeCts;

    public BluetoothWarmupState CurrentState => _fsm.State;
    public bool IsHandsFree => _isHandsFree;

    public event Action<BluetoothWarmupState, string?, bool>? PillStateChanged;
    public event Action<float>? LiveRmsUpdated;
    public event Action<StoredDictationRecord>? DictationCompleted;
    public event Action? DictationDoneFlash;
    public event Action? DictationNothingHeard;
    public event Action? DictationDiscarded;
    public event Action<bool>? DictationGestureObserved;
    public event Action? WriteModeToggleRequested;
    public event Action<string>? StatusNotification;

    public DictationOrchestrator(
        IAudioCaptureService audio,
        IGlobalHotkeyService hotkeys,
        ITextInjectionService injector,
        EncryptedHistoryStore store,
        Func<HybridDictationRouter> routerFactory,
        Func<EmberVoxSettings> getSettings,
        Func<IReadOnlyList<VocabEntry>> getVocab)
    {
        _audio = audio;
        _hotkeys = hotkeys;
        _injector = injector;
        _store = store;
        _routerFactory = routerFactory;
        _getSettings = getSettings;
        _getVocab = getVocab;

        _fsm.StateChanged += (state, cue) => PillStateChanged?.Invoke(state, cue, false);
        _hotkeys.HotkeyTriggered += OnHotkeyTriggered;
        _audio.FrameCaptured += OnAudioFrameCaptured;
        _audio.DeviceStateChanged += OnAudioDeviceStateChanged;

        _keepAwakeTimer = new System.Threading.Timer(OnKeepAwakeTick, null, 1000, 1000);
    }

    public HotkeyRegistrationResult Start() => _hotkeys.Start();

    public async Task BeginDictationAsync(bool handsFree = false)
    {
        if (_isCapturingSpeech) return;

        _isHandsFree = handsFree;
        _sessionStartUtc = DateTimeOffset.UtcNow;
        _lastVoiceActivityUtc = _sessionStartUtc;
        _maxSessionRms = 0f;
        // Capture target window BEFORE showing floating pill so focus can always be preserved/restored!
        _targetHwnd = _injector.CaptureForegroundWindow();
        _activeAppName = _injector.GetActiveApplicationContext()?.AppName ?? "Desktop";

        lock (_bufferLock) { _recordedSamples.Clear(); }

        var settings = _getSettings();
        // Use cached device list first (never block hotkey path on slow COM enumeration)
        var device = _audio.ActiveDevice ?? FindTargetDevice(settings.SelectedMicDeviceId);
        var isBt = device?.IsBluetooth ?? false;

        _isCapturingSpeech = true;
        DictationGestureObserved?.Invoke(handsFree);
        var initialState = _fsm.OnDictationRequested(isBt, _sessionStartUtc);
        if (initialState == BluetoothWarmupState.Speaking && handsFree)
            PillStateChanged?.Invoke(initialState, "Hands-free · press again or Esc", false);

        AppLogger.Info("Dictation", $"Begin (handsFree={handsFree}, bt={isBt}, app={_activeAppName})");

        try
        {
            if (!_audio.IsCapturing)
            {
                // Run WASAPI COM open off the caller/UI thread so UI never freezes
                var targetId = device?.Id ?? settings.SelectedMicDeviceId;
                await Task.Run(() => _audio.StartCaptureAsync(targetId, new AudioCaptureOptions(16000, 1, 20, false))).ConfigureAwait(false);
            }
            else
            {
                _audio.SetDiscardOnly(false);
            }
        }
        catch (Exception ex)
        {
            _isCapturingSpeech = false;
            _fsm.ForceIdle();
            AppLogger.Error("Dictation", "Failed to start audio capture", ex);
            PillStateChanged?.Invoke(BluetoothWarmupState.Idle, $"Mic error: {ex.Message}", true);
            StatusNotification?.Invoke($"Microphone unavailable: {ex.Message}");
        }
    }

    public async Task CancelDictationAsync()
    {
        if (!_isCapturingSpeech) return;
        _isCapturingSpeech = false;
        _isHandsFree = false;
        _hotkeys.ForceReleaseHandsFree();
        _activeTranscribeCts?.Cancel();
        lock (_bufferLock) { _recordedSamples.Clear(); }
        _audio.SetDiscardOnly(true);
        DictationDiscarded?.Invoke();
        _fsm.ForceIdle();
        await Task.CompletedTask;
    }

    public async Task FinishDictationAsync()
    {
        if (!_isCapturingSpeech) return;
        _isCapturingSpeech = false;
        _isHandsFree = false;
        _fsm.OnDictationStopped();
        _audio.SetDiscardOnly(true);

        float[] samples;
        lock (_bufferLock)
        {
            samples = _recordedSamples.ToArray();
            _recordedSamples.Clear();
        }

        var durationMs = Math.Max(0, (int)(DateTimeOffset.UtcNow - _sessionStartUtc).TotalMilliseconds);
        if (samples.Length < 2400 || _maxSessionRms < 0.010f) // < 150ms or pure silence
        {
            DictationNothingHeard?.Invoke();
            _fsm.OnFinalizingComplete(DateTimeOffset.UtcNow);
            return;
        }

        // Trim leading/trailing silence (preserving 120ms padding) to cut payload & latency
        var trimmed = WavAudioCodec.TrimSilence(samples, 16000, rmsThreshold: 0.008f, paddingMs: 120);
        if (trimmed.Length < 2400)
        {
            DictationNothingHeard?.Invoke();
            _fsm.OnFinalizingComplete(DateTimeOffset.UtcNow);
            return;
        }

        var wavBytes = WavAudioCodec.EncodeFloat32ToWav16(trimmed, 16000);
        var settings = _getSettings();
        var vocab = _getVocab();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _activeTranscribeCts = cts;

        try
        {
            var router = _routerFactory();
            var sttReq = new SttRequest(
                WriteMode: settings.WriteMode,
                Vocabulary: vocab,
                ActiveAppName: _activeAppName);

            var routeResult = await router.TranscribeAndRewriteAsync(trimmed, wavBytes, sttReq, cts.Token).ConfigureAwait(false);
            var finalText = routeResult.FinalText;

            // If Stage 2 LLM did not run (and Stage 1 was not single-pass rewrite), apply deterministic vocab rules locally
            if (routeResult.RewriteResult is null && !routeResult.SttResult.SinglePassHandledRewrite && !string.IsNullOrWhiteSpace(finalText))
            {
                finalText = DeterministicContextVocabProcessor.Apply(finalText, vocab);
            }

            if (!string.IsNullOrWhiteSpace(routeResult.FallbackReason))
                StatusNotification?.Invoke(routeResult.FallbackReason);

            if (string.IsNullOrWhiteSpace(finalText))
            {
                DictationNothingHeard?.Invoke();
                return;
            }

            await _injector.InjectTextAsync(finalText, targetWindowHandle: _targetHwnd, ct: cts.Token).ConfigureAwait(false);

            var stored = await _store.AddDictationAsync(
                transcript: finalText,
                rawTranscript: routeResult.SttResult.Text,
                durationMs: durationMs,
                fillersCleaned: routeResult.FillersCleaned,
                writeMode: settings.WriteMode,
                detectedLanguage: routeResult.RewriteResult?.DetectedLanguage ?? routeResult.SttResult.DetectedLanguage,
                providerId: routeResult.SttResult.ProviderId,
                targetAppName: _activeAppName,
                wavRecordingBytes: wavBytes,
                usedOfflineFallback: routeResult.UsedOfflineFallback,
                recordingsKeptDays: settings.RecordingsKeptDays,
                ct: CancellationToken.None).ConfigureAwait(false);

            DictationCompleted?.Invoke(stored);
            DictationDoneFlash?.Invoke();
        }
        catch (OperationCanceledException)
        {
            StatusNotification?.Invoke("Dictation cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Dictation", "Transcription pipeline failed", ex);
            StatusNotification?.Invoke($"Transcription failed: {ex.Message}");
        }
        finally
        {
            _fsm.OnFinalizingComplete(DateTimeOffset.UtcNow);
        }
    }

    private void OnHotkeyTriggered(object? sender, HotkeyEventArgs e)
    {
        switch (e.Kind)
        {
            case HotkeyTriggerKind.HoldPressed:
                _ = BeginDictationAsync(handsFree: false);
                break;
            case HotkeyTriggerKind.HoldReleased:
                _ = FinishDictationAsync();
                break;
            case HotkeyTriggerKind.HandsFreeStarted:
                _ = BeginDictationAsync(handsFree: true);
                break;
            case HotkeyTriggerKind.HandsFreeStopped:
                _ = FinishDictationAsync();
                break;
            case HotkeyTriggerKind.CancelPressed:
                _ = CancelDictationAsync();
                break;
            case HotkeyTriggerKind.WriteModeTogglePressed:
                WriteModeToggleRequested?.Invoke();
                break;
        }
    }

    private void OnAudioFrameCaptured(object? sender, AudioFrameEventArgs e)
    {
        if (!_isCapturingSpeech) return;

        var now = e.TimestampUtc;
        _fsm.OnAudioFrame(e.IsBitZero, now);
        LiveRmsUpdated?.Invoke(e.Rms);
        if (e.Rms > _maxSessionRms)
            _maxSessionRms = e.Rms;

        if (e.Rms > 0.015f)
            _lastVoiceActivityUtc = now;

        if (_fsm.State == BluetoothWarmupState.Speaking)
        {
            lock (_bufferLock)
            {
                // Cap single utterance at 10 minutes (9,600,000 samples)
                if (_recordedSamples.Count + e.Count <= 16000 * 600)
                {
                    for (int i = 0; i < e.Count; i++)
                        _recordedSamples.Add(e.Samples[i]);
                }
            }
        }

        // Hands-free auto-stop after 1 minute of silence or 10 minutes max
        if (_isHandsFree && (now - _lastVoiceActivityUtc >= TimeSpan.FromMinutes(1) || now - _sessionStartUtc >= TimeSpan.FromMinutes(10)))
        {
            _hotkeys.ForceReleaseHandsFree();
            _ = FinishDictationAsync();
        }
    }

    private void OnAudioDeviceStateChanged(object? sender, AudioDeviceStateChangedEventArgs e)
    {
        if (e.IsInvalidated)
            _fsm.OnDeviceInvalidated();
    }

    private void OnKeepAwakeTick(object? state)
    {
        var shouldClose = _fsm.Tick(DateTimeOffset.UtcNow);
        if (shouldClose && !_isCapturingSpeech && _audio.IsCapturing)
        {
            _ = _audio.StopCaptureAsync();
        }
    }

    private AudioInputDevice? FindTargetDevice(string? deviceId)
    {
        var devices = _audio.EnumerateDevices();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var match = devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return _audio.GetDefaultDevice();
    }

    public async ValueTask DisposeAsync()
    {
        _keepAwakeTimer.Dispose();
        _hotkeys.HotkeyTriggered -= OnHotkeyTriggered;
        _audio.FrameCaptured -= OnAudioFrameCaptured;
        _audio.DeviceStateChanged -= OnAudioDeviceStateChanged;
        _hotkeys.Dispose();
        await _audio.DisposeAsync().ConfigureAwait(false);
    }
}
