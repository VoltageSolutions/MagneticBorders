using MagneticBorders.Settings.Core;
using Microsoft.Win32;
using Xunit;

namespace MagneticBorders.Settings.Tests;

/// <summary>The view model with a fake startup entry (UI-070).</summary>
public class StartupViewModelTests
{
    private sealed class DownClient : IEngineClient
    {
        public Task<PipeResponse> SendAsync(string cmd, CancellationToken ct = default) =>
            Task.FromResult(PipeResponse.Failure("engine not reachable"));
    }

    /// <summary>A startup entry kept in memory, which can be told to refuse changes.</summary>
    private sealed class FakeStartup : IStartupEntry
    {
        public bool On { get; set; }
        public bool Refuse { get; set; }
        public int Writes { get; private set; }
        public bool Available { get; set; } = true;
        public bool IsEnabled() => On;
        public void SetEnabled(bool enabled)
        {
            Writes++;
            if (Refuse) throw new UnauthorizedAccessException("refused");
            On = enabled;
        }
    }

    private static SettingsViewModel Make(TempDir t, IStartupEntry? startup) =>
        new(new SettingsStore(t.File), new DownClient(), 60_000, "1.0.0", startup);

    [Fact]
    public void TheToggle_ShowsTheEntry_NotTheFile()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"start_at_login\":false}");
        using var vm = Make(t, new FakeStartup { On = true });
        Assert.True(vm.StartAtLogin);
        Assert.True(vm.StartupAvailable);
    }

    [Fact]
    public void TurningItOnOrOff_WritesTheEntryAtOnce_AndNotTheFile()
    {
        using var t = new TempDir();
        var startup = new FakeStartup();
        using var vm = Make(t, startup);
        vm.StartAtLogin = true;
        Assert.True(startup.On);
        vm.StartAtLogin = false;
        Assert.False(startup.On);
        vm.FlushSave();
        Assert.False(File.Exists(t.File));  // nothing else changed, so nothing was saved
    }

    [Fact]
    public void ARefusal_ShowsTheReason_AndTheToggleGoesBack()
    {
        using var t = new TempDir();
        var startup = new FakeStartup { Refuse = true };
        using var vm = Make(t, startup);
        vm.StartAtLogin = true;
        Assert.False(vm.StartAtLogin);
        Assert.True(vm.StartupFailed);
        Assert.Equal("refused", vm.StartupError);

        startup.Refuse = false;
        vm.StartAtLogin = true;
        Assert.True(vm.StartAtLogin);
        Assert.False(vm.StartupFailed);
    }

    [Fact]
    public async Task ARefresh_PicksUpAChangeMadeElsewhere()
    {
        using var t = new TempDir();
        var startup = new FakeStartup();
        using var vm = Make(t, startup);
        startup.On = true;  // the installer turned it on
        await vm.RefreshAsync();
        Assert.True(vm.StartAtLogin);
        Assert.Equal(0, startup.Writes);  // reading it back never writes
    }

    [Fact]
    public void AnUnreadableFile_AndAReset_LeaveTheEntryAlone()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ not json");
        var startup = new FakeStartup { On = true };
        using var vm = Make(t, startup);
        Assert.True(vm.FileUnreadable);
        Assert.True(vm.StartAtLogin);
        vm.ResetSettingsCommand.Execute(null);
        Assert.True(vm.StartAtLogin);
        Assert.True(startup.On);
        Assert.Equal(0, startup.Writes);
    }

    [Fact]
    public void WithoutAnEntry_ItIsOffAndCannotBeChanged()
    {
        using var t = new TempDir();
        using var vm = Make(t, null);
        Assert.False(vm.StartAtLogin);
        Assert.False(vm.StartupAvailable);
        var none = new NoStartupEntry();
        none.SetEnabled(true);
        Assert.False(none.IsEnabled());
    }
}

/// <summary>
/// RunKeyStartupEntry against the real registry, on Windows only (the CI runners). Each test uses its own key under
/// HKEY_CURRENT_USER\Software\MagneticBorders.Tests and deletes it, so the real Run entry is never touched.
/// </summary>
public sealed class RunKeyStartupEntryTests : IDisposable
{
    private const string Root = @"Software\MagneticBorders.Tests";
    private readonly string _key = $@"{Root}\{Guid.NewGuid():N}";
    private readonly string _dir = Directory.CreateTempSubdirectory("mbstartup").FullName;

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void WritesTheQuotedPath_ReadsIt_AndDeletesIt()
    {
        if (!OperatingSystem.IsWindows()) return;
        var exe = Path.Combine(_dir, RunKeyStartupEntry.AppExe);
        File.WriteAllText(exe, "");
        var entry = new RunKeyStartupEntry(_key, RunKeyStartupEntry.ValueName, exe);
        Assert.True(entry.Available);
        Assert.False(entry.IsEnabled());

        entry.SetEnabled(true);
        Assert.True(entry.IsEnabled());
        using (var key = Registry.CurrentUser.OpenSubKey(_key))
        {
            Assert.Equal($"\"{exe}\"", key!.GetValue(RunKeyStartupEntry.ValueName));
        }

        entry.SetEnabled(false);
        Assert.False(entry.IsEnabled());
        entry.SetEnabled(false);  // deleting a missing entry is fine
    }

    [Fact]
    public void AnEntryWithAnotherPath_CountsAsOn()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var key = Registry.CurrentUser.CreateSubKey(_key))
        {
            key.SetValue(RunKeyStartupEntry.ValueName, "\"C:\\elsewhere\\MagneticBorders.exe\"");
        }
        Assert.True(new RunKeyStartupEntry(_key, RunKeyStartupEntry.ValueName, Path.Combine(_dir, "x.exe")).IsEnabled());
    }

    [Fact]
    public void ForInstalledApp_LooksForTheAppAboveTheSettingsFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var settings = Directory.CreateDirectory(Path.Combine(_dir, "settings")).FullName;
        var entry = RunKeyStartupEntry.ForInstalledApp(settings);
        Assert.Equal(Path.Combine(_dir, RunKeyStartupEntry.AppExe), entry.ExePath);
        Assert.False(entry.Available);  // not installed: the toggle is disabled
        File.WriteAllText(entry.ExePath, "");
        Assert.True(entry.Available);
    }
}
