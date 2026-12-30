using System.Diagnostics;
using System.Runtime.InteropServices;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.Windows;

/// <summary>
/// Real Windows global WH_KEYBOARD_LL hook on a dedicated message-pump thread.
/// Supports dynamic user-configured shortcuts via <see cref="HotkeyChordMatcher"/>:
/// - Modifier chords (e.g. Ctrl+Win, Ctrl+Alt)
/// - Modifier + key combos (e.g. Ctrl+K, Ctrl+M, Ctrl+Alt+D)
/// - Single modifier or special/function keys (e.g. Left Ctrl, Right Alt, F13)
/// - Optional Write Mode language toggle shortcut
/// - Double-Tap Hands-Free toggle + Esc cancel
/// - Start Menu suppression whenever Win is part of an active chord or during capture
/// </summary>
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint WM_QUIT = 0x0012;

    private const byte VK_NONAME = 0xFC;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint LLKHF_INJECTED = 0x10;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private readonly HotkeyChordMatcher _matcher = new();
    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookId;
    private LowLevelKeyboardProc? _proc;
    private volatile bool _isActive;
    private volatile bool _isSuspended;
    private bool _disposed;

    public event EventHandler<HotkeyEventArgs>? HotkeyTriggered;
    public event EventHandler<RawKeyEventArgs>? RawKeyObserved;

    public bool IsActive => _isActive;
    public bool IsHandsFreeLocked => _matcher.IsHandsFreeLocked;

    public void UpdateBindings(HotkeyBinding dictationBinding, HotkeyBinding? writeModeToggleBinding) =>
        _matcher.UpdateBindings(dictationBinding, writeModeToggleBinding);

    public void SetSuspended(bool suspended)
    {
        _isSuspended = suspended;
        _matcher.SetSuspended(suspended);
    }

    public void ForceReleaseHandsFree() => _matcher.ForceReleaseHandsFree();

    public HotkeyRegistrationResult Start()
    {
        if (_disposed)
            return new HotkeyRegistrationResult(false, "Service disposed.");
        if (_isActive)
            return new HotkeyRegistrationResult(true);

        var started = new ManualResetEventSlim(false);
        string? error = null;

        _hookThread = new Thread(() =>
        {
            try
            {
                _hookThreadId = GetCurrentThreadId();
                _proc = HookCallback;
                using var proc = Process.GetCurrentProcess();
                using var mod = proc.MainModule;
                var hMod = mod?.ModuleName is { } name ? GetModuleHandleW(name) : IntPtr.Zero;
                _hookId = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, hMod, 0);
                if (_hookId == IntPtr.Zero)
                {
                    error = $"SetWindowsHookEx failed (Win32 error {Marshal.GetLastWin32Error()}).";
                    started.Set();
                    return;
                }

                _isActive = true;
                started.Set();

                while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0)
                {
                    // Keep pump alive
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                started.Set();
            }
            finally
            {
                _isActive = false;
                if (_hookId != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(_hookId); } catch { /* ignore */ }
                    _hookId = IntPtr.Zero;
                }
            }
        })
        {
            IsBackground = true,
            Name = "EmberVox.GlobalHotkeyPump"
        };

        _hookThread.Start();
        started.Wait(TimeSpan.FromSeconds(2));
        return error is null
            ? new HotkeyRegistrationResult(true)
            : new HotkeyRegistrationResult(false, error);
    }

    public void Stop()
    {
        if (_hookThreadId != 0)
        {
            PostThreadMessageW(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _hookThread?.Join(500);
            _hookThread = null;
            _hookThreadId = 0;
        }
        _isActive = false;
        _matcher.ClearPressedKeys();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            var isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            var isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                // Ignore injected synthetic keys (such as our VK_NONAME Start Menu mask)
                if ((info.flags & LLKHF_INJECTED) != 0 && info.vkCode == VK_NONAME)
                    return CallNextHookEx(_hookId, nCode, wParam, lParam);

                var vk = (int)info.vkCode;
                var now = DateTimeOffset.UtcNow;

                if (_isSuspended)
                {
                    // During shortcut recorder capture: forward raw physical VK events & swallow Win/Alt/Esc/Enter from triggering OS chrome
                    RaiseRaw(vk, isDown, now);
                    if (vk is HotkeyBinding.VkLWin or HotkeyBinding.VkRWin)
                    {
                        InjectStartMenuMask();
                        return (IntPtr)1;
                    }
                    // Swallow Alt, Tab-with-Alt, Function keys, etc. so recorder stays focused
                    if (vk != HotkeyBinding.VkShift && vk != HotkeyBinding.VkLShift && vk != HotkeyBinding.VkRShift)
                        return (IntPtr)1;
                    return CallNextHookEx(_hookId, nCode, wParam, lParam);
                }

                var (triggers, suppressWin, swallowKey) = _matcher.ProcessKey(vk, isDown, now);
                if (suppressWin)
                    InjectStartMenuMask();

                foreach (var kind in triggers)
                    Raise(kind, now);

                // Swallow Win / chord trigger key so Explorer, Chrome, and Brave never blur focused text inputs!
                if (swallowKey)
                    return (IntPtr)1;
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static void InjectStartMenuMask()
    {
        try
        {
            keybd_event(VK_NONAME, 0, 0, UIntPtr.Zero);
            keybd_event(VK_NONAME, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        catch { /* ignore */ }
    }

    private void Raise(HotkeyTriggerKind kind, DateTimeOffset now)
    {
        var handler = HotkeyTriggered;
        if (handler is null) return;
        var args = new HotkeyEventArgs(kind, now);
        ThreadPool.QueueUserWorkItem(_ => handler(this, args));
    }

    private void RaiseRaw(int vk, bool isDown, DateTimeOffset now)
    {
        var handler = RawKeyObserved;
        if (handler is null) return;
        var args = new RawKeyEventArgs(vk, isDown, now);
        ThreadPool.QueueUserWorkItem(_ => handler(this, args));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _proc = null;
    }
}
