using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// The notice for apps running as administrator (ENG-110, ENG-111, ENG-115). The rig's windows belong to this test
/// process, so they are elevated when the test runs as administrator, as it does on the CI runners. The engine is
/// started without administrator rights, so it cannot move them. A test run without administrator rights has no
/// elevated window to drag, so these tests pass without checking anything there. The notification itself is a hand
/// test on the Tests page: Windows shows it outside any window the rig can read.
/// </summary>
[Collection(OnTheDesktop.Name)]
public sealed class ElevatedNoticeTests
{
    public static TheoryData<string> Engines => new() { "cpp", "rust" };

    private static string LogPath(string engine) => Path.Combine(Paths.DataDir, "logs", engine + ".log");

    /// <summary>The engine's log from <paramref name="offset"/> on, read while the engine may still write it.</summary>
    private static string LogFrom(string engine, long offset)
    {
        var path = LogPath(engine);
        if (!File.Exists(path)) { return string.Empty; }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length) { offset = 0; }
        stream.Seek(offset, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int CountOf(string text, string part)
    {
        int count = 0;
        for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) { count++; }
        return count;
    }

    /// <summary>
    /// ENG-110, ENG-111, ENG-115: dragging a window of an app running as administrator logs the notice once, and a
    /// second drag in the same run logs nothing more.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void DraggingAnElevatedWindow_LogsTheNoticeOncePerRun(string engine)
    {
        if (!Environment.IsPrivilegedProcess) { return; }
        EngineSettings.Write(enabled: true);
        var path = LogPath(engine);
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        using var running = Engine.StartWithoutElevation(engine);
        TestDiagnostics.Run(engine, nameof(DraggingAnElevatedWindow_LogsTheNoticeOncePerRun), () =>
        {
            using var rig = Rig.Open("pair");
            rig.DragCaptionBy(1, 0, 120);
            string why = $"the engine did not log the notice for the elevated window (engine elevated: {NativeMethods.IsElevated(running.Process)?.ToString() ?? "unknown"})";
            SettingsApp.Until(() => CountOf(LogFrom(engine, offset), "elevated window id=") == 1, why);
            Assert.Contains(" notice ", LogFrom(engine, offset), StringComparison.Ordinal);

            rig.DragCaptionBy(1, 0, -120);
            Thread.Sleep(500);
            Assert.Equal(1, CountOf(LogFrom(engine, offset), "elevated window id="));
        });
    }
}
