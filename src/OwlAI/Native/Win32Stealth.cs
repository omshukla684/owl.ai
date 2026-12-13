using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OwlAI.Native;

public readonly record struct CaptureProtectionStatus(bool IsSupported, bool IsProtected, uint AffinityValue, string Description);

public static class Win32Stealth
{
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_MONITOR = 0x00000001;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    public const uint VK_SPACE = 0x20;
    public const uint VK_A = 0x41;
    public const uint VK_H = 0x48;
    public const uint VK_L = 0x4C;
    public const uint VK_S = 0x53;
    public const uint VK_T = 0x54;
    public const uint VK_1 = 0x31;

    public const int HOTKEY_TOGGLE_VISIBILITY = 9001;
    public const int HOTKEY_ANSWER_NOW = 9002;
    public const int HOTKEY_TOGGLE_LISTEN = 9003;
    public const int HOTKEY_TOGGLE_CLICKTHROUGH = 9004;
    public const int HOTKEY_TOGGLE_STEALTH = 9005;
    public const int HOTKEY_ANALYZE_SCREEN = 9006;
    public const int HOTKEY_ZONE_1 = 9011;
    public const int HOTKEY_ZONE_2 = 9012;
    public const int HOTKEY_ZONE_3 = 9013;
    public const int HOTKEY_ZONE_4 = 9014;
    public const int HOTKEY_ZONE_5 = 9015;
    public const int HOTKEY_ZONE_6 = 9016;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public static IntPtr GetHandle(Window window) => new WindowInteropHelper(window).Handle;

    public static CaptureProtectionStatus ApplyCaptureExclusion(Window window, bool excludeFromCapture)
    {
        var hwnd = GetHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            return new CaptureProtectionStatus(false, false, 0, "Window handle not initialized.");
        }

        if (!excludeFromCapture)
        {
            SetWindowDisplayAffinity(hwnd, WDA_NONE);
            return GetCaptureProtectionStatus(hwnd);
        }

        // WDA_EXCLUDEFROMCAPTURE hides the window completely from Zoom/Teams/Meet/OBS/Snipping Tool.
        if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
        {
            return GetCaptureProtectionStatus(hwnd);
        }

        // Fallback to WDA_MONITOR (blacks out window in captures on older Windows 10 builds).
        SetWindowDisplayAffinity(hwnd, WDA_MONITOR);
        return GetCaptureProtectionStatus(hwnd);
    }

    public static CaptureProtectionStatus GetCaptureProtectionStatus(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return new CaptureProtectionStatus(false, false, 0, "Window handle is zero.");
        }

        if (!GetWindowDisplayAffinity(hwnd, out uint affinity))
        {
            return new CaptureProtectionStatus(false, false, 0, "GetWindowDisplayAffinity failed.");
        }

        return affinity switch
        {
            WDA_EXCLUDEFROMCAPTURE => new CaptureProtectionStatus(
                true, true, affinity,
                "WDA_EXCLUDEFROMCAPTURE (0x11) active — invisible to screen share & screenshots."),
            WDA_MONITOR => new CaptureProtectionStatus(
                true, true, affinity,
                "WDA_MONITOR (0x01) active — blacked out in captures."),
            _ => new CaptureProtectionStatus(
                true, false, affinity,
                "Capture protection disabled (visible in screen share).")
        };
    }

    public static void SetHideFromAltTabAndTaskbar(Window window, bool hide)
    {
        var hwnd = GetHandle(window);
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        if (hide)
        {
            exStyle |= WS_EX_TOOLWINDOW;
            exStyle &= ~WS_EX_APPWINDOW;
        }
        else
        {
            exStyle &= ~WS_EX_TOOLWINDOW;
            exStyle |= WS_EX_APPWINDOW;
        }

        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void SetClickThrough(Window window, bool clickThrough)
    {
        var hwnd = GetHandle(window);
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        if (clickThrough)
        {
            exStyle |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
        }

        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void RegisterGlobalHotkeys(IntPtr hwnd)
    {
        uint mods = MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT;
        RegisterHotKey(hwnd, HOTKEY_TOGGLE_VISIBILITY, mods, VK_H);
        RegisterHotKey(hwnd, HOTKEY_ANSWER_NOW, mods, VK_SPACE);
        RegisterHotKey(hwnd, HOTKEY_TOGGLE_LISTEN, mods, VK_L);
        RegisterHotKey(hwnd, HOTKEY_TOGGLE_CLICKTHROUGH, mods, VK_T);
        RegisterHotKey(hwnd, HOTKEY_TOGGLE_STEALTH, mods, VK_S);
        RegisterHotKey(hwnd, HOTKEY_ANALYZE_SCREEN, mods, VK_A);

        uint zoneMods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
        for (int i = 0; i < 6; i++)
        {
            RegisterHotKey(hwnd, HOTKEY_ZONE_1 + i, zoneMods, VK_1 + (uint)i);
        }
    }

    public static void UnregisterGlobalHotkeys(IntPtr hwnd)
    {
        UnregisterHotKey(hwnd, HOTKEY_TOGGLE_VISIBILITY);
        UnregisterHotKey(hwnd, HOTKEY_ANSWER_NOW);
        UnregisterHotKey(hwnd, HOTKEY_TOGGLE_LISTEN);
        UnregisterHotKey(hwnd, HOTKEY_TOGGLE_CLICKTHROUGH);
        UnregisterHotKey(hwnd, HOTKEY_TOGGLE_STEALTH);
        UnregisterHotKey(hwnd, HOTKEY_ANALYZE_SCREEN);

        for (int i = 0; i < 6; i++)
        {
            UnregisterHotKey(hwnd, HOTKEY_ZONE_1 + i);
        }
    }
}

