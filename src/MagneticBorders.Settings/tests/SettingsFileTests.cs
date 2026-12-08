using System.Text.Json.Nodes;
using MagneticBorders.Settings.Core;
using Xunit;

namespace MagneticBorders.Settings.Tests;

/// <summary>Reading, saving, and resetting settings.json in each state (UI-060 to UI-065, CFG-001, CFG-019).</summary>
public class SettingsFileStoreTests
{
    [Fact]
    public void Read_MissingFile_IsMissingWithDefaults()
    {
        using var t = new TempDir();
        var r = new SettingsStore(t.File).Read();
        Assert.Equal(SettingsFileState.Missing, r.State);
        Assert.Null(r.Error);
        Assert.Equal(12, r.Settings.CouplingTolerancePx);
    }

    [Fact]
    public void Read_ValidFile_IsReadable()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"schema\":1,\"coupling\":{\"tolerance_px\":7}}");
        var r = new SettingsStore(t.File).Read();
        Assert.Equal(SettingsFileState.Readable, r.State);
        Assert.Equal(7, r.Settings.CouplingTolerancePx);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2,3]")]
    [InlineData("")]
    public void Read_BrokenFile_IsUnreadableWithAReason(string text)
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, text);
        var r = new SettingsStore(t.File).Read();
        Assert.Equal(SettingsFileState.Unreadable, r.State);
        Assert.False(string.IsNullOrEmpty(r.Error));
        Assert.Equal(12, r.Settings.CouplingTolerancePx);
    }

    [Fact]
    public void Read_LockedFile_IsUnreadable()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{}");
        using var hold = new FileStream(t.File, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(SettingsFileState.Unreadable, new SettingsStore(t.File).Read().State);
    }

    [Fact]
    public void Read_HigherSchema_IsNewerAndStillRead()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"schema\":2,\"coupling\":{\"tolerance_px\":9}}");
        var r = new SettingsStore(t.File).Read();
        Assert.Equal(SettingsFileState.Newer, r.State);
        Assert.Equal(9, r.Settings.CouplingTolerancePx);
    }

    [Fact]
    public void Save_NeverWritesOverAnUnreadableFile()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ \"coupling\": oops }");
        var store = new SettingsStore(t.File);
        Assert.Throws<SettingsUnreadableException>(() => store.Save(new AppSettings()));
        Assert.Equal("{ \"coupling\": oops }", File.ReadAllText(t.File));
    }

    [Fact]
    public void Save_KeepsAHigherSchemaAndItsKeys()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"schema\":3,\"future\":true}");
        var store = new SettingsStore(t.File);
        store.Save(new AppSettings { CouplingTolerancePx = 4 });
        var root = JsonNode.Parse(File.ReadAllText(t.File))!.AsObject();
        Assert.Equal(3, root["schema"]!.GetValue<int>());
        Assert.True(root["future"]!.GetValue<bool>());
        Assert.Equal(4, root["coupling"]!["tolerance_px"]!.GetValue<int>());
    }

    [Fact]
    public void Save_WritesSchemaOneOverALowerOrMissingSchema()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"schema\":\"x\"}");
        new SettingsStore(t.File).Save(new AppSettings());
        Assert.Equal(1, JsonNode.Parse(File.ReadAllText(t.File))!["schema"]!.GetValue<int>());
    }

    [Fact]
    public void ResetToDefaults_KeepsTheBrokenFileAsBak()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ broken");
        var store = new SettingsStore(t.File);
        File.WriteAllText(store.BackupPath, "older");
        store.ResetToDefaults();
        Assert.Equal("{ broken", File.ReadAllText(store.BackupPath));
        var r = store.Read();
        Assert.Equal(SettingsFileState.Readable, r.State);
        Assert.Equal(12, r.Settings.CouplingTolerancePx);
    }

    [Fact]
    public void ResetToDefaults_WithNoFile_WritesDefaults()
    {
        using var t = new TempDir();
        var store = new SettingsStore(t.File);
        store.ResetToDefaults();
        Assert.False(File.Exists(store.BackupPath));
        Assert.Equal(SettingsFileState.Readable, store.Read().State);
    }

    [Fact]
    public void LoggingVerbose_RoundTripsAndKeepsSiblings()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"logging\":{\"verbose\":true,\"level\":\"x\"}}");
        var store = new SettingsStore(t.File);
        var s = store.Load();
        Assert.True(s.LoggingVerbose);
        s.LoggingVerbose = false;
        store.Save(s);
        var logging = JsonNode.Parse(File.ReadAllText(t.File))!["logging"]!;
        Assert.False(logging["verbose"]!.GetValue<bool>());
        Assert.Equal("x", logging["level"]!.GetValue<string>());
    }

    [Fact]
    public void LogDir_IsTheLogsFolderUnderDataDir() =>
        Assert.Equal(Path.Join(SettingsStore.DataDir, "logs"), SettingsStore.LogDir);

    [Fact]
    public void SettingsUnreadableException_HasTheUsualConstructors()
    {
        Assert.Equal("m", new SettingsUnreadableException("m").Message);
        Assert.NotNull(new SettingsUnreadableException().Message);
        var inner = new IOException("i");
        Assert.Same(inner, new SettingsUnreadableException("m", inner).InnerException);
    }
}

/// <summary>How the view model reacts to each state of settings.json and to failed saves.</summary>
public class SettingsFileViewModelTests
{
    private sealed class DownClient : IEngineClient
    {
        public Task<PipeResponse> SendAsync(string cmd, CancellationToken ct = default) =>
            Task.FromResult(PipeResponse.Failure("engine not reachable"));
    }

    /// <summary>A real store whose saves and resets can be made to fail.</summary>
    private sealed class FlakyStore : ISettingsStore
    {
        private readonly SettingsStore _inner;
        public FlakyStore(string path) => _inner = new SettingsStore(path);
        public Exception? FailWith { get; set; }
        public int Saves { get; private set; }
        public string Path => _inner.Path;
        public DateTime LastWriteUtc => _inner.LastWriteUtc;
        public SettingsRead Read() => _inner.Read();
        public void Save(AppSettings settings)
        {
            Saves++;
            if (FailWith is not null) throw FailWith;
            _inner.Save(settings);
        }
        public void ResetToDefaults()
        {
            if (FailWith is not null) throw FailWith;
            _inner.ResetToDefaults();
        }
    }

    /// <summary>Records posted callbacks instead of running them, like a UI thread that is busy.</summary>
    private sealed class QueueContext : SynchronizationContext
    {
        public Queue<(SendOrPostCallback, object?)> Posted { get; } = new();
        public override void Post(SendOrPostCallback d, object? state) => Posted.Enqueue((d, state));
        public void RunAll()
        {
            while (Posted.Count > 0)
            {
                var (d, s) = Posted.Dequeue();
                d(s);
            }
        }
    }

    private static SettingsViewModel Make(ISettingsStore store) => new(store, new DownClient(), 60_000, "1.0.0");

    [Fact]
    public void UnreadableFile_DisablesEditingAndOpensTheBanner()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ nope");
        using var vm = Make(new SettingsStore(t.File));
        Assert.True(vm.FileUnreadable);
        Assert.False(vm.Editable);
        Assert.False(vm.FeaturesEnabled);
        Assert.False(vm.CouplingZoneEnabled);
        Assert.False(vm.AttractionZoneEnabled);
        Assert.True(vm.SaveProblem);
        Assert.False(string.IsNullOrEmpty(vm.FileError));
    }

    [Fact]
    public void UnreadableFile_IgnoresChangesAndNeverWrites()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ nope");
        using var vm = Make(new SettingsStore(t.File));
        vm.CouplingTolerance = 40;
        vm.NewApp = "game";
        vm.AddApp();
        vm.ExcludedApps.Add("x.exe");
        vm.RemoveApp("x.exe");
        vm.FlushSave();
        Assert.Equal("{ nope", File.ReadAllText(t.File));
        Assert.Contains("x.exe", vm.ExcludedApps);
    }

    [Fact]
    public async Task UnreadableFile_IsReadAgainOnEachPollUntilFixed()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ nope");
        using var vm = Make(new SettingsStore(t.File));
        var before = File.GetLastWriteTimeUtc(t.File);
        File.WriteAllText(t.File, "{\"coupling\":{\"tolerance_px\":30}}");
        File.SetLastWriteTimeUtc(t.File, before);   // the poll must not depend on the write time
        await vm.RefreshAsync();
        Assert.False(vm.FileUnreadable);
        Assert.True(vm.Editable);
        Assert.Equal(30, vm.CouplingTolerance);
        Assert.Null(vm.FileError);
    }

    [Fact]
    public void FileThatBreaksBeforeASave_DropsTheChange()
    {
        using var t = new TempDir();
        using var vm = Make(new SettingsStore(t.File));
        vm.CouplingTolerance = 40;
        File.WriteAllText(t.File, "{ broken");
        vm.FlushSave();
        Assert.True(vm.FileUnreadable);
        Assert.False(vm.SaveFailed);
        Assert.Equal("{ broken", File.ReadAllText(t.File));
        File.WriteAllText(t.File, "{}");
        vm.FlushSave();   // nothing pending any more
        Assert.Equal("{}", File.ReadAllText(t.File));
    }

    [Fact]
    public void ResetSettings_KeepsABackupAndLoadsTheDefaults()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ nope");
        var store = new SettingsStore(t.File);
        using var vm = Make(store);
        vm.ResetSettingsCommand.Execute(null);
        Assert.False(vm.FileUnreadable);
        Assert.True(vm.Editable);
        Assert.Equal("{ nope", File.ReadAllText(store.BackupPath));
        Assert.Equal(SettingsFileState.Readable, store.Read().State);
    }

    [Fact]
    public void ResetSettings_ThatFails_ShowsTheReason()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{ nope");
        var store = new FlakyStore(t.File) { FailWith = new IOException("in use") };
        using var vm = Make(store);
        vm.ResetSettings();
        Assert.Equal("in use", vm.SaveError);
        Assert.True(vm.FileUnreadable);
    }

    [Fact]
    public async Task FailedSave_StaysPendingAndIsTriedAgainOnThePoll()
    {
        using var t = new TempDir();
        var store = new FlakyStore(t.File) { FailWith = new UnauthorizedAccessException("denied") };
        using var vm = Make(store);
        vm.CouplingTolerance = 21;
        vm.FlushSave();
        Assert.True(vm.SaveFailed);
        Assert.True(vm.SaveProblem);
        Assert.Equal("denied", vm.SaveError);
        Assert.False(File.Exists(t.File));

        await vm.RefreshAsync();   // still failing
        Assert.Equal(2, store.Saves);
        Assert.True(vm.SaveFailed);

        store.FailWith = null;
        await vm.RefreshAsync();
        Assert.False(vm.SaveFailed);
        Assert.False(vm.SaveProblem);
        Assert.Equal(21, store.Read().Settings.CouplingTolerancePx);
    }

    [Fact]
    public void FailedSave_OnDispose_DoesNotThrow()
    {
        using var t = new TempDir();
        var store = new FlakyStore(t.File) { FailWith = new IOException("disk full") };
        var vm = Make(store);
        vm.Enabled = false;
        vm.Dispose();
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public void NewerFile_OpensTheInformationalBannerAndStaysEditable()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"schema\":2}");
        using var vm = Make(new SettingsStore(t.File));
        Assert.True(vm.FileNewer);
        Assert.True(vm.Editable);
        Assert.False(vm.SaveProblem);
        vm.Enabled = false;
        vm.FlushSave();
        Assert.True(vm.FileNewer);
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(t.File))!["schema"]!.GetValue<int>());
    }

    [Fact]
    public void LoggingVerbose_IsLoadedAndSaved()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"logging\":{\"verbose\":true}}");
        using var vm = Make(new SettingsStore(t.File));
        Assert.True(vm.LoggingVerbose);
        vm.LoggingVerbose = false;
        vm.FlushSave();
        Assert.False(new SettingsStore(t.File).Load().LoggingVerbose);
    }

    [Fact]
    public void ChangesFromTheTimerThread_ArePostedToTheUiContext()
    {
        using var t = new TempDir();
        var store = new FlakyStore(t.File) { FailWith = new IOException("busy") };
        var ui = new QueueContext();
        var previous = SynchronizationContext.Current;
        SettingsViewModel vm;
        SynchronizationContext.SetSynchronizationContext(ui);
        try { vm = Make(store); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        using (vm)
        {
            vm.Enabled = false;
            vm.FlushSave();   // runs off the UI context, as the debounce timer does
            Assert.Null(vm.SaveError);
            Assert.Single(ui.Posted);
            ui.RunAll();
            Assert.Equal("busy", vm.SaveError);
            store.FailWith = null;
        }
    }
}
