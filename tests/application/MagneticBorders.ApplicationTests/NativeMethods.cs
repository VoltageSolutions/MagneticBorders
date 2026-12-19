using System.Runtime.InteropServices;

namespace MagneticBorders.ApplicationTests;

internal static class NativeMethods
{
    public const uint WmClose = 0x0010;
    public const uint BmClick = 0x00F5;

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved2Ptr, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateRestrictedToken(IntPtr existing, uint flags, uint disableCount, SidAndAttributes[]? sidsToDisable,
        uint deleteCount, IntPtr privilegesToDelete, uint restrictCount, IntPtr sidsToRestrict, out IntPtr newToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSidToSidW(string sid, out IntPtr result);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref SidAndAttributes info, int length);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string application, IntPtr commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInformation info);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("advapi32.dll")]
    private static extern int GetLengthSid(IntPtr sid);

    /// <summary>
    /// Starts <paramref name="exe"/> the way Windows starts an app for an administrator without elevation: a filtered
    /// (LUA) copy of this process's token with the Administrators group deny-only, the most privileges removed, and
    /// medium integrity. Returns the process id. Throws Win32Exception when Windows refuses.
    /// </summary>
    public static int StartWithoutElevation(string exe)
    {
        const uint TokenAll = 0x000F01FF;
        const uint DisableMaxPrivilege = 0x1, LuaToken = 0x4;
        const int TokenIntegrityLevel = 25;
        const uint GroupIntegrity = 0x20;
        if (!OpenProcessToken(GetCurrentProcess(), TokenAll, out var token)) { throw new System.ComponentModel.Win32Exception(); }
        IntPtr admins = IntPtr.Zero, medium = IntPtr.Zero, filtered = IntPtr.Zero;
        try
        {
            if (!ConvertStringSidToSidW("S-1-5-32-544", out admins) || !ConvertStringSidToSidW("S-1-16-8192", out medium))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            var disable = new[] { new SidAndAttributes { Sid = admins } };
            if (!CreateRestrictedToken(token, DisableMaxPrivilege | LuaToken, 1, disable, 0, IntPtr.Zero, 0, IntPtr.Zero, out filtered))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            var label = new SidAndAttributes { Sid = medium, Attributes = GroupIntegrity };
            if (!SetTokenInformation(filtered, TokenIntegrityLevel, ref label, Marshal.SizeOf<SidAndAttributes>() + GetLengthSid(medium)))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            var startup = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>() };
            if (!CreateProcessAsUserW(filtered, exe, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, false, 0,
                IntPtr.Zero, Path.GetDirectoryName(exe)!, ref startup, out var info))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            CloseHandle(info.Thread);
            CloseHandle(info.Process);
            return info.ProcessId;
        }
        finally
        {
            if (filtered != IntPtr.Zero) { CloseHandle(filtered); }
            if (admins != IntPtr.Zero) { LocalFree(admins); }
            if (medium != IntPtr.Zero) { LocalFree(medium); }
            CloseHandle(token);
        }
    }

    /// <summary>Whether <paramref name="process"/> runs elevated (TokenElevation), or null when its token cannot be read.</summary>
    public static bool? IsElevated(System.Diagnostics.Process process)
    {
        const uint TokenQuery = 0x0008;
        const int TokenElevation = 20;
        if (!OpenProcessToken(process.Handle, TokenQuery, out var token)) { return null; }
        try { return GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _) ? elevated != 0 : null; }
        finally { CloseHandle(token); }
    }

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hwnd, char[] name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hwnd, char[] text, int max);

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);

    public static string ClassName(IntPtr hwnd)
    {
        var buffer = new char[256];
        return new string(buffer, 0, GetClassName(hwnd, buffer, buffer.Length));
    }

    public static string Text(IntPtr hwnd)
    {
        var buffer = new char[512];
        return new string(buffer, 0, GetWindowText(hwnd, buffer, buffer.Length));
    }

    /// <summary>The visible top-level windows of a process.</summary>
    public static List<IntPtr> WindowsOf(int processId)
    {
        var found = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (GetWindowThreadProcessId(hwnd, out var pid) != 0 && pid == (uint)processId && IsWindowVisible(hwnd))
            {
                found.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The first child of a dialog with the given window class, or zero.</summary>
    public static IntPtr ChildOfClass(IntPtr dialog, string className)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(dialog, (child, _) =>
        {
            if (ClassName(child) != className) { return true; }
            found = child;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The text of the static controls of a dialog, joined by new lines.</summary>
    public static string DialogText(IntPtr dialog)
    {
        var parts = new List<string>();
        EnumChildWindows(dialog, (child, _) =>
        {
            if (ClassName(child) == "Static" && Text(child) is { Length: > 0 } t) { parts.Add(t); }
            return true;
        }, IntPtr.Zero);
        return string.Join("\n", parts);
    }
}
