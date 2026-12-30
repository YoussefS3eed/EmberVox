using EmberVox.Platform.Abstractions;
using NAudio.Wave;

namespace EmberVox.Platform.Windows;

public sealed class WindowsAudioPlaybackService : IAudioPlaybackService
{
    private readonly object _lock = new();
    private WasapiOut? _output;
    private WaveFileReader? _reader;
    private MemoryStream? _stream;
    private bool _disposed;

    public event EventHandler<bool>? PlaybackStateChanged;

    public bool IsPlaying
    {
        get { lock (_lock) { return _output?.PlaybackState == PlaybackState.Playing; } }
    }

    public TimeSpan Position
    {
        get { lock (_lock) { return _reader?.CurrentTime ?? TimeSpan.Zero; } }
    }

    public TimeSpan Duration
    {
        get { lock (_lock) { return _reader?.TotalTime ?? TimeSpan.Zero; } }
    }

    public Task PlayWavAsync(byte[] wavBytes, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();

        lock (_lock)
        {
            _stream = new MemoryStream(wavBytes, writable: false);
            _reader = new WaveFileReader(_stream);
            _output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 100);
            _output.PlaybackStopped += OnPlaybackStopped;
            _output.Init(_reader);
            _output.Play();
        }

        PlaybackStateChanged?.Invoke(this, true);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_output is not null)
            {
                _output.PlaybackStopped -= OnPlaybackStopped;
                try { _output.Stop(); } catch { /* ignore */ }
                try { _output.Dispose(); } catch { /* ignore */ }
                _output = null;
            }
            _reader?.Dispose();
            _reader = null;
            _stream?.Dispose();
            _stream = null;
        }
        PlaybackStateChanged?.Invoke(this, false);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
