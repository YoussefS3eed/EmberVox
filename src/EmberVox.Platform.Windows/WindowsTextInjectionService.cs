using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.Windows;

/// <summary>
/// Real Windows text injection using atomic Clipboard Save -> Paste (Ctrl+V / Ctrl+Shift+V) -> Restore
/// plus foreground application detection.
/// </summary>
public sealed class WindowsTextInjectionService : ITextInjectionService
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const byte VK_CONTROL = 0x11;
    private const byte VK_SHIFT = 0x10;
    private const byte VK_MENU = 0x12;
    private const byte VK_LWIN = 0x5B;
    private const byte VK_RWIN = 0x5C;
    private const byte VK_V = 0x56;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "wt", "pwsh", "powershell", "cmd", "conhost", "alacritty", "wezterm-gui", "kitty"
    };

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public ActiveAppContext? GetActiveApplicationContext()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;

            var sb = new StringBuilder(256);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString();

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return new ActiveAppContext("Desktop", null, title, false);

            using var proc = Process.GetProcessById((int)pid);
            var procName = proc.ProcessName;
            var isTerminal = TerminalProcesses.Contains(procName);
            var friendly = FriendlyAppName(procName, title);
            return new ActiveAppContext(friendly, procName, title, isTerminal);
        }
        catch
        {
            return new ActiveAppContext("Desktop", null, null, false);
        }
    }

    public nint CaptureForegroundWindow()
    {
        try { return GetForegroundWindow(); }
        catch { return 0; }
    }

    public async Task<TextInjectionResult> InjectTextAsync(
        string text,
        TextInjectionOptions? options = null,
        nint targetWindowHandle = 0,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
            return new TextInjectionResult(true, TextInjectionMethod.None);

        options ??= new TextInjectionOptions();
        var active = GetActiveApplicationContext();
        var useShiftCtrlV = active?.IsTerminal == true;

        string? previousClipboard = TryGetClipboardText();
        var wrote = TrySetClipboardText(text);
        if (!wrote)
            return new TextInjectionResult(false, TextInjectionMethod.ClipboardPaste, "Failed to access Windows clipboard.");

        try
        {
            // Ensure user's Ctrl / Win / Alt chord modifiers are released before sending Ctrl+V
            // so Windows never interprets paste as Ctrl+Win+V!
            for (int i = 0; i < 6; i++)
            {
                var ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                var lWinDown = (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0;
                var rWinDown = (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
                var altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                if (!ctrlDown && !lWinDown && !rWinDown && !altDown)
                    break;
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
            // Defensively clear any logically stuck Win/Alt/Ctrl keys
            if ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            if ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0) keybd_event(VK_RWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);

            // Politely restore original target window focus if anything momentarily stole it
            if (targetWindowHandle != 0 && IsWindow((IntPtr)targetWindowHandle) && GetForegroundWindow() != (IntPtr)targetWindowHandle)
            {
                SetForegroundWindow((IntPtr)targetWindowHandle);
                await Task.Delay(25, ct).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(20, ct).ConfigureAwait(false);
            }

            SendPasteChord(useShiftCtrlV);
            await Task.Delay(Math.Clamp(options.ClipboardRestoreDelayMs, 80, 500), ct).ConfigureAwait(false);
            return new TextInjectionResult(true, TextInjectionMethod.ClipboardPaste);
        }
        catch (Exception ex)
        {
            return new TextInjectionResult(false, TextInjectionMethod.ClipboardCopyOnly, ex.Message);
        }
        finally
        {
            if (previousClipboard is not null)
            {
                try { TrySetClipboardText(previousClipboard); } catch { /* ignore */ }
            }
        }
    }

    private static void SendPasteChord(bool withShift)
    {
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        if (withShift) keybd_event(VK_SHIFT, 0, 0, UIntPtr.Zero);
        keybd_event(VK_V, 0, 0, UIntPtr.Zero);
        keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        if (withShift) keybd_event(VK_SHIFT, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static string? TryGetClipboardText()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(15);
                continue;
            }
            try
            {
                var handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return null;
                var ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUni(ptr); }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
        }
        return null;
    }

    private static bool TrySetClipboardText(string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text + '\0');
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(15);
                continue;
            }
            try
            {
                EmptyClipboard();
                var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (hGlobal == IntPtr.Zero) return false;
                var target = GlobalLock(hGlobal);
                if (target == IntPtr.Zero) return false;
                try { Marshal.Copy(bytes, 0, target, bytes.Length); }
                finally { GlobalUnlock(hGlobal); }

                if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                    return false;
                return true;
            }
            finally { CloseClipboard(); }
        }
        return false;
    }

    private static string FriendlyAppName(string procName, string title) => procName.ToLowerInvariant() switch
    {
        "code" => "VS Code",
        "brave" => "Brave Browser",
        "chrome" => "Chrome",
        "msedge" => "Edge",
        "firefox" => "Firefox",
        "windowsterminal" or "wt" => "Windows Terminal",
        "pwsh" or "powershell" => "PowerShell",
        "cmd" => "Command Prompt",
        "notepad" => "Notepad",
        "discord" => "Discord",
        "slack" => "Slack",
        "telegram" => "Telegram",
        "winword" => "Word",
        _ when title.Contains("T3 Code", StringComparison.OrdinalIgnoreCase) => "T3 Code (Beta)",
        _ => procName
    };
}
