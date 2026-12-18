using System.Diagnostics;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// PowerToys FancyZones for the PowerToys tests: checks that it runs, and gives the primary monitor a known layout of
/// three columns with 16 px between zones for the tests' lifetime. The FancyZones layout files are backed up first and
/// put back afterward, so a PC's own layouts come back as they were.
/// </summary>
public sealed class FancyZones : IDisposable
{
    /// <summary>The space FancyZones leaves around and between zones in the test layout, in pixels at 100%.</summary>
    public const int SpacingPx = 16;

    private readonly Dictionary<string, byte[]?> _saved = new(StringComparer.OrdinalIgnoreCase);

    public FancyZones()
    {
        if (Process.GetProcessesByName("PowerToys.FancyZones").Length == 0)
        {
            throw new InvalidOperationException(
                "PowerToys FancyZones is not running. The PowerToys tests need PowerToys with FancyZones on. CI installs it with .github/scripts/install-powertoys.ps1; on a PC, run only the other Application tests with -Group desktop.");
        }
        Directory.CreateDirectory(Folder);
        foreach (var name in new[] { "applied-layouts.json", "default-layouts.json", "app-zone-history.json" })
        {
            var path = Path.Combine(Folder, name);
            _saved[name] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        // With no layout applied to a monitor, FancyZones uses the default layout for its orientation.
        File.Delete(Path.Combine(Folder, "applied-layouts.json"));
        File.WriteAllText(Path.Combine(Folder, "default-layouts.json"), $$$"""
            {"default-layouts":[{"monitor-configuration":"horizontal","layout":{"uuid":"{00000000-0000-0000-0000-000000000000}","type":"columns","show-spacing":true,"spacing":{{{SpacingPx}}},"zone-count":3,"sensitivity-radius":20}}]}
            """);
        // FancyZones watches its files; give it a moment to read them.
        Thread.Sleep(1500);
    }

    /// <summary>%LOCALAPPDATA%\Microsoft\PowerToys\FancyZones, where FancyZones keeps its layouts.</summary>
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "PowerToys", "FancyZones");

    /// <summary>
    /// Where to point the cursor to drop a window into zone <paramref name="zone"/> (0 to 2, left to right): the middle
    /// of that third of the primary monitor's work area.
    /// </summary>
    public static (int X, int Y) ZoneCenter(int zone)
    {
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        return (work.Left + (work.Width * ((2 * zone) + 1) / 6), work.Top + (work.Height / 2));
    }

    public void Dispose()
    {
        foreach (var (name, bytes) in _saved)
        {
            var path = Path.Combine(Folder, name);
            if (bytes is null) { File.Delete(path); }
            else { File.WriteAllBytes(path, bytes); }
        }
    }
}
