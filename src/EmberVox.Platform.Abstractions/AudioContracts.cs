namespace EmberVox.Platform.Abstractions;

public sealed record AudioInputDevice(
    string Id,
    string Name,
    bool IsDefault,
    bool IsBluetooth,
    string? TransportHint = null);

public sealed record AudioCaptureOptions(
    int SampleRate = 16000,
    int Channels = 1,
    int FrameDurationMs = 20,
    bool DiscardOnly = false);

public sealed class AudioFrameEventArgs : EventArgs
{
    public AudioFrameEventArgs(float[] samples, int count, float rms, bool isBitZero, DateTimeOffset timestampUtc)
    {
        Samples = samples;
        Count = count;
        Rms = rms;
        IsBitZero = isBitZero;
        TimestampUtc = timestampUtc;
    }

    /// <summary>16 kHz mono Float32 samples. Valid slice is [0..Count].</summary>
    public float[] Samples { get; }
    public int Count { get; }
    public float Rms { get; }
    public bool IsBitZero { get; }
    public DateTimeOffset TimestampUtc { get; }
}

public sealed class AudioDeviceStateChangedEventArgs : EventArgs
{
    public AudioDeviceStateChangedEventArgs(string? deviceId, bool isInvalidated, string? reason = null)
    {
        DeviceId = deviceId;
        IsInvalidated = isInvalidated;
        Reason = reason;
    }

    public string? DeviceId { get; }
    public bool IsInvalidated { get; }
    public string? Reason { get; }
}

public interface IAudioCaptureService : IAsyncDisposable
{
    event EventHandler<AudioFrameEventArgs>? FrameCaptured;
    event EventHandler<AudioDeviceStateChangedEventArgs>? DeviceStateChanged;

    bool IsCapturing { get; }
    bool IsDiscardOnly { get; }
    AudioInputDevice? ActiveDevice { get; }

    IReadOnlyList<AudioInputDevice> EnumerateDevices();
    AudioInputDevice? GetDefaultDevice();

    Task StartCaptureAsync(string? deviceId, AudioCaptureOptions options, CancellationToken ct = default);
    void SetDiscardOnly(bool discardOnly);
    Task StopCaptureAsync(CancellationToken ct = default);
}

public interface IAudioPlaybackService : IDisposable
{
    event EventHandler<bool>? PlaybackStateChanged;
    bool IsPlaying { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }

    Task PlayWavAsync(byte[] wavBytes, CancellationToken ct = default);
    void Stop();
}
