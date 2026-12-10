using System.Diagnostics;
using System.Xml.Linq;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Microsoft.Win32;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// The published settings app (MagneticBorders.Settings.exe), started from a copy of the release layout and driven
/// through UI Automation with FlaUI. The copy puts the app in settings\ beside a MagneticBorders.exe, as a release zip
/// does, so the Start at login toggle has an app to point at (UI-070). Controls are found by their automation IDs.
/// </summary>
internal sealed class SettingsApp : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly UIA3Automation _automation = new();

    private SettingsApp(Process process)
    {
        Process = process;
    }

    public Process Process { get; }

    /// <summary>The folder of the release layout copy: MagneticBorders.exe and settings\.</summary>
    public static string Layout => Path.Combine(Paths.Artifacts, "test-work", "settings-ui", Paths.Arch);

    /// <summary>The MagneticBorders.exe of the layout copy, the app the Start at login entry points at.</summary>
    public static string LayoutApp => Path.Combine(Layout, "MagneticBorders.exe");

    private static string Exe => Path.Combine(Layout, "settings", "MagneticBorders.Settings.exe");

    /// <summary>Starts the flyout (--flyout) and waits until it shows its controls.</summary>
    public static SettingsApp OpenFlyout() => Start("--flyout", "FlyoutEnabled");

    /// <summary>Starts the settings window and waits until it shows its controls.</summary>
    public static SettingsApp OpenWindow() => Start(string.Empty, "EnabledToggle");

    private static SettingsApp Start(string arguments, string readyId)
    {
        PrepareLayout();
        StopLeftovers();
        var process = Process.Start(new ProcessStartInfo(Exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe) })
            ?? throw new InvalidOperationException("The settings app did not start: " + Exe);
        var app = new SettingsApp(process);
        try
        {
            app.Find(readyId);
            return app;
        }
        catch
        {
            app.Dispose();
            throw;
        }
    }

    /// <summary>Copies the published settings app and the C++ engine into the release layout, once per run.</summary>
    private static void PrepareLayout()
    {
        var settings = Path.Combine(Paths.Artifacts, "settings", Paths.Arch);
        if (!File.Exists(Path.Combine(settings, "MagneticBorders.Settings.exe")))
        {
            throw new FileNotFoundException($"The published settings app is missing in {settings}. Publish it first: ./build.ps1 -Target settings -Steps restore,build,publish -Arch {Paths.Arch}");
        }
        var marker = Path.Combine(Layout, "copied-from.txt");
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(settings, "MagneticBorders.Settings.exe")).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (File.Exists(marker) && File.ReadAllText(marker) == stamp) { return; }
        StopLeftovers();
        if (Directory.Exists(Layout)) { Directory.Delete(Layout, recursive: true); }
        CopyFolder(settings, Path.Combine(Layout, "settings"));
        File.Copy(Engine.ExePath("cpp"), LayoutApp);
        File.WriteAllText(marker, stamp);
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) { File.Copy(file, Path.Combine(to, Path.GetFileName(file))); }
        foreach (var dir in Directory.GetDirectories(from)) { CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir))); }
    }

    /// <summary>Ends settings apps left running from the layout copy, so a new start is not forwarded to one (UI-005).</summary>
    public static void StopLeftovers()
    {
        foreach (var p in Process.GetProcessesByName("MagneticBorders.Settings"))
        {
            using (p)
            {
                string? path;
                try { path = p.MainModule?.FileName; }
                catch (System.ComponentModel.Win32Exception) { continue; }
                if (path is not null && path.StartsWith(Layout, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
        }
    }

    /// <summary>Settings apps running from anywhere but the layout copy, such as an installed one, for an error message.</summary>
    public static string? OtherRunning()
    {
        var found = new List<string>();
        foreach (var p in Process.GetProcessesByName("MagneticBorders.Settings"))
        {
            using (p)
            {
                string path;
                try { path = p.MainModule?.FileName ?? "MagneticBorders.Settings"; }
                catch (System.ComponentModel.Win32Exception) { path = "MagneticBorders.Settings"; }
                if (!path.StartsWith(Layout, StringComparison.OrdinalIgnoreCase)) { found.Add($"{path} (pid {p.Id})"); }
            }
        }
        return found.Count == 0 ? null : string.Join(", ", found);
    }

    /// <summary>The control with automation ID <paramref name="id"/> in any window of the app, waiting for it to appear.</summary>
    public AutomationElement Find(string id)
    {
        var found = Retry.WhileNull(() => TryFind(id), Wait, TimeSpan.FromMilliseconds(100)).Result;
        return found ?? throw new InvalidOperationException($"The settings app shows no control '{id}' after {Wait.TotalSeconds} s.");
    }

    /// <summary>The control with automation ID <paramref name="id"/>, or null when no window of the app shows it now.</summary>
    public AutomationElement? TryFind(string id)
    {
        if (Process.HasExited) { throw new InvalidOperationException($"The settings app exited with code {Process.ExitCode}."); }
        foreach (var window in Windows())
        {
            var element = window.FindFirstDescendant(cf => cf.ByAutomationId(id));
            if (element is not null) { return element; }
        }
        return null;
    }

    /// <summary>The app's top-level windows.</summary>
    public AutomationElement[] Windows()
    {
        var desktop = _automation.GetDesktop();
        return desktop.FindAllChildren(cf => cf.ByProcessId(Process.Id));
    }

    /// <summary>The top-level window that contains the control <paramref name="id"/>.</summary>
    public AutomationElement WindowWith(string id)
    {
        Find(id);
        return Windows().First(w => w.FindFirstDescendant(cf => cf.ByAutomationId(id)) is not null);
    }

    /// <summary>Whether the toggle switch <paramref name="id"/> is on.</summary>
    public bool IsOn(string id) => Find(id).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;

    /// <summary>Turns the toggle switch <paramref name="id"/> on or off, through UI Automation.</summary>
    public void SetToggle(string id, bool on)
    {
        var toggle = Find(id).Patterns.Toggle.Pattern;
        if ((toggle.ToggleState.Value == ToggleState.On) != on) { toggle.Toggle(); }
        Until(() => IsOn(id) == on, $"the toggle '{id}' did not turn {(on ? "on" : "off")}");
    }

    /// <summary>Presses the button <paramref name="id"/>.</summary>
    public void Press(string id) => Find(id).Patterns.Invoke.Pattern.Invoke();

    /// <summary>Selects item <paramref name="index"/> of the drop-down <paramref name="id"/>.</summary>
    public void Select(string id, int index) => Find(id).AsComboBox().Select(index);

    /// <summary>The selected item index of the drop-down <paramref name="id"/>.</summary>
    public int SelectedIndex(string id)
    {
        var box = Find(id).AsComboBox();
        var selected = box.SelectedItem;
        return selected is null ? -1 : Array.FindIndex(box.Items, i => i.Equals(selected));
    }

    /// <summary>Expands the expander <paramref name="id"/>.</summary>
    public void Expand(string id)
    {
        var expander = Expander(id);
        if (expander.ExpandCollapseState.Value != ExpandCollapseState.Expanded) { expander.Expand(); }
        Until(() => expander.ExpandCollapseState.Value == ExpandCollapseState.Expanded, $"'{id}' did not expand");
    }

    /// <summary>Whether the expander <paramref name="id"/> is expanded.</summary>
    public bool IsExpanded(string id) => Expander(id).ExpandCollapseState.Value == ExpandCollapseState.Expanded;

    // A SettingsExpander exposes the expand pattern on the expander inside it, not on itself.
    private FlaUI.Core.Patterns.IExpandCollapsePattern Expander(string id)
    {
        var element = Find(id);
        var target = element.Patterns.ExpandCollapse.IsSupported
            ? element
            : element.FindAllDescendants().FirstOrDefault(e => e.Patterns.ExpandCollapse.IsSupported)
                ?? throw new InvalidOperationException($"'{id}' has nothing that expands.");
        return target.Patterns.ExpandCollapse.Pattern;
    }

    /// <summary>The value of the slider <paramref name="id"/>.</summary>
    public double SliderValue(string id) => Find(id).Patterns.RangeValue.Pattern.Value.Value;

    /// <summary>The lowest and highest value of the slider <paramref name="id"/>.</summary>
    public (double Minimum, double Maximum) SliderRange(string id)
    {
        var range = Find(id).Patterns.RangeValue.Pattern;
        return (range.Minimum.Value, range.Maximum.Value);
    }

    /// <summary>Sets the slider <paramref name="id"/> through UI Automation.</summary>
    public void SetSlider(string id, double value) => Find(id).Patterns.RangeValue.Pattern.SetValue(value);

    /// <summary>
    /// The controls in the window that holds <paramref name="id"/> that a keyboard can reach and that act (a button,
    /// switch, slider, drop-down, link, or text box) but have no accessible name, described for a failure message.
    /// </summary>
    public IReadOnlyList<string> UnnamedControls(string id)
    {
        var window = WindowWith(id);
        return window.FindAllDescendants()
            // The title bar is the system's, which the app cannot name.
            .Where(e => e.Properties.ControlType.ValueOrDefault != FlaUI.Core.Definitions.ControlType.TitleBar)
            .Where(e => e.Properties.IsKeyboardFocusable.ValueOrDefault && Acts(e) && string.IsNullOrWhiteSpace(e.Properties.Name.ValueOrDefault))
            .Select(e => $"{e.Properties.ControlType.ValueOrDefault} '{e.Properties.AutomationId.ValueOrDefault}' ({e.Properties.ClassName.ValueOrDefault})")
            .ToList();
    }

    private static bool Acts(AutomationElement e) =>
        e.Patterns.Invoke.IsSupported || e.Patterns.Toggle.IsSupported || e.Patterns.RangeValue.IsSupported
        || e.Patterns.ExpandCollapse.IsSupported || e.Patterns.Value.IsSupported || e.Patterns.Selection.IsSupported;

    /// <summary>The text of the control <paramref name="id"/> (its UI Automation name).</summary>
    public string Text(string id) => Find(id).Name;

    /// <summary>Waits up to 10 seconds for <paramref name="condition"/>, then fails with <paramref name="what"/>.</summary>
    public static void Until(Func<bool> condition, string what)
    {
        if (!Retry.WhileFalse(condition, Wait, TimeSpan.FromMilliseconds(100)).Result)
        {
            throw new Xunit.Sdk.XunitException($"After {Wait.TotalSeconds} s, {what}.");
        }
    }

    public void Dispose()
    {
        _automation.Dispose();
        if (!Process.HasExited)
        {
            Process.Kill();
            Process.WaitForExit(5000);
        }
        Process.Dispose();
    }
}

/// <summary>The English text of the settings app's resources (Strings/en-US/Resources.resw), to compare with what it shows.</summary>
internal static class SettingsText
{
    private static readonly Lazy<Dictionary<string, string>> Values = new(() =>
        XDocument.Load(Path.Combine(Paths.RepoRoot, "src", "MagneticBorders.Settings", "app", "Strings", "en-US", "Resources.resw"))
            .Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty));

    public static string Get(string key) => Values.Value[key];

    public static string Format(string key, params object[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(key), args);
}

/// <summary>The Start at login entry (UI-070), saved before a test that changes it and put back after.</summary>
internal sealed class SavedRunEntry : IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "MagneticBorders";
    private readonly object? _value;
    private readonly RegistryValueKind _kind;

    public SavedRunEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        _value = key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        _kind = _value is null ? RegistryValueKind.String : key!.GetValueKind(Name);
    }

    /// <summary>The entry's value now, or null when it does not exist.</summary>
    public static string? Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) as string;
    }

    /// <summary>Deletes the entry, so a test starts with it off.</summary>
    public static void Remove()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(Name, throwOnMissingValue: false);
    }

    public void Dispose()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (_value is null) { key.DeleteValue(Name, throwOnMissingValue: false); }
        else { key.SetValue(Name, _value, _kind); }
    }
}
