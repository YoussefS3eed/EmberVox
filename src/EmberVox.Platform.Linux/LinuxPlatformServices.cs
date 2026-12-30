using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using EmberVox.Core;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.Linux;

internal static class LinuxProc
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

    public static bool HasCommand(string exe) =>
        RunAsync("which", exe, timeoutMs: 1200).GetAwaiter().GetResult().ExitCode == 0;
}

/// <summary>
/// Linux Freedesktop Secret Service store via `secret-tool`, with AES-256-GCM local file fallback.
/// </summary>
public sealed class LinuxSecretStore : ISecretStore
{
    private readonly string _fallbackDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EmberVox", "vault");

    public async Task SetSecretAsync(string key, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default)
    {
        var b64 = Convert.ToBase64String(plaintext.Span);
        if (LinuxProc.HasCommand("secret-tool"))
        {
            var (code, _) = await LinuxProc.RunAsync(
                "secret-tool",
                $"store --label=\"EmberVox ({key})\" app embervox key \"{key}\"",
                stdIn: b64,
                ct: ct).ConfigureAwait(false);
            if (code == 0) return;
        }

        Directory.CreateDirectory(_fallbackDir);
        var encKey = GetMachineKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plaintext.Length];
        using var aes = new AesGcm(encKey, 16);
        aes.Encrypt(nonce, plaintext.Span, cipher, tag);
        var blob = new byte[28 + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, 12);
        cipher.CopyTo(blob, 28);
        var path = GetFallbackPath(key);
        await File.WriteAllBytesAsync(path, blob, ct).ConfigureAwait(false);
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }

    public async Task<byte[]?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        if (LinuxProc.HasCommand("secret-tool"))
        {
            var (code, stdout) = await LinuxProc.RunAsync("secret-tool", $"lookup app embervox key \"{key}\"", ct: ct).ConfigureAwait(false);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                try { return Convert.FromBase64String(stdout.Trim()); } catch { }
            }
        }

        var path = GetFallbackPath(key);
        if (!File.Exists(path)) return null;
        try
        {
            var blob = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            if (blob.Length < 28) return null;
            var plaintext = new byte[blob.Length - 28];
            using var aes = new AesGcm(GetMachineKey(), 16);
            aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plaintext);
            return plaintext;
        }
        catch { return null; }
    }

    public async Task DeleteSecretAsync(string key, CancellationToken ct = default)
    {
        if (LinuxProc.HasCommand("secret-tool"))
            await LinuxProc.RunAsync("secret-tool", $"clear app embervox key \"{key}\"", ct: ct).ConfigureAwait(false);
        var path = GetFallbackPath(key);
        if (File.Exists(path)) File.Delete(path);
    }

    private string GetFallbackPath(string key) =>
        Path.Combine(_fallbackDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant() + ".enc");

    private static byte[] GetMachineKey() =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"embervox:linux:{Environment.UserName}:{Environment.MachineName}"));
}

/// <summary>
/// Linux PulseAudio/PipeWire/ALSA audio capture (`pactl list sources`, `parec` / `pw-record` / `arecord`).
/// </summary>
public sealed class LinuxAudioCaptureService : IAudioCaptureService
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
        var (_, defOut) = LinuxProc.RunAsync("pactl", "get-default-source", timeoutMs: 1500).GetAwaiter().GetResult();
        var defaultSource = defOut.Trim();

        var (code, stdout) = LinuxProc.RunAsync("pactl", "list short sources", timeoutMs: 2000).GetAwaiter().GetResult();
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            foreach (var raw in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cols = raw.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length < 2) continue;
                var name = cols[1].Trim();
                if (name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase)) continue;
                var isBt = name.Contains("bluez", StringComparison.OrdinalIgnoreCase) || name.Contains("bluetooth", StringComparison.OrdinalIgnoreCase);
                list.Add(new AudioInputDevice(name, name, string.Equals(name, defaultSource, StringComparison.OrdinalIgnoreCase), isBt, isBt ? "BlueZ HFP" : "PipeWire/Pulse"));
            }
        }
        if (list.Count == 0)
            list.Add(new AudioInputDevice("default", "System Default Microphone", true, false, "PipeWire/Pulse"));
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

        var devArg = !string.IsNullOrWhiteSpace(deviceId) && deviceId != "default" ? $"--device=\"{deviceId}\"" : "";
        ProcessStartInfo? psi = null;
        if (LinuxProc.HasCommand("parec"))
            psi = new ProcessStartInfo("parec", $"{devArg} --rate={SampleRate} --channels=1 --format=float32le --raw");
        else if (LinuxProc.HasCommand("pw-record"))
            psi = new ProcessStartInfo("pw-record", $"--rate={SampleRate} --channels=1 --format=f32 -");
        else if (LinuxProc.HasCommand("arecord"))
            psi = new ProcessStartInfo("arecord", $"-q -f FLOAT_LE -r {SampleRate} -c 1 -t raw");

        if (psi is null)
            throw new InvalidOperationException("No Linux audio capture tool found (install pulseaudio-utils, pipewire, or alsa-utils).");

        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.CreateNoWindow = true;

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Linux audio capture.");
        _process = proc;
        _isCapturing = true;
        var token = _cts.Token;
        _ = Task.Run(() => ReadLoopAsync(proc, token), token);
        return Task.CompletedTask;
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

public sealed class LinuxAudioPlaybackService : IAudioPlaybackService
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

        var player = LinuxProc.HasCommand("paplay") ? "paplay"
            : LinuxProc.HasCommand("pw-play") ? "pw-play"
            : "aplay";
        _proc = Process.Start(new ProcessStartInfo(player, $"\"{_tempWav}\"") { UseShellExecute = false, CreateNoWindow = true });
        PlaybackStateChanged?.Invoke(this, true);
        if (_proc is not null)
            _ = _proc.WaitForExitAsync(CancellationToken.None).ContinueWith(_ => Stop());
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
/// Graceful Linux global hotkey service (never crashes when running on Wayland without portal/evdev access).
/// </summary>
public sealed class LinuxGlobalHotkeyService : IGlobalHotkeyService
{
    public event EventHandler<HotkeyEventArgs>? HotkeyTriggered { add { } remove { } }
    public event EventHandler<RawKeyEventArgs>? RawKeyObserved { add { } remove { } }
    public bool IsActive { get; private set; }
    public bool IsHandsFreeLocked { get; private set; }

    public HotkeyRegistrationResult Start()
    {
        IsActive = true;
        return new HotkeyRegistrationResult(true, "Linux hotkey ready (use the sidebar button or bind a DE shortcut on Wayland).");
    }

    public void Stop() => IsActive = false;
    public void ForceReleaseHandsFree() => IsHandsFreeLocked = false;
    public void UpdateBindings(HotkeyBinding dictationBinding, HotkeyBinding? writeModeToggleBinding) { }
    public void SetSuspended(bool suspended) { }
    public void Dispose() => Stop();
}

public sealed class LinuxTextInjectionService : ITextInjectionService
{
    private static bool IsWayland => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public nint CaptureForegroundWindow() => 0;

    public ActiveAppContext? GetActiveApplicationContext()
    {
        if (!IsWayland && LinuxProc.HasCommand("xdotool"))
        {
            var (code, title) = LinuxProc.RunAsync("xdotool", "getactivewindow getwindowname", timeoutMs: 1200).GetAwaiter().GetResult();
            var t = code == 0 ? title.Trim() : "Desktop";
            var isTerm = t.Contains("Terminal", StringComparison.OrdinalIgnoreCase) || t.Contains("Konsole", StringComparison.OrdinalIgnoreCase) ||
                         t.Contains("Alacritty", StringComparison.OrdinalIgnoreCase) || t.Contains("Kitty", StringComparison.OrdinalIgnoreCase);
            return new ActiveAppContext(t, t, t, isTerm);
        }
        return new ActiveAppContext("Desktop", null, null, false);
    }

    public async Task<TextInjectionResult> InjectTextAsync(string text, TextInjectionOptions? options = null, nint targetWindowHandle = 0, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
            return new TextInjectionResult(true, TextInjectionMethod.None);

        var isTerminal = GetActiveApplicationContext()?.IsTerminal == true;
        if (IsWayland)
        {
            if (LinuxProc.HasCommand("wl-copy"))
            {
                await LinuxProc.RunAsync("wl-copy", "", stdIn: text, ct: ct).ConfigureAwait(false);
                if (LinuxProc.HasCommand("wtype"))
                {
                    await LinuxProc.RunAsync("wtype", isTerminal ? "-M ctrl -M shift -k v -m shift -m ctrl" : "-M ctrl -k v -m ctrl", ct: ct).ConfigureAwait(false);
                    return new TextInjectionResult(true, TextInjectionMethod.ClipboardPaste);
                }
                return new TextInjectionResult(true, TextInjectionMethod.ClipboardCopyOnly, "Copied — press Ctrl+V (install wtype to auto-paste on Wayland).");
            }
            return new TextInjectionResult(false, TextInjectionMethod.ClipboardCopyOnly, "Install wl-clipboard to copy/paste on Wayland.");
        }

        if (LinuxProc.HasCommand("xclip"))
        {
            await LinuxProc.RunAsync("xclip", "-selection clipboard", stdIn: text, ct: ct).ConfigureAwait(false);
            if (LinuxProc.HasCommand("xdotool"))
            {
                await LinuxProc.RunAsync("xdotool", isTerminal ? "key --clearmodifiers ctrl+shift+v" : "key --clearmodifiers ctrl+v", ct: ct).ConfigureAwait(false);
                return new TextInjectionResult(true, TextInjectionMethod.ClipboardPaste);
            }
            return new TextInjectionResult(true, TextInjectionMethod.ClipboardCopyOnly, "Copied — press Ctrl+V (install xdotool to auto-paste on X11).");
        }
        return new TextInjectionResult(false, TextInjectionMethod.ClipboardCopyOnly, "Install xclip and xdotool for clipboard paste on X11.");
    }
}

public sealed class LinuxOverlayWindowAdapter : IOverlayWindowAdapter
{
    public void ConfigureAsNonActivatingFloatingPill(nint nativeWindowHandle) { }
    public void ShowNonActivating(nint nativeWindowHandle, int x, int y, int width, int height) { }
    public void HideOverlay(nint nativeWindowHandle) { }
    public void PositionFloatingPill(nint nativeWindowHandle, PillPositionPreference preference) { }
}

public static class LinuxStartupManager
{
    private static string DesktopPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "autostart", "embervox.desktop");

    public static bool IsLaunchAtLoginEnabled() => File.Exists(DesktopPath);

    public static void SetLaunchAtLogin(bool enabled, string? executablePath = null)
    {
        try
        {
            if (!enabled)
            {
                if (File.Exists(DesktopPath)) File.Delete(DesktopPath);
                return;
            }
            var exe = executablePath ?? Environment.ProcessPath ?? "embervox";
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopPath)!);
            File.WriteAllText(DesktopPath, $"""
                [Desktop Entry]
                Type=Application
                Name=EmberVox
                Exec="{exe}" --minimized
                Icon=embervox
                Terminal=false
                X-GNOME-Autostart-enabled=true
                """);
        }
        catch { }
    }
}
