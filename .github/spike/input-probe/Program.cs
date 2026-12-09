// Throwaway experiment (not for merging): checks what real mouse input a hosted runner delivers.
// Usage: InputProbe.exe <out-dir> <label>
// Writes <label>.json, <label>.md, and a screenshot per probe to <out-dir>.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private static string _out = ".";
    private static string _label = "probe";
    private static readonly List<Dictionary<string, object?>> Results = new();
    private static readonly Dictionary<string, object?> Env = new();
    private static ProbeForm _form = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        _out = args.Length > 0 ? args[0] : ".";
        _label = args.Length > 1 ? args[1] : "probe";
        Directory.CreateDirectory(_out);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args.Contains("--resolution")) Env["set_resolution"] = Native.SetResolution(1920, 1080);
        if (args.Contains("--close-blockers")) Env["closed_windows"] = Native.CloseBlockers();
        Env["visible_windows"] = Native.VisibleWindows();
        CollectEnvironment();
        Hook.Start();
        _form = new ProbeForm();
        _form.Shown += async (_, _) =>
        {
            try { await Task.Run(RunProbes); }
            catch (Exception e) { Results.Add(new() { ["probe"] = "crash", ["ok"] = false, ["detail"] = e.ToString() }); }
            finally { _form.BeginInvoke(() => _form.Close()); }
        };
        Application.Run(_form);
        Hook.Stop();
        Write();
        return 0;
    }

    private static void CollectEnvironment()
    {
        Env["machine_arch"] = RuntimeInformation.OSArchitecture.ToString();
        Env["process_arch"] = RuntimeInformation.ProcessArchitecture.ToString();
        Env["os"] = Environment.OSVersion.VersionString;
        Env["user_interactive"] = Environment.UserInteractive;
        Env["session_id"] = Process.GetCurrentProcess().SessionId;
        Env["active_console_session"] = Native.WTSGetActiveConsoleSessionId();
        Env["screen"] = $"{Native.GetSystemMetrics(0)}x{Native.GetSystemMetrics(1)}";
        Env["virtual_screen"] = $"{Native.GetSystemMetrics(76)},{Native.GetSystemMetrics(77)} {Native.GetSystemMetrics(78)}x{Native.GetSystemMetrics(79)}";
        Env["monitors"] = Native.GetSystemMetrics(80);
        Env["dpi"] = Native.GetDpiForSystem();
        Env["input_desktop"] = Native.InputDesktopName();
        Env["thread_desktop"] = Native.DesktopName(Native.GetThreadDesktop(Native.GetCurrentThreadId()));
        Env["integrity"] = Native.IntegrityLevel();
        Env["remote_session"] = Native.GetSystemMetrics(0x1000) != 0;
        Env["foreground_before"] = Native.WindowText(Native.GetForegroundWindow());
    }

    private static void RunProbes()
    {
        Thread.Sleep(500);
        Probe("set_cursor_pos", () =>
        {
            var target = new Point(_form.Center.X, _form.Center.Y);
            bool ok = Native.SetCursorPos(target.X, target.Y);
            Native.GetCursorPos(out var p);
            return (ok && p.X == target.X && p.Y == target.Y, $"SetCursorPos={ok}, cursor now {p.X},{p.Y}, wanted {target.X},{target.Y}");
        });
        Probe("sendinput_move", () =>
        {
            var start = Hook.Count;
            var target = new Point(_form.Center.X + 40, _form.Center.Y + 20);
            uint sent = Input.MoveTo(target);
            Thread.Sleep(150);
            Native.GetCursorPos(out var p);
            var seen = Hook.Count - start;
            return (p.X == target.X && p.Y == target.Y, $"SendInput sent {sent} (error {Marshal.GetLastWin32Error()}), cursor {p.X},{p.Y}, wanted {target.X},{target.Y}, LL hook saw {seen} events ({Hook.Injected} injected so far)");
        });
        Probe("click_button", () =>
        {
            Foreground();
            var before = _form.Clicks;
            var b = _form.ButtonCenter;
            Input.MoveTo(b);
            Thread.Sleep(100);
            Input.Button(down: true);
            Thread.Sleep(60);
            Input.Button(down: false);
            Thread.Sleep(300);
            return (_form.Clicks > before, $"button clicks {before} -> {_form.Clicks}; foreground {Native.WindowText(Native.GetForegroundWindow())}");
        });
        Probe("drag_caption", () =>
        {
            Foreground();
            var before = _form.ScreenBounds;
            var grab = new Point(before.Left + 150, before.Top + _form.CaptionHeight / 2);
            var hit = Native.HitTest(_form.Handle, grab);
            Drag(grab, new Point(grab.X + 120, grab.Y + 60));
            var after = _form.ScreenBounds;
            return (after.Left != before.Left || after.Top != before.Top, $"hit test {hit} (2 = caption); bounds {Fmt(before)} -> {Fmt(after)}");
        });
        Probe("drag_right_border", () =>
        {
            Foreground();
            var before = _form.ScreenBounds;
            var grab = Native.FindHit(_form.Handle, before, edge: 11 /* HTRIGHT */);
            if (grab is null) return (false, $"no HTRIGHT point found on {Fmt(before)}");
            Drag(grab.Value, new Point(grab.Value.X + 150, grab.Value.Y));
            var after = _form.ScreenBounds;
            return (after.Width != before.Width, $"grab {grab.Value.X},{grab.Value.Y}; bounds {Fmt(before)} -> {Fmt(after)}");
        });
        Probe("drag_with_shift", () =>
        {
            // FancyZones snaps when Shift is held during a window drag. This only checks that the key reaches the hook path.
            Foreground();
            var before = _form.ScreenBounds;
            var grab = new Point(before.Left + 150, before.Top + _form.CaptionHeight / 2);
            Input.Key(0x10, down: true);
            Drag(grab, new Point(grab.X - 80, grab.Y + 40));
            Input.Key(0x10, down: false);
            var after = _form.ScreenBounds;
            return (after.Left != before.Left, $"bounds {Fmt(before)} -> {Fmt(after)}; LL keyboard events seen {Hook.Keys}");
        });
        Env["ll_mouse_events_total"] = Hook.Count;
        Env["ll_mouse_injected_total"] = Hook.Injected;
        Env["ll_keyboard_events_total"] = Hook.Keys;
    }

    private static void Foreground()
    {
        _form.Invoke(() => { _form.Activate(); Native.SetForegroundWindow(_form.Handle); });
        Thread.Sleep(150);
    }

    private static void Drag(Point from, Point to)
    {
        Input.MoveTo(from);
        Thread.Sleep(120);
        Input.Button(down: true);
        Thread.Sleep(120);
        const int steps = 15;
        for (int i = 1; i <= steps; i++)
        {
            Input.MoveTo(new Point(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
            Thread.Sleep(25);
        }
        Thread.Sleep(120);
        Input.Button(down: false);
        Thread.Sleep(400);
    }

    private static void Probe(string name, Func<(bool ok, string detail)> run)
    {
        var sw = Stopwatch.StartNew();
        (bool ok, string detail) r;
        try { r = run(); } catch (Exception e) { r = (false, e.Message); }
        var shot = Screenshot(name);
        Results.Add(new() { ["probe"] = name, ["ok"] = r.ok, ["detail"] = r.detail, ["ms"] = sw.ElapsedMilliseconds, ["screenshot"] = shot });
    }

    private static string? Screenshot(string name)
    {
        try
        {
            int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1);
            using var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(0, 0, 0, 0, new Size(w, h));
            var file = $"{_label}-{name}.png";
            bmp.Save(Path.Combine(_out, file));
            return file;
        }
        catch (Exception e) { return "failed: " + e.Message; }
    }

    private static string Fmt(Rectangle r) => $"{r.Left},{r.Top} {r.Width}x{r.Height}";

    private static void Write()
    {
        var doc = new Dictionary<string, object?> { ["label"] = _label, ["environment"] = Env, ["probes"] = Results };
        File.WriteAllText(Path.Combine(_out, _label + ".json"), JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
        var md = new StringBuilder();
        md.AppendLine($"### {_label}").AppendLine();
        foreach (var (k, v) in Env) md.AppendLine($"- {k}: `{(v is IEnumerable<string> l ? string.Join(" ; ", l) : v)}`");
        md.AppendLine().AppendLine("| Probe | Result | Detail |").AppendLine("|---|---|---|");
        foreach (var r in Results) md.AppendLine($"| {r["probe"]} | {((bool)r["ok"]! ? "works" : "FAILS")} | {r["detail"]?.ToString()?.Replace("|", "/").Replace("\n", " ")} |");
        File.WriteAllText(Path.Combine(_out, _label + ".md"), md.ToString());
        Console.WriteLine(md.ToString());
    }
}

internal sealed class ProbeForm : Form
{
    private readonly Button _button;
    public int Clicks;

    public ProbeForm()
    {
        Text = "Input probe";
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(200, 200, 640, 420);
        TopMost = true;
        _button = new Button { Text = "Click me", Bounds = new Rectangle(40, 40, 160, 50) };
        _button.Click += (_, _) => Interlocked.Increment(ref Clicks);
        Controls.Add(_button);
    }

    public Rectangle ScreenBounds => (Rectangle)Invoke(() => { Native.GetWindowRect(Handle, out var r); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); });
    public Point Center => (Point)Invoke(() => { var b = ScreenBounds; return new Point(b.Left + b.Width / 2, b.Top + b.Height / 2); });
    public Point ButtonCenter => (Point)Invoke(() => _button.PointToScreen(new Point(_button.Width / 2, _button.Height / 2)));
    public int CaptionHeight => (int)Invoke(() => RectangleToScreen(ClientRectangle).Top - ScreenBounds.Top);
}

internal static class Input
{
    public static uint MoveTo(Point p)
    {
        int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77);
        int vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);
        var mi = new Native.MOUSEINPUT
        {
            dx = (int)Math.Round((p.X - vx) * 65535.0 / Math.Max(1, vw - 1)),
            dy = (int)Math.Round((p.Y - vy) * 65535.0 / Math.Max(1, vh - 1)),
            dwFlags = 0x0001 | 0x8000 | 0x4000, // MOVE | ABSOLUTE | VIRTUALDESK
        };
        return Send(new Native.INPUT { type = 0, u = new Native.InputUnion { mi = mi } });
    }

    public static uint Button(bool down) =>
        Send(new Native.INPUT { type = 0, u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = down ? 0x0002u : 0x0004u } } });

    public static uint Key(ushort vk, bool down) =>
        Send(new Native.INPUT { type = 1, u = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = down ? 0u : 0x0002u } } });

    private static uint Send(Native.INPUT input) => Native.SendInput(1, new[] { input }, Marshal.SizeOf<Native.INPUT>());
}

/// A low-level mouse and keyboard hook on its own thread, counting what reaches it.
internal static class Hook
{
    private static Thread? _thread;
    private static uint _threadId;
    private static Native.HookProc? _mouse, _keys;
    public static int Count, Injected, Keys;

    public static void Start()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            _mouse = (code, w, l) =>
            {
                if (code >= 0)
                {
                    Interlocked.Increment(ref Count);
                    var flags = Marshal.ReadInt32(l, 12);
                    if ((flags & 1) != 0) Interlocked.Increment(ref Injected);
                }
                return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            _keys = (code, w, l) =>
            {
                if (code >= 0) Interlocked.Increment(ref Keys);
                return Native.CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            var hm = Native.SetWindowsHookEx(14, _mouse, Native.GetModuleHandle(null), 0);
            var hk = Native.SetWindowsHookEx(13, _keys, Native.GetModuleHandle(null), 0);
            ready.Set();
            while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            Native.UnhookWindowsHookEx(hm);
            Native.UnhookWindowsHookEx(hk);
        }) { IsBackground = true };
        _thread.Start();
        ready.Wait(2000);
    }

    public static void Stop() => Native.PostThreadMessage(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);
}

internal static class Native
{
    public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint t, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr d);
    [DllImport("user32.dll")] public static extern IntPtr GetThreadDesktop(uint t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformation(IntPtr o, int index, StringBuilder s, int n, out int needed);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);

    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettings(ref DEVMODE dm, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string? dev, int mode, ref DEVMODE dm);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    public static string SetResolution(int w, int h)
    {
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettings(null, -1, ref dm)) return "EnumDisplaySettings failed";
        dm.dmPelsWidth = w; dm.dmPelsHeight = h; dm.dmFields = 0x80000 | 0x100000;
        return $"ChangeDisplaySettings -> {ChangeDisplaySettings(ref dm, 0)} (0 = ok)";
    }

    public static List<string> VisibleWindows()
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowRect(h, out var r) && r.Right > r.Left)
            {
                GetWindowThreadProcessId(h, out var pid);
                string proc; try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { proc = "?"; }
                var t = WindowText(h);
                if (!t.EndsWith("\"\"")) list.Add($"{t} [{proc}] {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}");
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// Closes visible top-level windows of other processes that can sit over the probe, except the shell's.
    public static List<string> CloseBlockers()
    {
        var closed = new List<string>();
        var self = Environment.ProcessId;
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "explorer", "hosted-compute-agent", "Runner.Listener", "Runner.Worker", "pwsh", "conhost", "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost" };
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            string proc; try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { return true; }
            var t = WindowText(h);
            if (keep.Contains(proc) && !t.Contains("Microsoft account")) return true;
            if (t.EndsWith("\"\"")) return true;
            PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
            closed.Add($"{t} [{proc}]");
            return true;
        }, IntPtr.Zero);
        Thread.Sleep(1500);
        // Anything that is still over the desktop: the foreground window and "Microsoft account" windows are hidden.
        var fg = GetForegroundWindow();
        closed.Add($"foreground after close {WindowText(fg)}");
        EnumWindows((h, _) =>
        {
            var t = WindowText(h);
            if (IsWindowVisible(h) && t.Contains("Microsoft account")) { ShowWindow(h, 0); closed.Add($"hid {t}"); }
            return true;
        }, IntPtr.Zero);
        if (fg != IntPtr.Zero && WindowText(fg).Contains("Microsoft account")) { ShowWindow(fg, 0); closed.Add($"hid foreground {WindowText(fg)}"); }
        Thread.Sleep(800);
        closed.Add($"foreground now {WindowText(GetForegroundWindow())}");
        return closed;
    }

    public static string WindowText(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return $"0x{h:x} \"{s}\""; }

    public static string DesktopName(IntPtr d)
    {
        if (d == IntPtr.Zero) return "(none)";
        var s = new StringBuilder(256);
        return GetUserObjectInformation(d, 2, s, 512, out _) ? s.ToString() : "(unknown)";
    }

    public static string InputDesktopName()
    {
        var d = OpenInputDesktop(0, false, 0x0001);
        if (d == IntPtr.Zero) return $"cannot open (error {Marshal.GetLastWin32Error()}): locked or a secure desktop";
        try { return DesktopName(d); } finally { CloseDesktop(d); }
    }

    public static string IntegrityLevel()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        var p = new System.Security.Principal.WindowsPrincipal(id);
        return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) ? "administrator (elevated)" : "standard";
    }

    public static int HitTest(IntPtr h, Point p) =>
        (int)SendMessage(h, 0x0084, IntPtr.Zero, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));

    public static Point? FindHit(IntPtr h, Rectangle bounds, int edge)
    {
        int y = bounds.Top + bounds.Height / 2;
        for (int x = bounds.Right + 8; x >= bounds.Right - 12; x--)
        {
            var p = new Point(x, y);
            if (HitTest(h, p) == edge) return p;
        }
        return null;
    }
}
