using System.Diagnostics;

namespace MagneticBorders.ApplicationTests;

/// <summary>Starting, a second launch, and quitting, for the published engines.</summary>
[Collection(OnTheDesktop.Name)]
public sealed class LifecycleTests
{
    /// <summary>PIPE-014: quit is answered, then the engine exits at once.</summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    public void Quit_AnswersAndExitsWithinOneSecond(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(Quit_AnswersAndExitsWithinOneSecond), () =>
        {
            Assert.Contains("\"ok\":true", Engine.Request("""{"cmd":"quit"}"""), StringComparison.Ordinal);
            Assert.True(running.Process.WaitForExit(1000), "the engine was still running 1 second after it answered quit");
            Assert.Equal(0, running.Process.ExitCode);
        });
    }

    /// <summary>
    /// ENG-010 and ENG-011: a second launch of any build, while one runs, says "Magnetic Borders is already running."
    /// and exits with code 1, and the first one keeps running.
    /// </summary>
    [Theory]
    [InlineData("cpp", "cpp")]
    [InlineData("cpp", "rust")]
    [InlineData("rust", "rust")]
    [InlineData("rust", "cpp")]
    public void ASecondLaunch_SaysItIsAlreadyRunning_AndExits(string first, string second)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(first);
        TestDiagnostics.Run(first, $"{nameof(ASecondLaunch_SaysItIsAlreadyRunning_AndExits)}-{second}", () =>
        {
            using var launch = Process.Start(new ProcessStartInfo(Engine.ExePath(second)) { UseShellExecute = false })!;
            try
            {
                var box = WaitForDialog(launch, TimeSpan.FromSeconds(10));
                Assert.Equal("Magnetic Borders is already running.", NativeMethods.DialogText(box));
                Close(box);
                Assert.True(launch.WaitForExit(5000), "the second launch did not exit after its message box closed");
                Assert.Equal(1, launch.ExitCode);
                Assert.Equal(first, running.Status().Engine);
            }
            finally
            {
                // A launch left running keeps the single-instance mutex open, and every later start would see it.
                if (!launch.HasExited) { launch.Kill(); }
            }
        });
    }

    /// <summary>Clicks the message box's OK button; closes the box if it is still there a second later.</summary>
    private static void Close(IntPtr box)
    {
        Thread.Sleep(300);   // let the box finish initializing before it gets input
        var ok = NativeMethods.ChildOfClass(box, "Button");
        if (ok != IntPtr.Zero) { NativeMethods.SendMessage(ok, NativeMethods.BmClick, IntPtr.Zero, IntPtr.Zero); }
        for (var i = 0; i < 10 && NativeMethods.IsWindow(box); i++) { Thread.Sleep(100); }
        if (NativeMethods.IsWindow(box)) { NativeMethods.PostMessage(box, NativeMethods.WmClose, IntPtr.Zero, IntPtr.Zero); }
    }

    private static IntPtr WaitForDialog(Process process, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (process.HasExited) { Assert.Fail($"the second launch exited with code {process.ExitCode} without a message box"); }
            foreach (var hwnd in NativeMethods.WindowsOf(process.Id))
            {
                if (NativeMethods.ClassName(hwnd) == "#32770") { return hwnd; }
            }
            Thread.Sleep(100);
        }
        if (!process.HasExited) { process.Kill(); }
        Assert.Fail("the second launch showed no message box within " + timeout.TotalSeconds + " seconds");
        return IntPtr.Zero;
    }
}
