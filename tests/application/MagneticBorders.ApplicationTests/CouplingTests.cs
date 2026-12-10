using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// Magnetic coupling with real mouse input: the border between two windows, dragged and released. Each test runs at
/// every display scale in <see cref="Scales"/>.
/// </summary>
[Collection(OnTheDesktop.Name)]
[TestCaseOrderer(ByScale.TypeName, ByScale.AssemblyName)]
public sealed class CouplingTests
{
    private const int DragPx = 160;

    public static TheoryData<int, string> ScalesAndEngines => Scales.WithEngines();

    /// <summary>RESIZE-022 and RESIZE-030: the neighbor's left edge follows the dragged right edge; PIPE-010 counts the drag.</summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void DraggingTheSharedBorder_ResizesTheNeighbor(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(DraggingTheSharedBorder_ResizesTheNeighbor)}-{scale}", () =>
        {
            using var rig = Rig.Open("pair");
            DragAndCheckTheNeighborFollows(rig, running);
        });
    }

    /// <summary>
    /// RESIZE-014: the dragged window is not DPI aware, so at a scale above 100% Windows scales it and it works in
    /// coordinates of its own. The neighbor still follows the edge the user sees.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void ADpiUnawareWindow_ResizesItsNeighbor(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(ADpiUnawareWindow_ResizesItsNeighbor)}-{scale}", () =>
        {
            using var rig = Rig.OpenDragged("pair", "unaware", 0);
            Assert.Equal(96, rig.DraggedDpi);
            Assert.Equal((uint)(96 * scale / 100), DisplayScale.PrimaryDpi());
            DragAndCheckTheNeighborFollows(rig, running);
        });
    }

    /// <summary>
    /// RESIZE-031, RESIZE-037, and RESIZE-045: the neighbor cannot be made narrower than its minimum width, so it stops
    /// there, and at the release the dragged edge goes back to meet it.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void TheNeighborStopsAtItsMinimumWidth_AndTheDraggedEdgeMeetsIt(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(TheNeighborStopsAtItsMinimumWidth_AndTheDraggedEdgeMeetsIt)}-{scale}", () =>
        {
            using var rig = Rig.Open("pair");
            int room = DragPx / 2;
            int minimum = rig.OuterWidth(1) - room;
            rig.SetMinWidth(1, minimum);
            int[] dragged0 = rig.Frame(0), neighbor0 = rig.Frame(1);
            var gap = neighbor0[0] - dragged0[2];

            rig.DragOut(DragPx, 4, 8, 400);

            int[] dragged1 = rig.Frame(0), neighbor1 = rig.Frame(1);
            Assert.Equal(minimum, rig.OuterWidth(1));
            Assert.Equal(neighbor0[2], neighbor1[2]);
            Assert.Equal(neighbor1[0], dragged1[2] + gap);
            Assert.True(dragged1[2] - dragged0[2] >= room / 2,
                $"the dragged edge moved {dragged1[2] - dragged0[2]} px, so the drag did not resize the window");
        });
    }

    /// <summary>
    /// PIPE-013 and RESIZE-019: after settings.json turns Magnetic Borders off and the pipe asks for a reload, the same
    /// drag moves only the dragged window.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void AfterReloadWithMagneticBordersOff_TheNeighborStays(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AfterReloadWithMagneticBordersOff_TheNeighborStays)}-{scale}", () =>
        {
            Assert.True(running.Status().Enabled);
            EngineSettings.Write(enabled: false);
            Assert.Contains("\"ok\":true", Engine.Request("""{"cmd":"reload"}"""), StringComparison.Ordinal);
            var before = running.Status();
            Assert.False(before.Enabled);

            using var rig = Rig.Open("pair");
            int[] dragged0 = rig.Frame(0), neighbor0 = rig.Frame(1);
            rig.DragOut(DragPx, 4, 8, 400);

            int[] dragged1 = rig.Frame(0), neighbor1 = rig.Frame(1);
            Assert.True(dragged1[2] - dragged0[2] >= DragPx / 2,
                $"the dragged edge moved {dragged1[2] - dragged0[2]} px, so the drag did not resize the window");
            Assert.Equal(neighbor0, neighbor1);
            Assert.Equal(before.CoupledDrags, running.Status().CoupledDrags);
        });
    }

    private static void DragAndCheckTheNeighborFollows(Rig rig, Engine running)
    {
        var before = running.Status();
        int[] dragged0 = rig.Frame(0), neighbor0 = rig.Frame(1);
        var gap = neighbor0[0] - dragged0[2];

        rig.DragOut(DragPx, 4, 8, 400);

        int[] dragged1 = rig.Frame(0), neighbor1 = rig.Frame(1);
        Assert.True(dragged1[2] - dragged0[2] >= DragPx / 2,
            $"the dragged edge moved {dragged1[2] - dragged0[2]} px, so the drag did not resize the window");
        Assert.Equal(dragged1[2] + gap, neighbor1[0]);
        Assert.Equal(neighbor0[2], neighbor1[2]);
        Assert.Equal(before.CoupledDrags + 1, running.Status().CoupledDrags);
    }
}
