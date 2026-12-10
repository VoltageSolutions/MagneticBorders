using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// Magnetic attraction with real mouse input, in the rig's apart layout: two windows 120 px apart. The mouse moves at
/// about 500 px per second, slower than the snapping speed (SNAP-012).
/// </summary>
[Collection(OnTheDesktop.Name)]
public sealed class AttractionTests
{
    private const int PullInPx = 16;
    private const int BreakawayPx = 24;

    /// <summary>
    /// SNAP-010, SNAP-011, and SNAP-033: a window moved or resized toward another one snaps edge to edge and stays held
    /// within the breakaway distance; past it, the edge leaves the line and ends under the cursor.
    /// </summary>
    [Theory]
    [InlineData("cpp", "move")]
    [InlineData("rust", "move")]
    [InlineData("cpp", "resize")]
    [InlineData("rust", "resize")]
    public void AnEdgeSnapsToTheOtherWindow_AndBreaksAway(string engine, string kind)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AnEdgeSnapsToTheOtherWindow_AndBreaksAway)}-{kind}", () =>
        {
            using var rig = Rig.Open("apart");
            var held = rig.Attract(kind, true, PullInPx, BreakawayPx, 4, 8, 200);
            Assert.True(held.Ok, $"a held {kind} ended {held.ErrorPx} px off the line (the other window moved: {held.OtherMoved})");
            Assert.Equal(0, held.HoldOff);

            var broke = rig.Attract(kind, false, PullInPx, BreakawayPx, 4, 8, 200);
            Assert.True(broke.Ok, $"a {kind} past the breakaway distance ended {broke.ErrorPx} px from under the cursor (the other window moved: {broke.OtherMoved})");
        });
    }
}
