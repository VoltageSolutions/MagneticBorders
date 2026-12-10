using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// Magnetic Borders with PowerToys FancyZones (the PowerToys category): windows dropped into zones with a Shift drag,
/// then coupled and attracted. The layout is three columns with 16 px between zones (<see cref="FancyZones"/>), and the
/// zone each window lands in comes from FancyZones itself, so no zone geometry is assumed. Real input, so x64 only.
/// </summary>
[Collection(OnTheDesktop.Name)]
[Trait("Category", PowerToys)]
public sealed class FancyZonesTests : IClassFixture<FancyZones>
{
    public const string PowerToys = "PowerToys";
    private const int DragPx = 60;

    public static TheoryData<string> Engines => new() { "cpp", "rust" };

    /// <summary>
    /// RESIZE-001 with FancyZones: two windows in neighboring zones sit 16 px apart. With the coupling zone at 24 px,
    /// dragging the border between them resizes both, and the gap stays.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ZonedWindows_Couple_WhenTheCouplingZoneCoversTheZoneSpacing(string engine)
    {
        EngineSettings.Write(enabled: true, couplingTolerancePx: 24);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(ZonedWindows_Couple_WhenTheCouplingZoneCoversTheZoneSpacing), () =>
        {
            using var rig = Rig.Open("pair");
            DropInZone(rig, 0, 0);
            DropInZone(rig, 1, 1);
            int[] a0 = rig.Frame(0), b0 = rig.Frame(1);
            int gap = b0[0] - a0[2];
            Assert.True(gap is > 0 and <= 24, $"the zoned windows are {gap} px apart, not within the 24 px coupling zone");

            rig.DragRightBorder(0, DragPx);

            int[] a1 = rig.Frame(0), b1 = rig.Frame(1);
            Assert.True(a1[2] - a0[2] >= DragPx / 2, $"the dragged edge moved {a1[2] - a0[2]} px, so the drag did not resize the window");
            Assert.Equal(a1[2] + gap, b1[0]);
            Assert.Equal(b0[2], b1[2]);
        });
    }

    /// <summary>
    /// RESIZE-001 with FancyZones: with the default coupling zone of 12 px, narrower than the 16 px between zones, the
    /// zoned windows are not neighbors, and dragging one border leaves the other window alone.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ZonedWindows_DoNotCouple_WhenTheZoneSpacingIsWider(string engine)
    {
        EngineSettings.Write(enabled: true, couplingTolerancePx: 12);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(ZonedWindows_DoNotCouple_WhenTheZoneSpacingIsWider), () =>
        {
            using var rig = Rig.Open("pair");
            DropInZone(rig, 0, 0);
            DropInZone(rig, 1, 1);
            int[] a0 = rig.Frame(0), b0 = rig.Frame(1);
            int gap = b0[0] - a0[2];
            Assert.True(gap > 12, $"the zoned windows are {gap} px apart, within the 12 px coupling zone");

            rig.DragRightBorder(0, DragPx);

            int[] a1 = rig.Frame(0), b1 = rig.Frame(1);
            Assert.True(a1[2] - a0[2] >= DragPx / 2, $"the dragged edge moved {a1[2] - a0[2]} px, so the drag did not resize the window");
            Assert.Equal(b0, b1);
        });
    }

    /// <summary>
    /// RESIZE-001 with three zones: dragging the middle window's right border moves the right window with it and leaves
    /// the left window, on the middle window's other border, where it is.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void ThreeZones_TheMiddleWindowsBorder_MovesOnlyItsNeighbor(string engine)
    {
        EngineSettings.Write(enabled: true, couplingTolerancePx: 24);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(ThreeZones_TheMiddleWindowsBorder_MovesOnlyItsNeighbor), () =>
        {
            using var rig = Rig.Open("row3");
            DropInZone(rig, 0, 0);
            DropInZone(rig, 1, 1);
            DropInZone(rig, 2, 2);
            int[] l0 = rig.Frame(0), m0 = rig.Frame(1), r0 = rig.Frame(2);
            int gap = r0[0] - m0[2];

            rig.DragRightBorder(1, DragPx);

            int[] l1 = rig.Frame(0), m1 = rig.Frame(1), r1 = rig.Frame(2);
            Assert.True(m1[2] - m0[2] >= DragPx / 2, $"the dragged edge moved {m1[2] - m0[2]} px, so the drag did not resize the window");
            Assert.Equal(m1[2] + gap, r1[0]);
            Assert.Equal(r0[2], r1[2]);
            Assert.Equal(l0, l1);
            Assert.Equal(m0[0], m1[0]);
        });
    }

    /// <summary>
    /// SNAP-010 with FancyZones: a window moved by its title bar toward a zoned window snaps edge to edge with it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void AWindowMovedTowardAZonedWindow_SnapsToIt(string engine)
    {
        EngineSettings.Write(enabled: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(AWindowMovedTowardAZonedWindow_SnapsToIt), () =>
        {
            using var rig = Rig.Open("pair");
            DropInZone(rig, 0, 0);
            DropInZone(rig, 1, 1);
            int[] a = rig.Frame(0);
            // Out of its zone and down, then back toward the zoned window, aiming 10 px short of its edge. Down, because a
            // drag along the top of the screen can end in one of Windows' own snap layouts.
            rig.DragCaptionBy(1, 300, 300);
            int[] b1 = rig.Frame(1);
            rig.DragCaptionBy(1, (a[2] + 10) - b1[0], 0);

            Assert.Equal(a[2], rig.Frame(1)[0]);
        });
    }

    /// <summary>
    /// FancyZones owns a Shift drag: with Magnetic attraction on, a window dropped into a zone ends exactly where
    /// FancyZones puts it with Magnetic Borders off, though attraction holds it on the screen edge on the way.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void AShiftDrag_EndsInItsZone_WithMagneticAttractionOn(string engine)
    {
        EngineSettings.Write(enabled: false);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, nameof(AShiftDrag_EndsInItsZone_WithMagneticAttractionOn), () =>
        {
            var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            // The cursor ends near the left side of the screen, so the window's left edge crosses the screen edge, where
            // attraction holds it.
            var to = (X: work.Left + 150, Y: work.Top + (work.Height / 2));
            using var rig = Rig.Open("pair");
            rig.DragCaptionTo(0, to.X, to.Y, shift: true);
            int[] zone = rig.Frame(0);

            rig.Reset();
            EngineSettings.Write(enabled: true);
            Assert.Contains("\"ok\":true", Engine.Request("""{"cmd":"reload"}"""), StringComparison.Ordinal);
            Assert.True(running.Status().Enabled);
            rig.DragCaptionTo(0, to.X, to.Y, shift: true);

            Assert.Equal(zone, rig.Frame(0));
        });
    }

    /// <summary>Drops rig window <paramref name="index"/> into zone <paramref name="zone"/> with a Shift drag of its title bar.</summary>
    private static void DropInZone(Rig rig, int index, int zone)
    {
        var before = rig.Frame(index);
        var (x, y) = FancyZones.ZoneCenter(zone);
        rig.DragCaptionTo(index, x, y, shift: true);
        var after = rig.Frame(index);
        Assert.True(after[2] - after[0] != before[2] - before[0] || after[3] - after[1] != before[3] - before[1],
            $"window {index} kept its size after a Shift drag into zone {zone}, so FancyZones did not snap it ({string.Join(",", before)} -> {string.Join(",", after)})");
    }
}
