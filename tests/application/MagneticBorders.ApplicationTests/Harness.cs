using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>Where the published apps and the test output are.</summary>
internal static class Paths
{
    /// <summary>The repo root: the folder with build.ps1 above the test assembly.</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    /// <summary>The architecture of the published apps under test: the machine's own.</summary>
    public static string Arch { get; } = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    /// <summary>The published apps: artifacts/&lt;part&gt;/&lt;arch&gt;/, or MB_ARTIFACTS when set.</summary>
    public static string Artifacts { get; } =
        Environment.GetEnvironmentVariable("MB_ARTIFACTS") is { Length: > 0 } a ? a : Path.Combine(RepoRoot, "artifacts");

    /// <summary>Screenshots and engine logs of failed tests: artifacts/test-results/application-diagnostics.</summary>
    public static string Diagnostics { get; } = Path.Combine(RepoRoot, "artifacts", "test-results", "application-diagnostics");

    /// <summary>The engine's data folder: settings.json and logs\.</summary>
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagneticBorders");

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "build.ps1"))) { return dir.FullName; }
        }
        throw new InvalidOperationException("build.ps1 was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>What the engine reports for {"cmd":"status"} (PIPE-010).</summary>
internal sealed record EngineStatus(string Engine, bool Enabled, int Drags, int CoupledDrags);

/// <summary>One published engine, started for a test and quit at its end.</summary>
internal sealed class Engine : IDisposable
{
    private Engine(string name, Process process)
    {
        Name = name;
        Process = process;
    }

    /// <summary>cpp or rust.</summary>
    public string Name { get; }

    public Process Process { get; }

    public static string ExePath(string name)
    {
        var file = name switch
        {
            "cpp" => "MagneticBorders.Cpp.exe",
            "rust" => "magnetic-borders-rs.exe",
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "cpp or rust"),
        };
        return Path.Combine(Paths.Artifacts, name, Paths.Arch, file);
    }

    /// <summary>Starts the published engine and waits until its pipe answers.</summary>
    public static Engine Start(string name)
    {
        StopLeftovers();
        var exe = ExePath(name);
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException($"{exe} is missing. Publish it first: ./build.ps1 -Target {name} -Steps restore,build,publish", exe);
        }
        var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })
            ?? throw new InvalidOperationException("The engine did not start: " + exe);
        return WaitUntilItAnswers(name, process);
    }

    /// <summary>
    /// Starts the published engine without administrator rights, from a test that has them: <c>runas /trustlevel</c>
    /// gives it a basic user token, whose Administrators group is deny-only. Waits until its pipe answers.
    /// </summary>
    public static Engine StartWithoutElevation(string name)
    {
        StopLeftovers();
        var exe = ExePath(name);
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException($"{exe} is missing. Publish it first: ./build.ps1 -Target {name} -Steps restore,build,publish", exe);
        }
        var info = new ProcessStartInfo("runas.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) };
        info.ArgumentList.Add("/trustlevel:0x20000");
        info.ArgumentList.Add(exe);
        using (var runas = Process.Start(info) ?? throw new InvalidOperationException("runas did not start"))
        {
            if (!runas.WaitForExit(10000)) { runas.Kill(); throw new TimeoutException("runas did not exit within 10 seconds."); }
        }
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                string? path;
                try { path = p.MainModule?.FileName; }
                catch (System.ComponentModel.Win32Exception) { path = null; }
                if (string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) { return WaitUntilItAnswers(name, p); }
                p.Dispose();
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"runas did not start the {name} engine within 10 seconds.");
    }

    private static Engine WaitUntilItAnswers(string name, Process process)
    {
        var engine = new Engine(name, process);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (process.HasExited) { throw new InvalidOperationException($"The {name} engine exited at start with code {process.ExitCode}."); }
            if (TryStatus() is { } status)
            {
                Assert.Equal(name, status.Engine);
                return engine;
            }
            Thread.Sleep(100);
        }
        var why = WhyNoAnswer(process);
        engine.Dispose();
        throw new TimeoutException($"The {name} engine did not answer on its pipe within 10 seconds. {why}");
    }

    /// <summary>What can keep a started engine from answering: a dialog it shows, or another engine running.</summary>
    private static string WhyNoAnswer(Process started)
    {
        var parts = new List<string>();
        foreach (var hwnd in NativeMethods.WindowsOf(started.Id))
        {
            if (NativeMethods.ClassName(hwnd) == "#32770")
            {
                parts.Add($"It shows a dialog: \"{NativeMethods.Text(hwnd)}: {NativeMethods.DialogText(hwnd)}\".");
            }
        }
        foreach (var exe in ProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(exe))
            {
                using (p)
                {
                    if (p.Id == started.Id) { continue; }
                    string path;
                    try { path = p.MainModule?.FileName ?? "?"; }
                    catch (System.ComponentModel.Win32Exception) { path = "(path not readable)"; }
                    parts.Add($"Another engine is running: {path} (pid {p.Id}).");
                }
            }
        }
        return parts.Count == 0 ? "It shows no dialog, and no other engine is running." : string.Join(" ", parts);
    }

    /// <summary>
    /// Stops engines left running from the published apps under test, for example by a failed test, so they cannot
    /// hold the single-instance mutex (ENG-010) for the next start. An installed engine elsewhere is left alone.
    /// </summary>
    private static void StopLeftovers()
    {
        foreach (var exe in new[] { "MagneticBorders.Cpp", "magnetic-borders-rs" })
        {
            foreach (var p in Process.GetProcessesByName(exe))
            {
                using (p)
                {
                    string? path;
                    try { path = p.MainModule?.FileName; }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    if (path is not null && path.StartsWith(Paths.Artifacts, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                }
            }
        }
    }

    /// <summary>The process names an engine runs under: the published C++ and Rust engines, and the installed app.</summary>
    public static IReadOnlyList<string> ProcessNames { get; } = ["MagneticBorders.Cpp", "magnetic-borders-rs", "MagneticBorders"];

    /// <summary>Whether any engine holds the single-instance mutex (ENG-010) in this session, answering or not.</summary>
    public static bool AnyRunning()
    {
        if (!Mutex.TryOpenExisting(@"Local\MagneticBorders.Instance", out var mutex)) { return false; }
        mutex.Dispose();
        return true;
    }

    /// <summary>The engine processes running now, with their paths, for an error message.</summary>
    public static string DescribeRunning()
    {
        var found = new List<string>();
        foreach (var exe in ProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(exe))
            {
                using (p)
                {
                    string path;
                    try { path = p.MainModule?.FileName ?? exe; }
                    catch (System.ComponentModel.Win32Exception) { path = exe; }
                    found.Add($"{path} (pid {p.Id})");
                }
            }
        }
        return found.Count == 0 ? "no engine process found by name" : string.Join(", ", found);
    }

    /// <summary>One request line and its reply, or null when no engine answers.</summary>
    public static string? Request(string json) => Pipe.Request(json, 500, 2000);

    public static EngineStatus? TryStatus()
    {
        var line = Request("""{"cmd":"status"}""");
        if (line is null) { return null; }
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (!root.GetProperty("ok").GetBoolean()) { return null; }
        return new EngineStatus(
            root.GetProperty("engine").GetString() ?? string.Empty,
            root.GetProperty("enabled").GetBoolean(),
            root.GetProperty("drags").GetInt32(),
            root.GetProperty("coupled_drags").GetInt32());
    }

    public EngineStatus Status() => TryStatus() ?? throw new InvalidOperationException($"The {Name} engine does not answer on its pipe.");

    public void Dispose()
    {
        if (!Process.HasExited)
        {
            Request("""{"cmd":"quit"}""");
            if (!Process.WaitForExit(5000)) { Process.Kill(); Process.WaitForExit(5000); }
        }
        Process.Dispose();
    }
}

/// <summary>Writes the engine's settings.json: the defaults, with Magnetic Borders on or off.</summary>
internal static class EngineSettings
{
    public static string Path => System.IO.Path.Combine(Paths.DataDir, "settings.json");

    public static void Write(bool enabled) => Write(enabled, couplingTolerancePx: 12);

    /// <summary>The defaults, with Magnetic Borders on or off and the given coupling zone (coupling.tolerance_px).</summary>
    public static void Write(bool enabled, int couplingTolerancePx) => Write(enabled, couplingTolerancePx, grabAndMove: false);

    /// <summary>
    /// The defaults, with Magnetic Borders on or off, the given coupling zone (coupling.tolerance_px), and Grab And Move
    /// support on or off (attraction.grab_and_move).
    /// </summary>
    public static void Write(bool enabled, int couplingTolerancePx, bool grabAndMove)
    {
        Directory.CreateDirectory(Paths.DataDir);
        var json = """{"schema":1,"enabled":ENABLED,"coupling":{"enabled":true,"tolerance_px":TOLERANCE},"attraction":{"enabled":true,"distance_px":16,"breakaway_px":24,"max_speed":600,"screen_edges":true,"windows":true,"grab_and_move":GRAB},"ui":{"flyout_backdrop":"translucent"},"logging":{"verbose":true},"excluded_apps":[]}"""
            .Replace("ENABLED", enabled ? "true" : "false", StringComparison.Ordinal)
            .Replace("TOLERANCE", couplingTolerancePx.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("GRAB", grabAndMove ? "true" : "false", StringComparison.Ordinal);
        File.WriteAllText(Path, json);
    }
}

/// <summary>
/// The whole run shares the desktop, the mouse, and the one engine instance: no engine may run when it starts, and the
/// user's settings.json is put back when it ends.
/// </summary>
public sealed class Desktop : IDisposable
{
    private readonly byte[]? _settings;
    private readonly bool _fullWindowDrag;
    private readonly int _scale;

    public Desktop()
    {
        if (Engine.TryStatus() is { } running)
        {
            throw new InvalidOperationException($"A Magnetic Borders engine ({running.Engine}) is already running. Quit it first, so the tests control the only instance.");
        }
        if (Engine.AnyRunning())
        {
            throw new InvalidOperationException($"Magnetic Borders is already running ({Engine.DescribeRunning()}), and it does not answer on the pipe. Quit it first, so the tests control the only instance.");
        }
        if (SettingsApp.OtherRunning() is { } settingsApp)
        {
            throw new InvalidOperationException($"The Magnetic Borders settings app is running ({settingsApp}). Close it first: a second settings app would hand its window to that one.");
        }
        _settings = File.Exists(EngineSettings.Path) ? File.ReadAllBytes(EngineSettings.Path) : null;
        // Drag steps are paced with 1 ms sleeps. At the default 15.6 ms timer they arrive in bursts, faster than the
        // snapping speed (SNAP-012), so Magnetic attraction would rightly not snap.
        MagneticBorders.TestRig.Proc.BeginHighResolutionTimer();
        // Before any engine starts, since an engine checks this setting when it starts.
        _fullWindowDrag = MagneticBorders.TestRig.Proc.BeginFullWindowDrag();
        _scale = DisplayScale.Current;
    }

    public void Dispose()
    {
        SettingsApp.StopLeftovers();
        if (DisplayScale.Current != _scale) { DisplayScale.Set(_scale); }
        MagneticBorders.TestRig.Proc.EndFullWindowDrag(_fullWindowDrag);
        MagneticBorders.TestRig.Proc.EndHighResolutionTimer();
        if (_settings is null) { File.Delete(EngineSettings.Path); }
        else { File.WriteAllBytes(EngineSettings.Path, _settings); }
    }
}

/// <summary>
/// The display scales the scaled tests run at. At 100% Windows does not scale a window that is not per-monitor aware;
/// at 125% it does, as it does for apps such as Device Manager on most laptops.
/// </summary>
public static class Scales
{
    public static readonly int[] All = [100, 125];

    /// <summary>Every scale with every engine, scale first, for a Theory.</summary>
    public static TheoryData<int, string> WithEngines()
    {
        var data = new TheoryData<int, string>();
        foreach (var scale in All)
        {
            data.Add(scale, "cpp");
            data.Add(scale, "rust");
        }
        return data;
    }

    /// <summary>Sets the primary monitor to <paramref name="percent"/> unless it is there already. Before an engine starts.</summary>
    public static void Use(int percent)
    {
        if (DisplayScale.Current != percent) { DisplayScale.Set(percent); }
    }
}

/// <summary>
/// Runs a class's test cases by their first argument when it is a display scale, so the display changes scale once per
/// scale and class instead of between tests. A scale change takes a second or more and redraws every window.
/// </summary>
public sealed class ByScale : Xunit.Sdk.ITestCaseOrderer
{
    public const string TypeName = "MagneticBorders.ApplicationTests.ByScale";
    public const string AssemblyName = "MagneticBorders.ApplicationTests";

    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases)
        where TTestCase : Xunit.Abstractions.ITestCase
        => testCases
            .OrderBy(c => c.TestMethodArguments is [int scale, ..] ? scale : 0)
            .ThenBy(c => c.DisplayName, StringComparer.Ordinal);
}

[CollectionDefinition(Name)]
public sealed class OnTheDesktop : ICollectionFixture<Desktop>
{
    public const string Name = "Desktop";
}

/// <summary>Saves a screenshot and the engine's log when a test fails, then fails it.</summary>
/// <summary>
/// One more try for a real-input attraction drag that fails. Those drags fail now and then (docs/how-it-works/tests.md has
/// the details) while every other Application test is steady, so they get one retry: a break in attraction fails both
/// tries and still fails the test. Each retry is written to the file named by MB_RETRY_LOG (the application target
/// sets it and prints the lines as warnings), or else to retries.txt in the diagnostics folder, so a flaky drag stays
/// visible instead of passing quietly.
/// </summary>
internal static class DragRetry
{
    public static void Once(string test, string step, Action attempt)
    {
        try
        {
            attempt();
            return;
        }
        catch (Xunit.Sdk.XunitException first)
        {
            var line = first.Message.Split('\n')[0].Trim();
            Record($"{test}, {step}: retried after: {line}");
        }
        attempt();
    }

    private static void Record(string line)
    {
        var path = Environment.GetEnvironmentVariable("MB_RETRY_LOG") ?? Path.Combine(Paths.Diagnostics, "retries.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, line + Environment.NewLine);
    }
}

internal static class TestDiagnostics
{
    public static void Run(string engine, string test, Action body)
    {
        try
        {
            body();
        }
        catch (Exception e)
        {
            Save(engine, test);
            throw new Xunit.Sdk.XunitException(e.Message + Environment.NewLine + "Engine log (last 40 lines):" + Environment.NewLine + LogTail(engine, 40), e);
        }
    }

    private static string LogTail(string engine, int lines)
    {
        var log = Path.Combine(Paths.DataDir, "logs", engine + ".log");
        if (!File.Exists(log)) { return "(no log at " + log + ")"; }
        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var all = reader.ReadToEnd().Split('\n');
        return string.Join('\n', all.Skip(Math.Max(0, all.Length - lines)));
    }

    private static void Save(string engine, string test)
    {
        var dir = Path.Combine(Paths.Diagnostics, $"{test}-{engine}");
        Directory.CreateDirectory(dir);
        var bounds = new Rectangle(NativeMethods.GetSystemMetrics(76), NativeMethods.GetSystemMetrics(77),
            NativeMethods.GetSystemMetrics(78), NativeMethods.GetSystemMetrics(79));
        using (var bitmap = new Bitmap(bounds.Width, bounds.Height))
        {
            using (var g = Graphics.FromImage(bitmap)) { g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size); }
            bitmap.Save(Path.Combine(dir, "screen.png"), ImageFormat.Png);
        }
        var log = Path.Combine(Paths.DataDir, "logs", engine + ".log");
        if (File.Exists(log)) { File.Copy(log, Path.Combine(dir, engine + ".log"), true); }
    }
}
