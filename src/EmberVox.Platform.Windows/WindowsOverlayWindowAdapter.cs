using System.Runtime.InteropServices;
using EmberVox.Platform.Abstractions;

namespace EmberVox.Platform.Windows;

public sealed class WindowsOverlayWindowAdapter : IOverlayWindowAdapter
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;

    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_SETICON = 0x0080;
    private const int MA_NOACTIVATE = 3;
    private const int SW_HIDE = 0;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint SWP_NOSENDCHANGING = 0x0400;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const int ICON_SMALL = 0;
    private const int ICON_BIG = 1;

    private const int SM_CXICON = 11;
    private const int SM_CYICON = 12;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private readonly HashSet<IntPtr> _subclassed = [];
    // Keep delegate alive so GC never collects it while Win32 subclass holds the pointer
    private static readonly SubclassProc s_noActivateProc = NoActivateSubclassProc;

    public void ConfigureAsNonActivatingFloatingPill(nint nativeWindowHandle)
    {
        if (nativeWindowHandle == 0) return;
        try
        {
            var hwnd = (IntPtr)nativeWindowHandle;
            var current = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
            var updated = current | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT;
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(updated));

            lock (_subclassed)
            {
                if (_subclassed.Add(hwnd))
                {
                    SetWindowSubclass(hwnd, s_noActivateProc, (UIntPtr)0xE1B0, UIntPtr.Zero);
                }
            }
        }
        catch { /* ignore on restricted environments */ }
    }

    public void ShowNonActivating(nint nativeWindowHandle, int x, int y, int width, int height)
    {
        if (nativeWindowHandle == 0) return;
        try
        {
            var hwnd = (IntPtr)nativeWindowHandle;
            ConfigureAsNonActivatingFloatingPill(hwnd);
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING);
        }
        catch { /* ignore */ }
    }

    public void HideOverlay(nint nativeWindowHandle)
    {
        if (nativeWindowHandle == 0) return;
        try
        {
            ShowWindow((IntPtr)nativeWindowHandle, SW_HIDE);
        }
        catch { /* ignore */ }
    }

    public void PositionFloatingPill(nint nativeWindowHandle, PillPositionPreference preference)
    {
        // Window positioning is driven by Avalonia Screens.Primary.WorkingArea in FloatingPillWindow
    }

    /// <summary>Explicitly sets Win32 ICON_BIG and ICON_SMALL via WM_SETICON so Taskbar and Alt-Tab always show the crisp app icon.</summary>
    public static void ApplyNativeWindowIcon(nint nativeWindowHandle, string icoFilePath)
    {
        if (nativeWindowHandle == 0 || !File.Exists(icoFilePath)) return;
        try
        {
            var hwnd = (IntPtr)nativeWindowHandle;
            var bigW = Math.Max(32, GetSystemMetrics(SM_CXICON));
            var bigH = Math.Max(32, GetSystemMetrics(SM_CYICON));
            var smW = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
            var smH = Math.Max(16, GetSystemMetrics(SM_CYSMICON));

            var hBig = LoadImageW(IntPtr.Zero, icoFilePath, IMAGE_ICON, bigW, bigH, LR_LOADFROMFILE);
            if (hBig != IntPtr.Zero)
                SendMessageW(hwnd, WM_SETICON, new IntPtr(ICON_BIG), hBig);

            var hSmall = LoadImageW(IntPtr.Zero, icoFilePath, IMAGE_ICON, smW, smH, LR_LOADFROMFILE);
            if (hSmall != IntPtr.Zero)
                SendMessageW(hwnd, WM_SETICON, new IntPtr(ICON_SMALL), hSmall);
        }
        catch { /* ignore */ }
    }

    private static IntPtr NoActivateSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (uMsg == WM_MOUSEACTIVATE)
            return new IntPtr(MA_NOACTIVATE);
        if (uMsg == WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) != 0)
            return IntPtr.Zero;

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }
}
