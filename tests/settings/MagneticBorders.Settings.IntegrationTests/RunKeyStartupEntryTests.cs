using MagneticBorders.Settings.Core;
using Microsoft.Win32;
using Xunit;

namespace MagneticBorders.Settings.Tests;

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
