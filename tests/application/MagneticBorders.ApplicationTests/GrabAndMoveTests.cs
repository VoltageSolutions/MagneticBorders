using MagneticBorders.TestRig;

namespace MagneticBorders.ApplicationTests;

/// <summary>
/// Magnetic attraction for windows moved or resized with PowerToys Grab And Move (SNAP-100 to SNAP-104), in the rig's
/// apart layout: two windows 120 px apart. Grab And Move ignores injected input, so the rig stands in for it
/// (<see cref="Rig.MoveLikeGrabAndMove"/>): it shows an overlay of Grab And Move's window class, moves the window
/// every 16 ms with no move/size loop, and hides the overlay at the release. Each test runs at every display scale in
/// <see cref="Scales"/>. A hand test with the real Grab And Move is on the Tests page.
/// </summary>
[Collection(OnTheDesktop.Name)]
[TestCaseOrderer(ByScale.TypeName, ByScale.AssemblyName)]
public sealed class GrabAndMoveTests
{
    // The windows end this far apart: within the pull-in distance at every scale (16 px, scaled), and far enough that
    // a snap is plain to see.
    private const int ShortPx = 8;
    // The button is held still this long before the release, longer than any quiet time the engines wait for.
    private const int HoldMs = 1200;

    public static TheoryData<int, string> ScalesAndEngines => Scales.WithEngines();

    /// <summary>
    /// SNAP-100 to SNAP-102: a window moved toward another one and dropped short of it moves onto its edge at the
    /// release, and not before: while the button is held still, nothing moves it.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void AWindowDroppedNearAnother_SnapsToItsEdge(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true, couplingTolerancePx: 12, grabAndMove: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AWindowDroppedNearAnother_SnapsToItsEdge)}-{scale}", () =>
        {
            using var rig = Rig.Open("apart");
            int[] a = rig.Frame(0), b0 = rig.Frame(1);
            int dx = a[2] + ShortPx - b0[0];

            int[] held = rig.MoveLikeGrabAndMove(1, dx, 0, HoldMs);

            Assert.True(held[0] == a[2] + ShortPx, $"while the button was held, the window's left edge was at {held[0]}, not {a[2] + ShortPx} where Grab And Move put it");
            int[] b1 = rig.Frame(1);
            Assert.True(b1[0] == a[2], $"after the release the window's left edge is at {b1[0]}, not on the other window's right edge at {a[2]}");
            Assert.Equal(b0[2] - b0[0], b1[2] - b1[0]);
            Assert.Equal(b0[1], b1[1]);
        });
    }

    /// <summary>SNAP-102: a window resized from its right edge toward another one moves only that edge onto it.</summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void AnEdgeResizedNearAnotherWindow_SnapsToIt(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true, couplingTolerancePx: 12, grabAndMove: true);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(AnEdgeResizedNearAnotherWindow_SnapsToIt)}-{scale}", () =>
        {
            using var rig = Rig.Open("apart");
            int[] a0 = rig.Frame(0), b = rig.Frame(1);
            int dx = b[0] - ShortPx - a0[2];

            int[] held = rig.ResizeRightLikeGrabAndMove(0, dx, HoldMs);

            Assert.True(held[2] == b[0] - ShortPx, $"while the button was held, the right edge was at {held[2]}, not {b[0] - ShortPx} where Grab And Move put it");
            int[] a1 = rig.Frame(0);
            Assert.True(a1[2] == b[0], $"after the release the right edge is at {a1[2]}, not on the other window's left edge at {b[0]}");
            Assert.Equal(a0[0], a1[0]);
            Assert.Equal(a0[1], a1[1]);
            Assert.Equal(a0[3], a1[3]);
        });
    }

    /// <summary>SNAP-100: with Grab And Move support off, which is the default, a dropped window stays where it is.</summary>
    [Theory]
    [MemberData(nameof(ScalesAndEngines))]
    public void WithTheSettingOff_ADroppedWindowStaysWhereItIs(int scale, string engine)
    {
        Scales.Use(scale);
        EngineSettings.Write(enabled: true, couplingTolerancePx: 12, grabAndMove: false);
        using var running = Engine.Start(engine);
        TestDiagnostics.Run(engine, $"{nameof(WithTheSettingOff_ADroppedWindowStaysWhereItIs)}-{scale}", () =>
        {
            using var rig = Rig.Open("apart");
            int[] a = rig.Frame(0), b0 = rig.Frame(1);
            int dx = a[2] + ShortPx - b0[0];

            rig.MoveLikeGrabAndMove(1, dx, 0, 100);

            int[] b1 = rig.Frame(1);
            Assert.True(b1[0] == a[2] + ShortPx, $"the window's left edge is at {b1[0]}, not {a[2] + ShortPx} where Grab And Move dropped it");
        });
    }
}
