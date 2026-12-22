using System.Runtime.InteropServices;

namespace MagneticBorders.Settings;

/// <summary>Minimal user32 and dwmapi P/Invokes used for window placement, DPI, and foreground handling.</summary>
internal static class NativeMethods
{
    /// <summary>Screen point in physical pixels (Win32 POINT).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    /// <summary>Rectangle in pixels (Win32 RECT).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    /// <summary>The window's rectangle in screen coordinates, including its frame.</summary>
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out RECT r);
    /// <summary>The client area's size; its left and top are always 0.</summary>
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint hwnd, out RECT r);
    /// <summary>Converts a client point to screen coordinates.</summary>
    [DllImport("user32.dll")] public static extern bool ClientToScreen(nint hwnd, ref POINT p);

    /// <summary>How far the client area of <paramref name="hwnd"/> is inset from its window rectangle.</summary>
    public static Core.Insets ClientInsets(nint hwnd)
    {
        var origin = new POINT();
        if (!GetWindowRect(hwnd, out var w) || !GetClientRect(hwnd, out var c) || !ClientToScreen(hwnd, ref origin)) return default;
        return new Core.Insets(origin.X - w.Left, origin.Y - w.Top, w.Right - (origin.X + c.Right), w.Bottom - (origin.Y + c.Bottom));
    }

    /// <summary>Replaces a window's window procedure (GWLP_WNDPROC) and returns the previous one.</summary>
    [DllImport("user32.dll")] public static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    /// <summary>Passes a message on to a previous window procedure.</summary>
    [DllImport("user32.dll")] public static extern nint CallWindowProcW(nint previous, nint hwnd, uint msg, nint wParam, nint lParam);
    /// <summary>The default handling of a window message.</summary>
    [DllImport("user32.dll")] public static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    /// <summary>Moves, sizes, or (with SWP_FRAMECHANGED) recalculates the frame of a window.</summary>
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    /// <summary>Window long index of the window procedure.</summary>
    public const int GWLP_WNDPROC = -4;
    /// <summary>Message that asks a window how large its client area is.</summary>
    public const uint WM_NCCALCSIZE = 0x0083;
    /// <summary>Last message a window receives.</summary>
    public const uint WM_NCDESTROY = 0x0082;
    /// <summary>SetWindowPos flags: recalculate the frame only, without moving, sizing, reordering, or activating.</summary>
    public const uint SWP_FRAMEONLY = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020;

    /// <summary>Cursor position in screen coordinates; picks the monitor for the flyout.</summary>
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    /// <summary>DPI of the monitor a window is on (96 = 100 percent); 0 when the handle is invalid.</summary>
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    /// <summary>Asks Windows to give the window foreground; it may refuse.</summary>
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    /// <summary>Handle of the current foreground window; used by the flyout focus watch.</summary>
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    /// <summary>True when the window is minimized.</summary>
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    /// <summary>Shows, hides, minimizes, or restores a window.</summary>
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint hwnd, int cmd);
    /// <summary>ShowWindow command that restores a minimized window.</summary>
    public const int SW_RESTORE = 9;
    /// <summary>Sets a DWM window attribute (corner preference and border colour).</summary>
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    /// <summary>Extends the window frame into the client area by the given margins.</summary>
    [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS margins);

    /// <summary>Frame margins in pixels (Win32 MARGINS).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS { public int Left; public int Right; public int Top; public int Bottom; }

    /// <summary>DWM attribute id for the window corner preference.</summary>
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    /// <summary>DWM attribute id for the window border colour.</summary>
    public const int DWMWA_BORDER_COLOR = 34;
    /// <summary>Border colour value that makes DWM draw no border.</summary>
    public const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    /// <summary>Corner preference value: rounded corners.</summary>
    public const int DWMWCP_ROUND = 2;

    /// <summary>DPI scale factor for a window (1.0 at 96 DPI; 1.0 when the DPI is unknown).</summary>
    public static double ScaleFor(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }
}
