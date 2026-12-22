using System.Text.Json;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// The published settings app, driven through UI Automation (FlaUI): the flyout and the settings window, against
/// settings.json and a running engine. UI Automation needs no real mouse input, so the settings window tests also run
/// on ARM64 (the SettingsUi category without the Flyout surface).
/// </summary>
[Collection(OnTheDesktop.Name)]
[Trait("Category", SettingsUi)]
public sealed class SettingsUiTests
{
    public const string SettingsUi = "SettingsUi";

    /// <summary>The trait of tests that open the flyout, which ARM64 runners leave out (docs/how-it-works/tests.md).</summary>
    public const string Flyout = "Flyout";

    /// <summary>
    /// UI-013, UI-015, UI-016, and UI-027: each flyout toggle saves its setting, and the engine, which watches
    /// settings.json (CFG-030), reports the change on its pipe. With Enabled off, the other two toggles are disabled.
    /// </summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    [Trait("Surface", Flyout)]
    public void TheFlyoutToggles_SaveTheirSettings_AndTheEngineFollows(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        using var app = SettingsApp.OpenFlyout();
        Assert.True(app.IsOn("FlyoutEnabled"));
        Assert.True(app.IsOn("FlyoutCoupling"));
        Assert.True(app.IsOn("FlyoutAttraction"));

        app.SetToggle("FlyoutCoupling", false);
        SettingsApp.Until(() => Saved("coupling", "enabled") is false, "settings.json does not have coupling.enabled false");
        SettingsApp.Until(() => EngineCouplingOn() is false, "the engine does not report coupling off");

        app.SetToggle("FlyoutAttraction", false);
        SettingsApp.Until(() => Saved("attraction", "enabled") is false, "settings.json does not have attraction.enabled false");

        app.SetToggle("FlyoutEnabled", false);
        SettingsApp.Until(() => Saved("enabled") is false, "settings.json does not have enabled false");
        SettingsApp.Until(() => running.Status().Enabled is false, "the engine does not report Magnetic Borders off");
        SettingsApp.Until(() => !app.Find("FlyoutCoupling").IsEnabled && !app.Find("FlyoutAttraction").IsEnabled,
            "the coupling and attraction toggles are still enabled with Magnetic Borders off");
    }

    /// <summary>UI-012: the flyout's status line shows the coupled drags of the running engine, with either engine (UI-042).</summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    [Trait("Surface", Flyout)]
    public void TheFlyoutStatusLine_ShowsTheRunningEngine(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        using var app = SettingsApp.OpenFlyout();
        var expected = SettingsText.Format("StatusRunning", 0);
        SettingsApp.Until(() => app.Text("FlyoutStatus") == expected, $"the status line reads '{app.Text("FlyoutStatus")}', not '{expected}'");
    }

    /// <summary>UI-012 and UI-030: with no engine running, the flyout says Not running, and the window's Quit button is disabled.</summary>
    [Fact]
    [Trait("Surface", Flyout)]
    public void WithNoEngine_TheAppSaysNotRunning()
    {
        EngineSettings.Write(enabled: true);
        var notRunning = SettingsText.Get("StatusNotRunning");
        using (var flyout = SettingsApp.OpenFlyout())
        {
            SettingsApp.Until(() => flyout.Text("FlyoutStatus") == notRunning, $"the status line reads '{flyout.Text("FlyoutStatus")}', not '{notRunning}'");
        }
        using var window = SettingsApp.OpenWindow();
        SettingsApp.Until(() => !window.Find("QuitButton").IsEnabled, "Quit Magnetic Borders is enabled with no engine running");
        Assert.Equal(SettingsText.Get("NoValue"), window.Text("DragsText"));
    }

    /// <summary>UI-010: the flyout opens at the bottom right of the work area, above the taskbar.</summary>
    [Fact]
    [Trait("Surface", Flyout)]
    public void TheFlyout_OpensAtTheBottomRightOfTheWorkArea()
    {
        EngineSettings.Write(enabled: true);
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        _ = NativeMethods.SetCursorPos(work.Left + (work.Width / 2), work.Top + (work.Height / 2));
        using var app = SettingsApp.OpenFlyout();
        var r = app.WindowWith("FlyoutEnabled").BoundingRectangle;
        // 12 effective pixels from the right and bottom of the work area (FlyoutWindow), so at most 30 pixels up to 250%.
        int right = work.Right - r.Right, bottom = work.Bottom - r.Bottom;
        Assert.True(right is >= 0 and <= 30 && bottom is >= 0 and <= 30,
            $"the flyout {r} is {right} px from the right and {bottom} px from the bottom of the work area {work}");
        Assert.True(r.Left >= work.Left && r.Top >= work.Top, $"the flyout {r} is not inside the work area {work}");
    }

    /// <summary>
    /// UI-011, UI-050: the flyout's content fills its window. A non-client frame around the client area shows what is
    /// behind the flyout, which over a dark desktop reads as a second, dark line inside a light flyout's edge. The
    /// flyout window line in settings.log reports the inset, and over a black window the edge must go straight from
    /// the edge to the content.
    /// </summary>
    [Fact]
    [Trait("Surface", Flyout)]
    public void TheFlyoutEdge_ShowsNothingBehindIt()
    {
        EngineSettings.Write(enabled: true);
        var log = Path.Combine(Paths.DataDir, "logs", "settings.log");
        long offset = File.Exists(log) ? new FileInfo(log).Length : 0;
        var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        using var black = BlackWindow.Show(new System.Drawing.Rectangle(work.Right - 700, work.Bottom - 700, 700, 700));
        _ = NativeMethods.SetCursorPos(work.Left + (work.Width / 2), work.Top + (work.Height / 2));
        using var app = SettingsApp.OpenFlyout();
        Thread.Sleep(1000);
        var r = app.WindowWith("FlyoutEnabled").BoundingRectangle;
        using var shot = new System.Drawing.Bitmap(r.Width + 16, r.Height + 16);
        using (var g = System.Drawing.Graphics.FromImage(shot))
        {
            g.CopyFromScreen(r.Left - 8, r.Top - 8, 0, 0, shot.Size);
        }
        var problems = new List<string>();
        var pixels = new List<string>();
        int midX = (r.Width / 2) + 8, midY = (r.Height / 2) + 8;
        Scan(problems, pixels, "left", shot, i => (i, midY));
        Scan(problems, pixels, "right", shot, i => (shot.Width - 1 - i, midY));
        Scan(problems, pixels, "top", shot, i => (midX, i));
        Scan(problems, pixels, "bottom", shot, i => (midX, shot.Height - 1 - i));
        string window = string.Empty;
        SettingsApp.Until(() => (window = FlyoutWindowLine(log, offset)).Length > 0, "settings.log has no flyout window line");
        if (!window.Contains("client_inset=0,0,0,0", StringComparison.Ordinal))
        {
            problems.Add("the client area is inset from the window: " + window);
        }
        if (problems.Count > 0)
        {
            var dir = Path.Combine(Paths.Diagnostics, nameof(TheFlyoutEdge_ShowsNothingBehindIt));
            Directory.CreateDirectory(dir);
            shot.Save(Path.Combine(dir, "flyout.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems.Concat(pixels)));
    }

    /// <summary>The first flyout window line written to settings.log after <paramref name="offset"/>, or empty.</summary>
    private static string FlyoutWindowLine(string log, long offset)
    {
        if (!File.Exists(log)) { return string.Empty; }
        using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(Math.Min(offset, stream.Length), SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n').FirstOrDefault(l => l.Contains("flyout window ", StringComparison.Ordinal))?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// Walks 16 pixels from outside the flyout inward. After the first pixel that is not black (the border or the
    /// content), a black pixel again means the black window shows through inside the flyout.
    /// </summary>
    private static void Scan(List<string> problems, List<string> pixels, string side, System.Drawing.Bitmap shot, Func<int, (int X, int Y)> at)
    {
        var seen = new List<string>();
        bool inside = false;
        for (int i = 0; i < 16; i++)
        {
            var (x, y) = at(i);
            var c = shot.GetPixel(x, y);
            seen.Add($"{c.R:X2}{c.G:X2}{c.B:X2}");
            bool dark = c.R <= 8 && c.G <= 8 && c.B <= 8;
            if (!dark) { inside = true; }
            else if (inside)
            {
                problems.Add($"{side} edge: the window behind shows through {i} px in from outside: {string.Join(' ', seen)}");
                return;
            }
        }
        pixels.Add($"{side}: {string.Join(' ', seen)}");
    }

    /// <summary>UI-007: every control in the flyout that a keyboard can reach has a name a screen reader can say.</summary>
    [Fact]
    [Trait("Surface", Flyout)]
    public void EveryFlyoutControl_HasAnAccessibleName()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenFlyout();
        var unnamed = app.UnnamedControls("FlyoutEnabled");
        Assert.True(unnamed.Count == 0, "controls without an accessible name: " + string.Join("; ", unnamed));
    }

    /// <summary>
    /// UI-007: every control in the settings window that a keyboard can reach has a name a screen reader can say, with
    /// Fine-tune expanded so its sliders are checked too.
    /// </summary>
    [Fact]
    public void EveryWindowControl_HasAnAccessibleName()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        app.Expand("FineTune");
        var unnamed = app.UnnamedControls("EnabledToggle");
        Assert.True(unnamed.Count == 0, "controls without an accessible name: " + string.Join("; ", unnamed));
    }

    /// <summary>UI-017: Open settings opens the settings window and closes the flyout.</summary>
    [Fact]
    [Trait("Surface", Flyout)]
    public void OpenSettings_OpensTheWindow_AndClosesTheFlyout()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenFlyout();
        app.Press("FlyoutOpenSettings");
        app.Find("EnabledToggle");
        SettingsApp.Until(() => app.TryFind("FlyoutEnabled") is null, "the flyout is still open");
    }

    /// <summary>
    /// UI-067 and UI-068: each Style preset sets all three Fine-tune values; a value that matches no preset shows Custom
    /// and is remembered, so choosing Custom after a preset brings it back.
    /// </summary>
    [Fact]
    public void TheStylePresets_SetTheFineTuneValues_AndCustomComesBack()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        Assert.Equal(0, app.SelectedIndex("AttractionStyle"));

        app.Select("AttractionStyle", 1);
        SettingsApp.Until(() => SavedAttraction() == (0, 40, 600), $"settings.json has {SavedAttraction()}, not Stop at edges (0, 40, 600)");

        app.Expand("FineTune");
        app.SetSlider("PullInSlider", 10);
        SettingsApp.Until(() => app.SelectedIndex("AttractionStyle") == 2, "the Style is not Custom after a value that matches no preset");
        SettingsApp.Until(() => SavedAttraction() == (10, 40, 600), $"settings.json has {SavedAttraction()}, not (10, 40, 600)");

        app.Select("AttractionStyle", 0);
        SettingsApp.Until(() => SavedAttraction() == (16, 24, 600), $"settings.json has {SavedAttraction()}, not Snap (16, 24, 600)");

        app.Select("AttractionStyle", 2);
        SettingsApp.Until(() => SavedAttraction() == (10, 40, 600), $"settings.json has {SavedAttraction()}, not the remembered custom values (10, 40, 600)");
    }

    /// <summary>
    /// UI-034, UI-035, and UI-036: Fine-tune starts collapsed, and each of its sliders has its range and saves its
    /// setting.
    /// </summary>
    [Fact]
    public void TheFineTuneSliders_HaveTheirRanges_AndSaveTheirSettings()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        Assert.False(app.IsExpanded("FineTune"), "Fine-tune is expanded when the window opens");

        app.Expand("FineTune");
        Assert.Equal((0, 64), app.SliderRange("PullInSlider"));
        Assert.Equal((0, 128), app.SliderRange("BreakawaySlider"));
        Assert.Equal((100, 5000), app.SliderRange("SpeedSlider"));

        app.SetSlider("PullInSlider", 30);
        app.SetSlider("BreakawaySlider", 50);
        app.SetSlider("SpeedSlider", 1200);
        SettingsApp.Until(() => SavedAttraction() == (30, 50, 1200), $"settings.json has {SavedAttraction()}, not (30, 50, 1200)");
    }

    /// <summary>UI-024: with Magnetic attraction off, its other settings are disabled.</summary>
    [Fact]
    public void WithAttractionOff_ItsSettingsAreDisabled()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        var others = new[] { "ScreenEdgesToggle", "OtherWindowsToggle", "AttractionStyle", "GrabAndMoveToggle" };
        Assert.All(others, id => Assert.True(app.Find(id).IsEnabled, $"'{id}' is disabled with Magnetic attraction on"));

        app.SetToggle("AttractionToggle", false);
        SettingsApp.Until(() => others.All(id => !app.Find(id).IsEnabled), "a Magnetic attraction setting is still enabled with Magnetic attraction off");
        SettingsApp.Until(() => Saved("attraction", "enabled") is false, "settings.json does not have attraction.enabled false");
    }

    /// <summary>UI-037, CFG-026: the Work with Grab And Move toggle starts off and saves attraction.grab_and_move.</summary>
    [Fact]
    public void GrabAndMoveToggle_StartsOffAndSaves()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        Assert.False(app.IsOn("GrabAndMoveToggle"), "the Grab And Move toggle is on by default");
        app.SetToggle("GrabAndMoveToggle", true);
        SettingsApp.Until(() => Saved("attraction", "grab_and_move") is true, "settings.json does not have attraction.grab_and_move true");
        app.SetToggle("GrabAndMoveToggle", false);
        SettingsApp.Until(() => Saved("attraction", "grab_and_move") is false, "settings.json does not have attraction.grab_and_move false");
    }

    /// <summary>
    /// UI-069: Restore defaults sets the Snap style and both target toggles on, and leaves the Magnetic attraction
    /// toggle and the Grab And Move toggle as they are.
    /// </summary>
    [Fact]
    public void RestoreDefaults_SetsSnapAndBothTargets()
    {
        EngineSettings.Write(enabled: true);
        using var app = SettingsApp.OpenWindow();
        app.Select("AttractionStyle", 1);
        app.SetToggle("ScreenEdgesToggle", false);
        app.SetToggle("OtherWindowsToggle", false);
        app.SetToggle("GrabAndMoveToggle", true);
        SettingsApp.Until(() => Saved("attraction", "screen_edges") is false && Saved("attraction", "windows") is false && SavedAttraction() == (0, 40, 600),
            "settings.json does not have the changed attraction settings");

        app.Expand("FineTune");
        app.Press("AttractionRestore");
        SettingsApp.Until(() => SavedAttraction() == (16, 24, 600), $"settings.json has {SavedAttraction()}, not Snap (16, 24, 600)");
        SettingsApp.Until(() => Saved("attraction", "screen_edges") is true && Saved("attraction", "windows") is true, "the target toggles are not both on in settings.json");
        Assert.True(app.IsOn("ScreenEdgesToggle") && app.IsOn("OtherWindowsToggle"), "the target toggles are not both on");
        Assert.True(app.IsOn("AttractionToggle"), "Restore defaults changed the Magnetic attraction toggle");
        Assert.True(app.IsOn("GrabAndMoveToggle"), "Restore defaults changed the Grab And Move toggle");
        Assert.True(Saved("attraction", "grab_and_move") is true, "Restore defaults changed attraction.grab_and_move");
        Assert.Equal(0, app.SelectedIndex("AttractionStyle"));
    }

    /// <summary>
    /// UI-070: Start at login writes the quoted path of MagneticBorders.exe in the folder above the settings app, and
    /// turning it off deletes the entry. The real entry is put back afterward.
    /// </summary>
    [Fact]
    public void StartAtLogin_WritesAndDeletesTheRunEntry()
    {
        EngineSettings.Write(enabled: true);
        using var saved = new SavedRunEntry();
        SavedRunEntry.Remove();
        using var app = SettingsApp.OpenWindow();
        Assert.False(app.IsOn("StartAtLoginToggle"));

        app.SetToggle("StartAtLoginToggle", true);
        var expected = "\"" + SettingsApp.LayoutApp + "\"";
        SettingsApp.Until(() => SavedRunEntry.Current() == expected, $"the Run entry is '{SavedRunEntry.Current()}', not '{expected}'");

        app.SetToggle("StartAtLoginToggle", false);
        SettingsApp.Until(() => SavedRunEntry.Current() is null, "the Run entry still exists");
    }

    /// <summary>UI-029: Quit Magnetic Borders ends the engine, and the window then says it is not running (UI-030).</summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    public void QuitMagneticBorders_EndsTheEngine(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        using var app = SettingsApp.OpenWindow();
        SettingsApp.Until(() => app.Find("QuitButton").IsEnabled, "Quit Magnetic Borders is not enabled with the engine running");
        app.Press("QuitButton");
        Assert.True(running.Process.WaitForExit(3000), "the engine did not exit within 3 seconds of Quit");
        SettingsApp.Until(() => !app.Find("QuitButton").IsEnabled, "Quit Magnetic Borders is still enabled after the engine quit");
    }

    /// <summary>
    /// UI-060 to UI-062: an unreadable settings.json disables the settings and shows the error banner; Reset to defaults
    /// keeps the file as settings.json.bak and saves the defaults.
    /// </summary>
    [Fact]
    public void AnUnreadableFile_DisablesTheSettings_AndResetToDefaultsRecovers()
    {
        const string garbage = "{ this is not json";
        Directory.CreateDirectory(Paths.DataDir);
        File.WriteAllText(EngineSettings.Path, garbage);
        var backup = EngineSettings.Path + ".bak";
        var oldBackup = File.Exists(backup) ? File.ReadAllBytes(backup) : null;
        try
        {
            if (File.Exists(backup)) { File.Delete(backup); }
            ResetRecovers(garbage, backup);
        }
        finally
        {
            if (oldBackup is null) { File.Delete(backup); }
            else { File.WriteAllBytes(backup, oldBackup); }
        }
    }

    private static void ResetRecovers(string garbage, string backup)
    {
        using var app = SettingsApp.OpenWindow();
        app.Find("FileUnreadableBar");
        SettingsApp.Until(() => !app.Find("EnabledToggle").IsEnabled, "the Enabled toggle is enabled while settings.json cannot be read");
        Assert.Equal(garbage, File.ReadAllText(EngineSettings.Path));

        app.Press("ResetSettings");
        SettingsApp.Until(() => app.TryFind("FileUnreadableBar") is null, "the error banner is still shown after Reset to defaults");
        SettingsApp.Until(() => app.Find("EnabledToggle").IsEnabled, "the Enabled toggle is still disabled after Reset to defaults");
        Assert.Equal(garbage, File.ReadAllText(backup));
        Assert.True(Saved("enabled") is true, "settings.json does not hold the defaults after Reset to defaults");
    }

    /// <summary>A setting in settings.json as a bool, or null when the file or the key is missing or unreadable.</summary>
    private static bool? Saved(params string[] path)
    {
        var element = SavedElement(path);
        return element is { ValueKind: JsonValueKind.True or JsonValueKind.False } e ? e.GetBoolean() : null;
    }

    /// <summary>attraction.distance_px, breakaway_px, and max_speed as saved, or (-1, -1, -1) when not readable.</summary>
    private static (int Distance, int Breakaway, int Speed) SavedAttraction()
    {
        int Get(string key) => SavedElement("attraction", key) is { ValueKind: JsonValueKind.Number } e ? e.GetInt32() : -1;
        return (Get("distance_px"), Get("breakaway_px"), Get("max_speed"));
    }

    private static JsonElement? SavedElement(params string[] path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(EngineSettings.Path));
            var element = doc.RootElement;
            foreach (var key in path)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out element)) { return null; }
            }
            return element.Clone();
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>coupling.enabled in the engine's status (PIPE-010), or null when it does not answer.</summary>
    private static bool? EngineCouplingOn()
    {
        var line = Engine.Request("""{"cmd":"status"}""");
        if (line is null) { return null; }
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.GetProperty("coupling").GetProperty("enabled").GetBoolean();
    }
}
