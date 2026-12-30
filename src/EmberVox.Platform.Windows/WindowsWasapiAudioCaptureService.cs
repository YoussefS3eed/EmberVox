using EmberVox.Core;
using EmberVox.Platform.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace EmberVox.Platform.Windows;

/// <summary>
/// Real Windows WASAPI audio capture resampled cleanly to 16 kHz, 1ch Mono, Float32.
/// Supports Bluetooth HFP detection and 30s discard-only keep-awake stream hold.
/// </summary>
public sealed class WindowsWasapiAudioCaptureService : IAudioCaptureService
{
    private const int TargetSampleRate = 16000;
    private const int FrameSamples = 320; // 20ms @ 16kHz

    private readonly object _lock = new();
    private readonly List<float> _resampleBuffer = new(2048);
    private WasapiCapture? _capture;
    private WasapiOut? _btScoKeepAliveRender;
    private IWaveProvider? _silenceProvider;
    private double _resamplePhase;
    private float _prevSample;
    private volatile bool _isCapturing;
    private volatile bool _isDiscardOnly;
    private AudioInputDevice? _activeDevice;
    private bool _disposed;

    public event EventHandler<AudioFrameEventArgs>? FrameCaptured;
    public event EventHandler<AudioDeviceStateChangedEventArgs>? DeviceStateChanged;

    public bool IsCapturing => _isCapturing;
    public bool IsDiscardOnly => _isDiscardOnly;
    public AudioInputDevice? ActiveDevice => _activeDevice;

    private IReadOnlyList<AudioInputDevice> _cachedDevices = [];
    private DateTimeOffset _devicesCacheUtc = DateTimeOffset.MinValue;
    private readonly object _cacheLock = new();

    public IReadOnlyList<AudioInputDevice> EnumerateDevices() => EnumerateDevices(forceRefresh: false);

    public IReadOnlyList<AudioInputDevice> EnumerateDevices(bool forceRefresh)
    {
        lock (_cacheLock)
        {
            if (!forceRefresh && _cachedDevices.Count > 0 && DateTimeOffset.UtcNow - _devicesCacheUtc < TimeSpan.FromSeconds(60))
                return _cachedDevices;
        }

        var list = new List<AudioInputDevice>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultId = def.ID;
            }
            catch
            {
                try
                {
                    using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    defaultId = def.ID;
                }
                catch { /* no mic */ }
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                try
                {
                    var isBt = DetectBluetoothDevice(dev);
                    list.Add(new AudioInputDevice(
                        Id: dev.ID,
                        Name: dev.FriendlyName,
                        IsDefault: string.Equals(dev.ID, defaultId, StringComparison.OrdinalIgnoreCase),
                        IsBluetooth: isBt,
                        TransportHint: isBt ? "Bluetooth HFP" : "Wired / Built-in"));
                }
                finally
                {
                    dev.Dispose();
                }
            }
        }
        catch
        {
            // Return empty list if WASAPI unavailable
        }

        lock (_cacheLock)
        {
            _cachedDevices = list;
            _devicesCacheUtc = DateTimeOffset.UtcNow;
        }
        return list;
    }

    public AudioInputDevice? GetDefaultDevice()
    {
        var all = EnumerateDevices();
        return all.FirstOrDefault(d => d.IsDefault) ?? all.FirstOrDefault();
    }

    public Task StartCaptureAsync(string? deviceId, AudioCaptureOptions options, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        StopCaptureInternal();

        lock (_lock)
        {

            using var enumerator = new MMDeviceEnumerator();
            MMDevice mmDevice;
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try
                {
                    mmDevice = enumerator.GetDevice(deviceId);
                }
                catch
                {
                    mmDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                }
            }
            else
            {
                mmDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }

            var isBt = DetectBluetoothDevice(mmDevice);
            _activeDevice = new AudioInputDevice(
                mmDevice.ID,
                mmDevice.FriendlyName,
                true,
                isBt,
                isBt ? "Bluetooth HFP" : "Wired / Built-in");

            _isDiscardOnly = options.DiscardOnly;
            _resampleBuffer.Clear();
            _resamplePhase = 0;
            _prevSample = 0;

            var capture = new WasapiCapture(mmDevice);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            _capture = capture;
            _isCapturing = true;
            capture.StartRecording();

            // Bluetooth Multipoint Priority: open a silent Hands-Free AG Communications Render stream
            // alongside WasapiCapture so Windows asserts HFP SCO priority and claims the mic from a second device.
            if (isBt)
            {
                TryStartBluetoothScoRenderKeepAlive(enumerator, mmDevice.FriendlyName);
            }
        }

        return Task.CompletedTask;
    }

    private sealed class ZeroSilenceWaveProvider : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = new WaveFormat(16000, 16, 1);
        public int Read(byte[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            return count;
        }
    }

    public static bool IsMatchingBluetoothHfpRenderName(string captureFriendlyName, string renderFriendlyName)
    {
        if (string.IsNullOrWhiteSpace(renderFriendlyName)) return false;
        var rLower = renderFriendlyName.ToLowerInvariant();
        if (!rLower.Contains("hands-free") && !rLower.Contains("headset"))
            return false;

        // Match shared headset token inside parentheses, e.g. "(WH-CH720N)"
        var openParen = captureFriendlyName.IndexOf('(');
        var closeParen = captureFriendlyName.IndexOf(')');
        if (openParen >= 0 && closeParen > openParen + 1)
        {
            var token = captureFriendlyName[(openParen + 1)..closeParen].Trim();
            if (token.Length >= 3 && renderFriendlyName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return rLower.Contains("hands-free");
    }

    private void TryStartBluetoothScoRenderKeepAlive(MMDeviceEnumerator enumerator, string captureFriendlyName)
    {
        try
        {
            MMDevice? matchedRender = null;
            foreach (var renderDev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    if (IsMatchingBluetoothHfpRenderName(captureFriendlyName, renderDev.FriendlyName))
                    {
                        matchedRender = renderDev;
                        break;
                    }
                    renderDev.Dispose();
                }
                catch { renderDev.Dispose(); }
            }

            if (matchedRender is null)
            {
                try
                {
                    var commRender = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
                    if (IsMatchingBluetoothHfpRenderName(captureFriendlyName, commRender.FriendlyName))
                        matchedRender = commRender;
                    else
                        commRender.Dispose();
                }
                catch { /* ignore */ }
            }

            if (matchedRender is null) return;

            var silence = new ZeroSilenceWaveProvider();
            var scoOut = new WasapiOut(matchedRender, AudioClientShareMode.Shared, useEventSync: false, latency: 80);
            scoOut.Init(silence);
            scoOut.Play();
            _silenceProvider = silence;
            _btScoKeepAliveRender = scoOut;
        }
        catch
        {
            // Graceful fallback: never fail dictation if HFP render endpoint cannot be opened
        }
    }

    public void SetDiscardOnly(bool discardOnly)
    {
        _isDiscardOnly = discardOnly;
    }

    public Task StopCaptureAsync(CancellationToken ct = default)
    {
        StopCaptureInternal();
        return Task.CompletedTask;
    }

    private void StopCaptureInternal()
    {
        WasapiCapture? cap;
        WasapiOut? scoOut;
        lock (_lock)
        {
            cap = _capture;
            _capture = null;
            scoOut = _btScoKeepAliveRender;
            _btScoKeepAliveRender = null;
            _silenceProvider = null;
            _isCapturing = false;
        }
        if (scoOut is not null)
        {
            try { scoOut.Stop(); } catch { /* ignore */ }
            try { scoOut.Dispose(); } catch { /* ignore */ }
        }
        if (cap is null) return;
        try
        {
            cap.DataAvailable -= OnDataAvailable;
            cap.RecordingStopped -= OnRecordingStopped;
            cap.StopRecording();
        }
        catch { /* ignore */ }
        try { cap.Dispose(); } catch { /* ignore */ }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_isDiscardOnly || e.BytesRecorded <= 0 || _capture is null)
            return;

        var format = _capture.WaveFormat;
        var srcRate = format.SampleRate;
        var channels = Math.Max(1, format.Channels);
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);

        int bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
        int frameBytes = bytesPerSample * channels;
        int srcFrames = e.BytesRecorded / frameBytes;
        if (srcFrames <= 0) return;

        // Convert incoming chunk to mono float32
        var mono = new float[srcFrames];
        for (int i = 0; i < srcFrames; i++)
        {
            float sum = 0f;
            int baseIdx = i * frameBytes;
            for (int c = 0; c < channels; c++)
            {
                int idx = baseIdx + c * bytesPerSample;
                float sample;
                if (isFloat && bytesPerSample == 4)
                    sample = BitConverter.ToSingle(e.Buffer, idx);
                else if (bytesPerSample == 2)
                    sample = BitConverter.ToInt16(e.Buffer, idx) / 32768f;
                else if (bytesPerSample == 3)
                {
                    int val = (e.Buffer[idx] | (e.Buffer[idx + 1] << 8) | ((sbyte)e.Buffer[idx + 2] << 16));
                    sample = val / 8388608f;
                }
                else
                    sample = (e.Buffer[idx] - 128) / 128f;

                sum += sample;
            }
            mono[i] = sum / channels;
        }

        // Linear resample to 16kHz and emit 20ms (320-sample) frames
        var step = (double)srcRate / TargetSampleRate;
        List<float[]> framesToEmit = [];

        lock (_lock)
        {
            double pos = _resamplePhase;
            while (pos < mono.Length)
            {
                int idx0 = (int)Math.Floor(pos);
                float frac = (float)(pos - idx0);
                float s0 = idx0 <= 0 ? _prevSample : mono[idx0 - 1];
                float s1 = mono[Math.Min(idx0, mono.Length - 1)];
                _resampleBuffer.Add(s0 + (s1 - s0) * frac);
                pos += step;
            }
            _resamplePhase = pos - mono.Length;
            _prevSample = mono[^1];

            while (_resampleBuffer.Count >= FrameSamples)
            {
                var frame = new float[FrameSamples];
                _resampleBuffer.CopyTo(0, frame, 0, FrameSamples);
                _resampleBuffer.RemoveRange(0, FrameSamples);
                framesToEmit.Add(frame);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var handler = FrameCaptured;
        if (handler is null) return;

        foreach (var frame in framesToEmit)
        {
            var rms = WavAudioCodec.ComputeRms(frame);
            var isZero = WavAudioCodec.IsBitZero(frame);
            handler(this, new AudioFrameEventArgs(frame, frame.Length, rms, isZero, now));
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            _isCapturing = false;
            DeviceStateChanged?.Invoke(this, new AudioDeviceStateChangedEventArgs(
                _activeDevice?.Id,
                isInvalidated: true,
                reason: e.Exception.Message));
        }
    }

    private static bool DetectBluetoothDevice(MMDevice device)
    {
        try
        {
            var name = device.FriendlyName ?? string.Empty;
            if (name.Contains("bluetooth", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("hands-free", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("headset", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("airpods", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("buds", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("wh-", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("wf-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var props = device.Properties;
            for (int i = 0; i < props.Count; i++)
            {
                try
                {
                    var val = props[i].Value?.ToString();
                    if (val is not null &&
                        (val.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                         val.Contains("BTHHFENUM", StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
                catch { /* ignore individual property error */ }
            }
        }
        catch { /* ignore */ }
        return false;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        StopCaptureInternal();
        return ValueTask.CompletedTask;
    }
}
