// Throwaway experiment (not for merging): FancyZones, Grab And Move, and Magnetic Borders on a hosted runner.
// Usage: PowerToysProbe.exe <out-dir> <engine-log> <engine-settings>
// Writes probe.json, probe.md, and a screenshot per probe to <out-dir>.
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private static string _out = ".";
    private static string _log = "";
    private static string _settings = "";
    private static readonly List<Dictionary<string, object?>> Results = new();
    private static readonly Dictionary<string, object?> Env = new();
    private static ProbeForm _a = null!, _b = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        _out = args[0];
        _log = args[1];
        _settings = args[2];
        Directory.CreateDirectory(_out);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        // Live drags need "Show window contents while dragging"; hosted runners have it off.
        Native.SystemParametersInfo(0x0025, 1, IntPtr.Zero, 0x0002);
        Env["screen"] = $"{Native.GetSystemMetrics(0)}x{Native.GetSystemMetrics(1)}";
        Env["work_area"] = Fmt(Screen.PrimaryScreen!.WorkingArea);
        Env["powertoys_processes"] = Process.GetProcesses().Where(p => p.ProcessName.StartsWith("PowerToys", StringComparison.OrdinalIgnoreCase)).Select(p => p.ProcessName).OrderBy(n => n).ToList();
        Env["engine_running"] = Process.GetProcessesByName("MagneticBorders.Cpp").Length > 0;
        _a = new ProbeForm("Window A", new Rectangle(300, 250, 600, 420));
        _b = new ProbeForm("Window B", new Rectangle(1000, 250, 600, 420));
        _b.Show();
        _a.Shown += async (_, _) =>
        {
            try { await Task.Run(RunProbes); }
            catch (Exception e) { Results.Add(new() { ["probe"] = "crash", ["ok"] = false, ["detail"] = e.ToString() }); }
            finally { _a.BeginInvoke(() => { _b.Close(); _a.Close(); }); }
        };
        Application.Run(_a);
        Write();
        return 0;
    }

    private static void RunProbes()
    {
        Thread.Sleep(1500);
        var work = Screen.PrimaryScreen!.WorkingArea;

        // 1. FancyZones: a Shift drag of A's title bar to the left of the screen should snap A into the left zone.
        Probe("fz_shift_drag_A_left", () =>
        {
            var before = _a.Frame;
            int log0 = LogLines();
            Foreground(_a);
            var grab = new Point(_a.Bounds2.Left + 200, _a.Bounds2.Top + _a.CaptionHeight / 2);
            Input.Key(0x10, true);
            Drag(grab, new Point(work.Left + 150, work.Top + work.Height / 2), left: true);
            Input.Key(0x10, false);
            Thread.Sleep(500);
            var after = _a.Frame;
            bool resized = after.Width != before.Width || after.Height != before.Height;
            return (resized, $"frame {Fmt(before)} -> {Fmt(after)} (a size change on a move means FancyZones snapped it); engine log: {NewLog(log0)}");
        });

        // 2. FancyZones: B into the zone next to A.
        Probe("fz_shift_drag_B_middle", () =>
        {
            var before = _b.Frame;
            int log0 = LogLines();
            Foreground(_b);
            var grab = new Point(_b.Bounds2.Left + 200, _b.Bounds2.Top + _b.CaptionHeight / 2);
            Input.Key(0x10, true);
            Drag(grab, new Point(work.Left + work.Width / 2, work.Top + work.Height / 2), left: true);
            Input.Key(0x10, false);
            Thread.Sleep(500);
            var after = _b.Frame;
            return (after.Width != before.Width || after.Height != before.Height, $"frame {Fmt(before)} -> {Fmt(after)}; engine log: {NewLog(log0)}");
        });

        Probe("zoned_gap", () =>
        {
            var a = _a.Frame; var b = _b.Frame;
            return (true, $"A {Fmt(a)}, B {Fmt(b)}, visible gap B.left - A.right = {b.Left - a.Right} px, tops {a.Top}/{b.Top}, bottoms {a.Bottom}/{b.Bottom}");
        });

        // 3. Magnetic coupling between the zoned windows, at the engine's default coupling zone (12 px), then at 24 px.
        foreach (var tolerance in new[] { 12, 24 })
        {
            Probe($"mb_couples_zoned_border_tolerance_{tolerance}", () =>
            {
                SetTolerance(tolerance);
                Thread.Sleep(800);
                var a0 = _a.Frame; var b0 = _b.Frame;
                int log0 = LogLines();
                Foreground(_a);
                var grab = Native.FindHit(_a.Handle, _a.Bounds2, 11);
                if (grab is null) return (false, "no HTRIGHT point on A");
                Drag(grab.Value, new Point(grab.Value.X + 60, grab.Value.Y), left: true);
                var a1 = _a.Frame; var b1 = _b.Frame;
                bool coupled = b1.Left - b0.Left == a1.Right - a0.Right && a1.Right != a0.Right;
                return (coupled, $"A right {a0.Right} -> {a1.Right}, B left {b0.Left} -> {b1.Left}; engine log: {NewLog(log0)}");
            });
        }
        SetTolerance(12);

        // 4. Grab And Move: Alt + left drag inside B's client area moves it, and Magnetic Borders does not hear about it.
        Probe("gam_alt_drag_B", () =>
        {
            var before = _b.Frame;
            int log0 = LogLines();
            var c = _b.ClientCenter;
            Input.Key(0x12, true);
            Drag(c, new Point(c.X + 120, c.Y + 80), left: true);
            Input.Key(0x12, false);
            Thread.Sleep(300);
            var after = _b.Frame;
            return (after.Left != before.Left || after.Top != before.Top, $"frame {Fmt(before)} -> {Fmt(after)}; engine log: {NewLog(log0)}");
        });

        // 5. Grab And Move: Alt + right drag near B's right edge resizes it.
        Probe("gam_alt_right_resize_B", () =>
        {
            var before = _b.Frame;
            int log0 = LogLines();
            var from = new Point(before.Right - 40, before.Top + before.Height / 2);
            Input.Key(0x12, true);
            Drag(from, new Point(from.X + 100, from.Y), left: false);
            Input.Key(0x12, false);
            Thread.Sleep(300);
            var after = _b.Frame;
            return (after.Width != before.Width, $"frame {Fmt(before)} -> {Fmt(after)}; engine log: {NewLog(log0)}");
        });

        // 6. Grab And Move toward A: with Magnetic attraction on, a title bar drag would snap B to A's edge. An Alt drag
        // ends where the mouse leaves it.
        Probe("gam_alt_drag_B_near_A", () =>
        {
            var a = _a.Frame; var before = _b.Frame;
            int log0 = LogLines();
            var c = _b.ClientCenter;
            int dx = (a.Right + 10) - before.Left; // leave B's left edge 10 px right of A's right edge
            Input.Key(0x12, true);
            Drag(c, new Point(c.X + dx, c.Y), left: true);
            Input.Key(0x12, false);
            Thread.Sleep(300);
            var after = _b.Frame;
            return (true, $"aimed B.left at {a.Right + 10}; B {Fmt(before)} -> {Fmt(after)}; gap to A now {after.Left - a.Right} px (0 would mean it snapped); engine log: {NewLog(log0)}");
        });

        // 7. The same approach by the title bar, without Alt: Magnetic attraction should snap B to A's edge.
        Probe("mb_title_drag_B_near_A", () =>
        {
            var a = _a.Frame; var before = _b.Frame;
            int log0 = LogLines();
            Foreground(_b);
            var grab = new Point(_b.Bounds2.Left + 200, _b.Bounds2.Top + _b.CaptionHeight / 2);
            int dx = (a.Right + 10) - before.Left;
            Drag(grab, new Point(grab.X + dx, grab.Y), left: true);
            var after = _b.Frame;
            return (after.Left - a.Right is >= -1 and <= 1, $"aimed B.left at {a.Right + 10}; B {Fmt(before)} -> {Fmt(after)}; gap to A now {after.Left - a.Right} px; engine log: {NewLog(log0)}");
        });
    }

    private static void SetTolerance(int px)
    {
        var json = File.ReadAllText(_settings);
        json = System.Text.RegularExpressions.Regex.Replace(json, "\"tolerance_px\":\\s*\\d+", $"\"tolerance_px\":{px}");
        File.WriteAllText(_settings, json);
    }

    private static int LogLines() => ReadLog().Length;

    private static string NewLog(int from)
    {
        var lines = ReadLog().Skip(from)
            .Where(l => l.Contains("move start") || l.Contains("resize start") || l.Contains("move end") || l.Contains("resize end") || l.Contains("snap hold") || l.Contains("coupled") || l.Contains("seam"))
            .Select(l => l.Length > 24 ? l[24..] : l).Take(8).ToList();
        return lines.Count == 0 ? "(nothing)" : string.Join(" / ", lines);
    }

    private static string[] ReadLog()
    {
        try
        {
            using var s = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            return r.ReadToEnd().Split('\n');
        }
        catch (IOException) { return Array.Empty<string>(); }
    }

    private static void Foreground(ProbeForm f)
    {
        f.Invoke(() => { f.Activate(); Native.SetForegroundWindow(f.Handle); });
        Thread.Sleep(200);
    }

    private static void Drag(Point from, Point to, bool left)
    {
        Input.MoveTo(from);
        Thread.Sleep(150);
        Input.Button(left, down: true);
        Thread.Sleep(150);
        const int steps = 30;
        for (int i = 1; i <= steps; i++)
        {
            Input.MoveTo(new Point(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps));
            Thread.Sleep(25);
        }
        Thread.Sleep(250);
        Input.Button(left, down: false);
        Thread.Sleep(600);
    }

    private static void Probe(string name, Func<(bool ok, string detail)> run)
    {
        (bool ok, string detail) r;
        try { r = run(); } catch (Exception e) { r = (false, e.Message); }
        Results.Add(new() { ["probe"] = name, ["ok"] = r.ok, ["detail"] = r.detail, ["screenshot"] = Screenshot(name) });
    }

    private static string? Screenshot(string name)
    {
        try
        {
            int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1);
            using var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(0, 0, 0, 0, new Size(w, h));
            var file = $"{name}.png";
            bmp.Save(Path.Combine(_out, file));
            return file;
        }
        catch (Exception e) { return "failed: " + e.Message; }
    }

    private static string Fmt(Rectangle r) => $"{r.Left},{r.Top}-{r.Right},{r.Bottom} ({r.Width}x{r.Height})";

    private static void Write()
    {
        var doc = new Dictionary<string, object?> { ["environment"] = Env, ["probes"] = Results };
        File.WriteAllText(Path.Combine(_out, "probe.json"), JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
        var md = new StringBuilder();
        foreach (var (k, v) in Env) md.AppendLine($"- {k}: `{(v is IEnumerable<string> l ? string.Join(", ", l) : v)}`");
        md.AppendLine().AppendLine("| Probe | Result | Detail |").AppendLine("|---|---|---|");
        foreach (var r in Results) md.AppendLine($"| {r["probe"]} | {((bool)r["ok"]! ? "yes" : "no")} | {r["detail"]?.ToString()?.Replace("|", "/").Replace("\n", " ")} |");
        File.WriteAllText(Path.Combine(_out, "probe.md"), md.ToString());
        Console.WriteLine(md.ToString());
    }
}

internal sealed class ProbeForm : Form
{
    public ProbeForm(string title, Rectangle bounds)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        BackColor = title.EndsWith('A') ? Color.LightSteelBlue : Color.MistyRose;
    }

    /// <summary>The window rect, with the invisible resize borders.</summary>
    public Rectangle Bounds2 => (Rectangle)Invoke(() => { Native.GetWindowRect(Handle, out var r); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); });

    /// <summary>The visible frame (DWM extended frame bounds), what a user sees and what the engines line up.</summary>
    public Rectangle Frame => (Rectangle)Invoke(() =>
    {
        Native.DwmGetWindowAttribute(Handle, 9, out var r, Marshal.SizeOf<Native.RECT>());
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    });

    public Point ClientCenter => (Point)Invoke(() => PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2)));
    public int CaptionHeight => (int)Invoke(() => RectangleToScreen(ClientRectangle).Top - Bounds2.Top);
}

internal static class Input
{
    public static void MoveTo(Point p)
    {
        int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77);
        int vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);
        var mi = new Native.MOUSEINPUT
        {
            dx = (int)Math.Round((p.X - vx) * 65535.0 / Math.Max(1, vw - 1)),
            dy = (int)Math.Round((p.Y - vy) * 65535.0 / Math.Max(1, vh - 1)),
            dwFlags = 0x0001 | 0x8000 | 0x4000, // MOVE | ABSOLUTE | VIRTUALDESK
        };
        Send(new Native.INPUT { type = 0, u = new Native.InputUnion { mi = mi } });
    }

    public static void Button(bool left, bool down)
    {
        uint flags = left ? (down ? 0x0002u : 0x0004u) : (down ? 0x0008u : 0x0010u);
        Send(new Native.INPUT { type = 0, u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = flags } } });
    }

    public static void Key(ushort vk, bool down) =>
        Send(new Native.INPUT { type = 1, u = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = down ? 0u : 0x0002u } } });

    private static void Send(Native.INPUT input) => Native.SendInput(1, new[] { input }, Marshal.SizeOf<Native.INPUT>());
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion u; }
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint ini);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);

    /// <summary>A point on the window's outer edge whose hit test is <paramref name="edge"/> (11 = HTRIGHT).</summary>
    public static Point? FindHit(IntPtr h, Rectangle bounds, int edge)
    {
        int y = bounds.Top + bounds.Height / 2;
        for (int x = bounds.Right - 1; x > bounds.Right - 20; x--)
        {
            if (HitTest(h, new Point(x, y)) == edge) return new Point(x, y);
        }
        return null;
    }

    public static int HitTest(IntPtr h, Point p) =>
        (int)SendMessage(h, 0x0084, IntPtr.Zero, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
}
