using MagneticBorders.Settings.Core;
using Microsoft.Win32;
using Xunit;

namespace MagneticBorders.Settings.Tests;

/// <summary>
/// ElevatedNoticeDismissal against the real registry, on Windows only (the CI runners). Each test uses its own key
/// under HKEY_CURRENT_USER\Software\MagneticBorders.Tests and deletes it, so the real key is never touched (UI-072).
/// </summary>
public sealed class ElevatedNoticeDismissalTests : IDisposable
{
    private const string Root = @"Software\MagneticBorders.Tests";
    private readonly string _key = $@"{Root}\{Guid.NewGuid():N}";

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
    }

    [Fact]
    public void Dismiss_WritesSecondsSince1970AsAQword_AndReadsThemBack()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new ElevatedNoticeDismissal(_key);
        Assert.Null(store.DismissedAt());

        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        store.Dismiss(now);
        Assert.Equal(now, store.DismissedAt());
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        Assert.Equal(RegistryValueKind.QWord, key.GetValueKind(null));
        Assert.Equal(1_800_000_000L, key.GetValue(null));
    }

    [Fact]
    public void AValueOfAnotherType_CountsAsNeverDismissed()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var key = Registry.CurrentUser.CreateSubKey(_key))
        {
            key.SetValue(null, "yesterday");
        }
        Assert.Null(new ElevatedNoticeDismissal(_key).DismissedAt());
    }

    /// <summary>ENG-113, UI-072: the settings app writes the key both engines read.</summary>
    [Fact]
    public void TheKeyIsTheOneBothEnginesRead()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Join(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var engines = Path.Join(dir.FullName, "src", "MagneticBorders");
        var cpp = File.ReadAllText(Path.Join(engines, "cpp", "win32", "elevation.hpp"));
        var rust = File.ReadAllText(Path.Join(engines, "rust", "win32", "src", "elevation.rs"));
        Assert.Contains(ElevatedNoticeDismissal.NoticeKey, cpp, StringComparison.Ordinal);
        Assert.Contains(ElevatedNoticeDismissal.NoticeKey, rust, StringComparison.Ordinal);
    }
}
