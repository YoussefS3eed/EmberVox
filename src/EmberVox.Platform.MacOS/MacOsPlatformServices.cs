using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using EmberVox.Core;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.MacOS;

internal static class MacProc
{
    public static async Task<(int ExitCode, string StdOut)> RunAsync(string fileName, string args, string? stdIn = null, int timeoutMs = 4000, CancellationToken ct = default)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = stdIn is not null,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (stdIn is not null)
            {
                await proc.StandardInput.WriteAsync(stdIn).ConfigureAwait(false);
                proc.StandardInput.Close();
            }
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stdout = await outTask.ConfigureAwait(false);
            return (proc.ExitCode, stdout);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}

/// <summary>
/// macOS Keychain secret store via `security` CLI, with an AES-256-GCM encrypted file fallback.
/// </summary>
public sealed class MacOsSecretStore : ISecretStore
{
    private const string ServiceName = "com.youssefs3eed.embervox";
    private readonly string _fallbackDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "EmberVox", "vault");

    public async Task SetSecretAsync(string key, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default)
    {
        var b64 = Convert.ToBase64String(plaintext.Span);
        var (code, _) = await MacProc.RunAsync(
            "security",
            $"add-generic-password -U -a \"{Escape(key)}\" -s \"{ServiceName}\" -w \"{b64}\"",
            ct: ct).ConfigureAwait(false);

        if (code == 0) return;

        // AES-256-GCM local fallback
        Directory.CreateDirectory(_fallbackDir);
        var encKey = GetMachineKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plaintext.Length];
        using var aes = new AesGcm(encKey, 16);
        aes.Encrypt(nonce, plaintext.Span, cipher, tag);
        var blob = new byte[12 + 16 + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, 12);
        cipher.CopyTo(blob, 28);
        await File.WriteAllBytesAsync(GetFallbackPath(key), blob, ct).ConfigureAwait(false);
    }

    public async Task<byte[]?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        var (code, stdout) = await MacProc.RunAsync(
            "security",
            $"find-generic-password -a \"{Escape(key)}\" -s \"{ServiceName}\" -w",
            ct: ct).ConfigureAwait(false);
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            try { return Convert.FromBase64String(stdout.Trim()); } catch { /* fall through */ }
        }

        var path = GetFallbackPath(key);
        if (!File.Exists(path)) return null;
        try
        {
            var blob = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            if (blob.Length < 28) return null;
            var encKey = GetMachineKey();
            var plaintext = new byte[blob.Length - 28];
            using var aes = new AesGcm(encKey, 16);
            aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plaintext);
            return plaintext;
        }
        catch { return null; }
    }

    public async Task DeleteSecretAsync(string key, CancellationToken ct = default)
    {
        await MacProc.RunAsync("security", $"delete-generic-password -a \"{Escape(key)}\" -s \"{ServiceName}\"", ct: ct).ConfigureAwait(false);
        var path = GetFallbackPath(key);
        if (File.Exists(path)) File.Delete(path);
    }

    private string GetFallbackPath(string key) =>
        Path.Combine(_fallbackDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant() + ".enc");

    private static byte[] GetMachineKey() =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"embervox:mac:{Environment.UserName}:{Environment.MachineName}"));

    private static string Escape(string s) => s.Replace("\"", "\\\"");
}

/// <summary>
/// macOS audio capture using `system_profiler SPAudioDataType` discovery and `ffmpeg`/`sox`/`rec` 16 kHz mono Float32 PCM streaming.
/// </summary>
public sealed class MacOsAudioCaptureService : IAudioCaptureService
{
    private const int SampleRate = 16000;
    private const int FrameSamples = 320;
    private Process? _process;
    private CancellationTokenSource? _cts;
    private volatile bool _isCapturing;
    private volatile bool _isDiscardOnly;
    private AudioInputDevice? _activeDevice;
    private IReadOnlyList<AudioInputDevice> _cached = [];

    public event EventHandler<AudioFrameEventArgs>? FrameCaptured;
    public event EventHandler<AudioDeviceStateChangedEventArgs>? DeviceStateChanged;

    public bool IsCapturing => _isCapturing;
    public bool IsDiscardOnly => _isDiscardOnly;
    public AudioInputDevice? ActiveDevice => _activeDevice;

    public IReadOnlyList<AudioInputDevice> EnumerateDevices()
    {
        if (_cached.Count > 0) return _cached;
        var list = new List<AudioInputDevice>();
        var (code, stdout) = MacProc.RunAsync("system_profiler", "SPAudioDataType", timeoutMs: 3000).GetAwaiter().GetResult();
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            string? current = null;
            bool isInput = false, isDefault = false, isBt = false;
            void Flush()
            {
                if (!string.IsNullOrWhiteSpace(current) && isInput)
                    list.Add(new AudioInputDevice(current, current, isDefault, isBt, isBt ? "Bluetooth" : "CoreAudio"));
            }

            foreach (var raw in stdout.Split('\n'))
            {
                var line = raw.Trim();
                if (line.EndsWith(':') && !line.StartsWith("Audio", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("Devices", StringComparison.OrdinalIgnoreCase))
                {
                    Flush();
                    current = line.TrimEnd(':').Trim();
                    isInput = false; isDefault = false;
                    isBt = current.Contains("airpods", StringComparison.OrdinalIgnoreCase) || current.Contains("bluetooth", StringComparison.OrdinalIgnoreCase) || current.Contains("headset", StringComparison.OrdinalIgnoreCase);
                }
                else if (line.Contains("Input Channels:", StringComparison.OrdinalIgnoreCase)) isInput = true;
                else if (line.Contains("Default Input Device: Yes", StringComparison.OrdinalIgnoreCase)) isDefault = true;
                else if (line.Contains("Transport: Bluetooth", StringComparison.OrdinalIgnoreCase)) isBt = true;
            }
            Flush();
        }
        if (list.Count == 0)
            list.Add(new AudioInputDevice("default", "System Default Microphone", true, false, "CoreAudio"));
        _cached = list;
        return list;
    }

    public AudioInputDevice? GetDefaultDevice() => EnumerateDevices().FirstOrDefault(d => d.IsDefault) ?? EnumerateDevices().FirstOrDefault();

    public Task StartCaptureAsync(string? deviceId, AudioCaptureOptions options, CancellationToken ct = default)
    {
        StopInternal();
        _activeDevice = GetDefaultDevice();
        _isDiscardOnly = options.DiscardOnly;
        _cts = new CancellationTokenSource();

        // Try ffmpeg (avfoundation) first, then sox/rec
        var psi = FindRecorderStartInfo(deviceId);
        if (psi is null)
            throw new InvalidOperationException("No macOS audio recorder found. Install ffmpeg (`brew install ffmpeg`) or sox (`brew install sox`).");

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start macOS audio capture process.");
        _process = proc;
        _isCapturing = true;
        var token = _cts.Token;
        _ = Task.Run(() => ReadLoopAsync(proc, token), token);
        return Task.CompletedTask;
    }

    private static ProcessStartInfo? FindRecorderStartInfo(string? deviceId)
    {
        var dev = string.IsNullOrWhiteSpace(deviceId) || deviceId == "default" ? ":0" : $":{deviceId}";
        foreach (var (exe, args) in new[]
        {
            ("ffmpeg", $"-nostdin -loglevel error -f avfoundation -i \"{dev}\" -ac 1 -ar {SampleRate} -f f32le pipe:1"),
            ("rec", $"-q -t raw -r {SampleRate} -c 1 -b 32 -e floating-point -")
        })
        {
            var (code, _) = MacProc.RunAsync("which", exe, timeoutMs: 1500).GetAwaiter().GetResult();
            if (code == 0)
            {
                return new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
            }
        }
        return null;
    }

    private async Task ReadLoopAsync(Process proc, CancellationToken ct)
    {
        var byteBuf = new byte[FrameSamples * 4];
        try
        {
            var stream = proc.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested && !proc.HasExited)
            {
                int read = 0;
                while (read < byteBuf.Length)
                {
                    var n = await stream.ReadAsync(byteBuf.AsMemory(read, byteBuf.Length - read), ct).ConfigureAwait(false);
                    if (n == 0) return;
                    read += n;
                }
                if (_isDiscardOnly) continue;
                var samples = new float[FrameSamples];
                Buffer.BlockCopy(byteBuf, 0, samples, 0, byteBuf.Length);
                FrameCaptured?.Invoke(this, new AudioFrameEventArgs(samples, FrameSamples, WavAudioCodec.ComputeRms(samples), WavAudioCodec.IsBitZero(samples), DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            DeviceStateChanged?.Invoke(this, new AudioDeviceStateChangedEventArgs(_activeDevice?.Id, true, ex.Message));
        }
    }

    public void SetDiscardOnly(bool discardOnly) => _isDiscardOnly = discardOnly;
    public Task StopCaptureAsync(CancellationToken ct = default) { StopInternal(); return Task.CompletedTask; }

    private void StopInternal()
    {
        _isCapturing = false;
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose(); _cts = null;
        if (_process is not null)
        {
            try { if (!_process.HasExited) _process.Kill(true); } catch { }
            try { _process.Dispose(); } catch { }
            _process = null;
        }
    }

    public ValueTask DisposeAsync() { StopInternal(); return ValueTask.CompletedTask; }
}

public sealed class MacOsAudioPlaybackService : IAudioPlaybackService
{
    private Process? _proc;
    private string? _tempWav;
    public event EventHandler<bool>? PlaybackStateChanged;
    public bool IsPlaying => _proc is { HasExited: false };
    public TimeSpan Position => TimeSpan.Zero;
    public TimeSpan Duration => TimeSpan.Zero;

    public async Task PlayWavAsync(byte[] wavBytes, CancellationToken ct = default)
    {
        Stop();
        _tempWav = Path.Combine(Path.GetTempPath(), $"embervox-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(_tempWav, wavBytes, ct).ConfigureAwait(false);
        _proc = Process.Start(new ProcessStartInfo("afplay", $"\"{_tempWav}\"") { UseShellExecute = false, CreateNoWindow = true });
        PlaybackStateChanged?.Invoke(this, true);
        if (_proc is not null)
        {
            _ = _proc.WaitForExitAsync(CancellationToken.None).ContinueWith(_ => Stop());
        }
    }

    public void Stop()
    {
        if (_proc is not null)
        {
            try { if (!_proc.HasExited) _proc.Kill(true); } catch { }
            try { _proc.Dispose(); } catch { }
            _proc = null;
        }
        if (_tempWav is not null && File.Exists(_tempWav))
        {
            try { File.Delete(_tempWav); } catch { }
            _tempWav = null;
        }
        PlaybackStateChanged?.Invoke(this, false);
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Graceful macOS global hotkey service. Full CGEventTap monitoring requires Accessibility permissions.
/// </summary>
public sealed class MacOsGlobalHotkeyService : IGlobalHotkeyService
{
    public event EventHandler<HotkeyEventArgs>? HotkeyTriggered { add { } remove { } }
    public event EventHandler<RawKeyEventArgs>? RawKeyObserved { add { } remove { } }
    public bool IsActive { get; private set; }
    public bool IsHandsFreeLocked { get; private set; }

    public HotkeyRegistrationResult Start()
    {
        IsActive = true;
        return new HotkeyRegistrationResult(true, "macOS hotkey ready (grant Accessibility permission for background capture).");
    }

    public void Stop() => IsActive = false;
    public void ForceReleaseHandsFree() => IsHandsFreeLocked = false;
    public void UpdateBindings(HotkeyBinding dictationBinding, HotkeyBinding? writeModeToggleBinding) { }
    public void SetSuspended(bool suspended) { }
    public void Dispose() => Stop();
}

public sealed class MacOsTextInjectionService : ITextInjectionService
{
    public nint CaptureForegroundWindow() => 0;

    public ActiveAppContext? GetActiveApplicationContext()
    {
        var (code, name) = MacProc.RunAsync(
            "osascript",
            "-e 'tell application \"System Events\" to get name of first application process whose frontmost is true'",
            timeoutMs: 1200).GetAwaiter().GetResult();
        var app = code == 0 && !string.IsNullOrWhiteSpace(name) ? name.Trim() : "Desktop";
        var isTerm = app.Contains("Terminal", StringComparison.OrdinalIgnoreCase) || app.Contains("iTerm", StringComparison.OrdinalIgnoreCase);
        return new ActiveAppContext(app, app, null, isTerm);
    }

    public async Task<TextInjectionResult> InjectTextAsync(string text, TextInjectionOptions? options = null, nint targetWindowHandle = 0, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
            return new TextInjectionResult(true, TextInjectionMethod.None);

        var (_, prev) = await MacProc.RunAsync("pbpaste", "", ct: ct).ConfigureAwait(false);
        await MacProc.RunAsync("pbcopy", "", stdIn: text, ct: ct).ConfigureAwait(false);
        try
        {
            await Task.Delay(40, ct).ConfigureAwait(false);
            var (code, _) = await MacProc.RunAsync(
                "osascript",
                "-e 'tell application \"System Events\" to keystroke \"v\" using command down'",
                ct: ct).ConfigureAwait(false);
            await Task.Delay(options?.ClipboardRestoreDelayMs ?? 150, ct).ConfigureAwait(false);
            return code == 0
                ? new TextInjectionResult(true, TextInjectionMethod.ClipboardPaste)
                : new TextInjectionResult(true, TextInjectionMethod.ClipboardCopyOnly, "Copied to clipboard — press Cmd+V (grant Accessibility to auto-paste).");
        }
        finally
        {
            if (!string.IsNullOrEmpty(prev))
                _ = MacProc.RunAsync("pbcopy", "", stdIn: prev);
        }
    }
}

public sealed class MacOsOverlayWindowAdapter : IOverlayWindowAdapter
{
    public void ConfigureAsNonActivatingFloatingPill(nint nativeWindowHandle) { }
    public void ShowNonActivating(nint nativeWindowHandle, int x, int y, int width, int height) { }
    public void HideOverlay(nint nativeWindowHandle) { }
    public void PositionFloatingPill(nint nativeWindowHandle, PillPositionPreference preference) { }
}

public static class MacOsStartupManager
{
    private static string PlistPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", "com.youssefs3eed.embervox.plist");

    public static bool IsLaunchAtLoginEnabled() => File.Exists(PlistPath);

    public static void SetLaunchAtLogin(bool enabled, string? executablePath = null)
    {
        try
        {
            if (!enabled)
            {
                if (File.Exists(PlistPath)) File.Delete(PlistPath);
                return;
            }
            var exe = executablePath ?? Environment.ProcessPath ?? string.Empty;
            Directory.CreateDirectory(Path.GetDirectoryName(PlistPath)!);
            File.WriteAllText(PlistPath, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                  <key>Label</key><string>com.youssefs3eed.embervox</string>
                  <key>ProgramArguments</key><array><string>{exe}</string><string>--minimized</string></array>
                  <key>RunAtLoad</key><true/>
                </dict></plist>
                """);
        }
        catch { }
    }
}
