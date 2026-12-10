using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// Magnetic attraction with real mouse input, in the rig's apart layout: two windows 120 px apart. The mouse moves at
/// about 500 px per second, slower than the snapping speed (SNAP-012). Each test runs at every display scale in
/// <see cref="Scales"/>.
/// </summary>
[Collection(OnTheDesktop.Name)]
[TestCaseOrderer(ByScale.TypeName, ByScale.AssemblyName)]
public sealed class AttractionTests
{
    private const int PullInPx = 16;
    private const int BreakawayPx = 24;

    public static TheoryData<int, string, string> ScalesEnginesAndKinds()
    {
        var data = new TheoryData<int, string, string>();
        foreach (var scale in Scales.All)
        {
            foreach (var kind in new[] { "move", "resize" })
            {
                data.Add(scale, "cpp", kind);
                data.Add(scale, "rust", kind);
            }
        }
        return data;
    }

    public static TheoryData<int, string> ScalesAndEngines => Scales.WithEngines();

    /// <summary>
    /// SNAP-010, SNAP-011, and SNAP-033: a window moved or resized toward another one snaps edge to edge and stays held
    /// within the breakaway distance; past it, the edge leaves the line and ends under the cursor.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesEnginesAndKinds))]
    public void AnEdgeSnapsToTheOtherWindow_AndBreaksAway(int scale, string engine, string kind)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AnEdgeSnapsToTheOtherWindow_AndBreaksAway)}-{kind}-{scale}", () =>
        {
            using var rig = Rig.Open("apart");
            var test = $"{nameof(AnEdgeSnapsToTheOtherWindow_AndBreaksAway)}({scale}, {engine}, {kind})";
            DragRetry.Once(test, "held", () =>
            {
                var held = rig.Attract(kind, true, PullInPx, BreakawayPx, 4, 8, 200);
                Assert.True(held.Ok, $"a held {kind} ended {held.ErrorPx} px off the line (the other window moved: {held.OtherMoved})");
                Assert.Equal(0, held.HoldOff);
            });
            DragRetry.Once(test, "breakaway", () =>
            {
                var broke = rig.Attract(kind, false, PullInPx, BreakawayPx, 4, 8, 200);
                Assert.True(broke.Ok, $"a {kind} past the breakaway distance ended {broke.ErrorPx} px from under the cursor (the other window moved: {broke.OtherMoved})");
            });
        });
    }

    /// <summary>
    /// SNAP-082: a window that is not DPI aware, moved onto another window's edge and let go while held, ends on the
    /// line. At 125% Windows scales such a window (as it does Device Manager) in steps of 1.25 px, so it can land on only
    /// 4 of every 5 pixels; on a line it cannot reach, Windows puts it 1 px off, and no move can do better without
    /// resizing it. The other window's edge is tried at 5 pixels in a row, so at 125% one line is out of reach.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void AHeldDpiUnawareWindow_EndsOnTheLine(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AHeldDpiUnawareWindow_EndsOnTheLine)}-{scale}", () =>
        {
            using var rig = Rig.OpenDragged("apart", "unaware", 0);
            Assert.Equal(96, rig.DraggedDpi);
            Assert.Equal((uint)(96 * scale / 100), DisplayScale.PrimaryDpi());
            var test = $"{nameof(AHeldDpiUnawareWindow_EndsOnTheLine)}({scale}, {engine})";
            var ends = new List<int>();
            for (int shift = 0; shift < 5; shift++)
            {
                if (shift > 0) { rig.ShiftTarget(1, 1); }
                // The right edge against the line: 0 is on it, -1 is 1 px short, and 1 is 1 px across it. At 100%
                // every line is reachable; at 125% Windows can miss one by 1 px.
                int end = 0;
                DragRetry.Once(test, $"line +{shift} px", () =>
                {
                    var held = rig.Attract("move", true, PullInPx, BreakawayPx, 4, 8, 200);
                    Assert.False(held.OtherMoved, $"line +{shift} px: the other window moved");
                    end = held.ErrorPx;
                    Assert.True(scale == 100 ? end == 0 : Math.Abs(end) <= 1, $"line +{shift} px: the window ended {end} px off");
                });
                ends.Add(end);
            }
            var report = string.Join(", ", ends.Select((e, i) => $"+{i} px: {e}"));
            if (scale == 100)
            {
                Assert.True(ends.All(e => e == 0), "at 100% every line is reachable, but the window ended at " + report);
            }
            else
            {
                Assert.True(ends.All(e => Math.Abs(e) <= 1), "the window must end on the line, or within the 1 px Windows rounds a scaled window by: " + report);
                Assert.True(ends.Count(e => e == 0) >= 4, "a scaled window misses at most 1 line in 5: " + report);
            }
        });
    }
}
