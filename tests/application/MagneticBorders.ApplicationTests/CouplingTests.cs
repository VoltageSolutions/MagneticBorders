using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>Magnetic coupling with real mouse input: the border between two windows, dragged and released.</summary>
[Collection(OnTheDesktop.Name)]
public sealed class CouplingTests
{
    private const int DragPx = 160;

    /// <summary>RESIZE-022 and RESIZE-030: the neighbor's left edge follows the dragged right edge; PIPE-010 counts the drag.</summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    public void DraggingTheSharedBorder_ResizesTheNeighbor(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(DraggingTheSharedBorder_ResizesTheNeighbor), () =>
        {
            using var rig = Rig.Open("pair");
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
        });
    }

    /// <summary>
    /// PIPE-013 and RESIZE-019: after settings.json turns Magnetic Borders off and the pipe asks for a reload, the same
    /// drag moves only the dragged window.
    /// </summary>
    [Theory]
    [InlineData("cpp")]
    [InlineData("rust")]
    public void AfterReloadWithMagneticBordersOff_TheNeighborStays(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(AfterReloadWithMagneticBordersOff_TheNeighborStays), () =>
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
}
