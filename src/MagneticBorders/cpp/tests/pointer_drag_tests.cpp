// GoogleTest cases for PointerDrag (SNAP-070 to SNAP-082 without the OS).
#include <gtest/gtest.h>

#include <utility>
#include <vector>

#include "core/pointer_drag.hpp"

using namespace mb;

namespace {

const Rect kWork{0, 0, 1000, 800};
/// The dragged window: 100x100 at (100, 400), grabbed with the cursor at (150, 410).
const Rect kFrame{100, 400, 200, 500};
const Point kGrab{150, 410};

/// A PointerDrag with only screen edges as targets and a clock that advances 100 ms per move (never fast).
/// Windows reports each mouse movement as the cursor's position plus that movement, so nudge() does the same.
struct Rig {
    PointerDrag d;
    Point cursor{kGrab};
    std::uint64_t t{0};
    explicit Rig(const AttractionConfig& cfg = {})
        : d(Attraction(cfg, std::vector<Rect>{}, kWork, {}), kFrame, kGrab) {}
    Point nudge(int dx, int dy) {
        t += 100;
        cursor = d.move({cursor.x + dx, cursor.y + dy}, t);
        return cursor;
    }
};

}  // namespace

TEST(PointerDrag, TheCursorGoesWhereTheMouseSendsItWhenNothingIsHeld) {  // SNAP-072
    Rig r;
    EXPECT_EQ(r.nudge(10, 10), (Point{160, 420}));
    EXPECT_EQ(r.d.window(), (Rect{110, 410, 210, 510}));
    EXPECT_FALSE(r.d.attraction().held());
}

TEST(PointerDrag, PullInMovesTheCursorSoTheWindowLandsOnTheLine) {  // SNAP-040, SNAP-072
    Rig r;
    // The window's left edge would be at 10: pulled to 0, so the cursor lands 10 px further left.
    EXPECT_EQ(r.nudge(-90, 0), (Point{50, 410}));
    EXPECT_EQ(r.d.window().l, 0);
    EXPECT_TRUE(r.d.attraction().held_x());
}

TEST(PointerDrag, AHeldAxisKeepsTheCursorStillWhileTheOtherAxisSlides) {  // SNAP-022, SNAP-071
    Rig r;
    (void)r.nudge(-90, 0);                         // held at x = 0, cursor x 50
    EXPECT_EQ(r.nudge(-5, 40), (Point{50, 450}));  // pushing left and down: only y moves
    EXPECT_EQ(r.nudge(8, 50), (Point{50, 500}));   // a small wiggle right: x stays
    EXPECT_EQ(r.d.window(), (Rect{0, 490, 100, 590}));
}

TEST(PointerDrag, BreakawayLetsGoWithoutAJump) {  // SNAP-041, SNAP-073
    Rig r;
    (void)r.nudge(-90, 0);  // free left edge 10, held at 0, cursor x 50
    // Push left: the free position builds up (0, then -20) while the cursor stays.
    EXPECT_EQ(r.nudge(-10, 0), (Point{50, 410}));
    EXPECT_EQ(r.nudge(-20, 0), (Point{50, 410}));
    // The next push takes the free position to -25, past the 24 px breakaway: the cursor moves by this push only.
    EXPECT_EQ(r.nudge(-5, 0), (Point{45, 410}));
    EXPECT_FALSE(r.d.attraction().held_x());
    EXPECT_EQ(r.d.window().l, -5);
}

TEST(PointerDrag, AfterBreakawayTheLineWaitsUntilTheWindowLeavesTheZone) {  // SNAP-042, SNAP-074
    Rig r;
    (void)r.nudge(-90, 0);
    (void)r.nudge(-30, 0);
    (void)r.nudge(-5, 0);  // let go, window left edge at -5
    EXPECT_FALSE(r.d.attraction().held_x());
    // Back toward the line: still blocked, the cursor moves freely.
    EXPECT_EQ(r.nudge(10, 0), (Point{55, 410}));
    EXPECT_FALSE(r.d.attraction().held_x());
    // Out of the zone (left edge 25, more than 16 px away), then back in: held again.
    EXPECT_EQ(r.nudge(20, 0), (Point{75, 410}));
    EXPECT_EQ(r.nudge(-10, 0), (Point{50, 410}));
    EXPECT_TRUE(r.d.attraction().held_x());
}

TEST(PointerDrag, ACornerHoldsTheCursorOnBothAxes) {  // SNAP-021
    Rig r;
    // Left edge 10 from 0 and bottom edge 795 from 800: both pulled.
    EXPECT_EQ(r.nudge(-90, 295), (Point{50, 710}));
    EXPECT_EQ(r.nudge(-3, 3), (Point{50, 710}));
    EXPECT_EQ(r.d.window(), (Rect{0, 700, 100, 800}));
}

TEST(PointerDrag, AFastMovePassesThroughTheLine) {  // SNAP-012
    PointerDrag d(Attraction({}, std::vector<Rect>{}, kWork, {}), kFrame, kGrab);
    (void)d.move({150, 410}, 0);  // the first move gives the speed its first sample
    // 90 px in 10 ms is 9000 px/s: nothing is held.
    EXPECT_EQ(d.move({60, 410}, 10), (Point{60, 410}));
    EXPECT_FALSE(d.attraction().held());
}

TEST(PointerDrag, TwoMatchingReportsTeachTheGrip) {  // SNAP-077
    // The grip measured at the start is (50, 10), but Windows really keeps the window 45 px left of the cursor.
    Rig r;
    (void)r.nudge(10, 0);  // cursor 160: Windows puts the window at 115
    EXPECT_FALSE(r.d.observe({115, 400, 215, 500}).grip);  // one report could be stale
    const Observation seen = r.d.observe({115, 400, 215, 500});
    ASSERT_TRUE(seen.grip);
    EXPECT_EQ(seen.grip->before, (Point{50, 10}));
    EXPECT_EQ(seen.grip->after, (Point{45, 10}));
    EXPECT_FALSE(seen.cursor);  // a free axis moves nothing
    // Pulled in to the left screen edge, the cursor goes where Windows puts the window exactly on it.
    EXPECT_EQ(r.nudge(-105, 0), (Point{45, 410}));
    EXPECT_TRUE(r.d.attraction().held_x());
}

TEST(PointerDrag, DifferentReportsTeachNothing) {  // SNAP-077
    Rig r;
    (void)r.nudge(10, 0);
    EXPECT_FALSE(r.d.observe({115, 400, 215, 500}).grip);
    (void)r.nudge(10, 0);
    EXPECT_FALSE(r.d.observe({115, 400, 215, 500}).grip);  // the cursor moved on: 170 - 115 differs
    EXPECT_EQ(r.d.grip(), (Point{50, 10}));
}

TEST(PointerDrag, TheGripStepIsHalfTheBreakaway) {  // SNAP-080
    EXPECT_EQ(Rig{}.d.grip_step(), 12);
    AttractionConfig cfg;
    cfg.pull_in = 0;
    cfg.breakaway = 0;
    EXPECT_EQ(Rig{cfg}.d.grip_step(), PointerDrag::kMinGripStep);
}

TEST(PointerDrag, ALaggingWindowDoesNotTeachItsLagWhileTheCursorMoves) {  // SNAP-080
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250: the window belongs at 200
    // A slow app trails the cursor by a steady 30 px while both move, so two reports in a row agree.
    (void)r.d.observe({170, 400, 270, 500});
    (void)r.nudge(10, 0);  // cursor 260
    EXPECT_FALSE(r.d.observe({180, 400, 280, 500}).grip);
    EXPECT_FALSE(r.d.lagging());
    EXPECT_EQ(r.d.grip(), (Point{50, 10}));
    // Pulled in to the left screen edge with the grip from the start, not the lag.
    EXPECT_EQ(r.nudge(-205, 0), (Point{50, 410}));
    EXPECT_TRUE(r.d.attraction().held_x());
}

TEST(PointerDrag, ALargeGripChangeCountsOnceTheCursorStoodStill) {  // SNAP-080
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250
    // The window really is 30 px further left of the cursor than at the start: the reports agree while the
    // cursor stands still.
    (void)r.d.observe({170, 400, 270, 500});
    (void)r.d.observe({170, 400, 270, 500});
    EXPECT_FALSE(r.d.observe({170, 400, 270, 500}).grip);  // learned on the second report already
    EXPECT_EQ(r.d.grip(), (Point{80, 10}));
}

TEST(PointerDrag, ASmallGripChangeCountsWhileTheCursorMoves) {  // SNAP-077, SNAP-080
    Rig r;
    (void)r.nudge(10, 0);  // cursor 160
    (void)r.d.observe({115, 400, 215, 500});
    (void)r.nudge(0, 0);
    const Observation seen = r.d.observe({115, 400, 215, 500});
    ASSERT_TRUE(seen.grip);
    EXPECT_EQ(seen.grip->after, (Point{45, 10}));
}

TEST(PointerDrag, AResizedWindowTeachesItsGripAtOnce) {  // SNAP-080
    // Windows rescales a window that moves to a monitor with another DPI, so the grip really changes.
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250
    (void)r.d.observe({130, 400, 255, 525});
    (void)r.nudge(0, 0);
    const Observation seen = r.d.observe({130, 400, 255, 525});
    ASSERT_TRUE(seen.grip);
    EXPECT_EQ(seen.grip->after, (Point{120, 10}));
}

TEST(PointerDrag, AHeldAxisFarOffItsTargetIsNotCorrected) {  // SNAP-080
    Rig r;
    (void)r.nudge(-90, 0);  // held at x = 0, cursor x 50
    // A slow app still shows the window 60 px to the right; the cursor stays where it holds the window.
    (void)r.d.observe({60, 400, 160, 500});
    const Observation seen = r.d.observe({60, 400, 160, 500});
    EXPECT_FALSE(seen.cursor);
    EXPECT_FALSE(seen.grip);
    EXPECT_EQ(r.d.cursor(), (Point{50, 410}));
}

TEST(PointerDrag, TheLagLimitIsTwiceTheBreakaway) {  // SNAP-081
    EXPECT_EQ(Rig{}.d.lag_limit(), 48);
    AttractionConfig cfg;
    cfg.pull_in = 0;
    cfg.breakaway = 0;
    EXPECT_EQ(Rig{cfg}.d.lag_limit(), PointerDrag::kMinLagPx);
}

TEST(PointerDrag, AWindowFarBehindTheCursorStopsTheHold) {  // SNAP-081
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250: the window belongs at 200
    // Two reports in a row show the window 70 px behind, more than the lag limit plus the cursor's travel.
    (void)r.d.observe({130, 400, 230, 500});
    EXPECT_FALSE(r.d.lagging());
    (void)r.nudge(10, 0);  // cursor 260
    const Observation seen = r.d.observe({140, 400, 240, 500});
    EXPECT_FALSE(seen.grip);
    EXPECT_FALSE(seen.cursor);
    EXPECT_TRUE(r.d.lagging());
    // From now on the cursor goes where the mouse sends it, even next to the screen edge, and nothing is learned.
    EXPECT_EQ(r.nudge(-205, 0), (Point{55, 410}));
    EXPECT_FALSE(r.d.attraction().held_x());
    (void)r.d.observe({5, 400, 105, 500});
    EXPECT_FALSE(r.d.observe({5, 400, 105, 500}).grip);
    EXPECT_EQ(r.d.grip(), (Point{50, 10}));
}

TEST(PointerDrag, ALaggingDragPutsTheDroppedWindowOnALine) {  // SNAP-082
    Rig r;
    // Nothing held and not lagging, so the window is under the cursor.
    EXPECT_FALSE(r.d.drop({5, 400, 105, 500}, 1000));
    (void)r.nudge(100, 0);
    (void)r.d.observe({130, 400, 230, 500});
    (void)r.nudge(10, 0);
    (void)r.d.observe({140, 400, 240, 500});
    ASSERT_TRUE(r.d.lagging());
    // Dropped 5 px from the left screen edge: put on it. Dropped far from every line: left where it is.
    EXPECT_EQ(r.d.drop({5, 400, 105, 500}, 1000), (Rect{0, 400, 100, 500}));
    EXPECT_FALSE(r.d.drop({300, 400, 400, 500}, 1000));
}

TEST(PointerDrag, AHeldWindowDroppedOffItsLineIsPutOnIt) {  // SNAP-082
    Rig r;
    (void)r.nudge(-90, 0);  // held at x = 0
    EXPECT_EQ(r.d.drop({7, 400, 107, 500}, 1000), (Rect{0, 400, 100, 500}));
    EXPECT_FALSE(r.d.drop({0, 400, 100, 500}, 1000));  // already on the line
}

TEST(PointerDrag, ALateReportDuringAFastMoveIsNotLag) {  // SNAP-081
    Rig r;
    (void)r.d.observe(kFrame);
    // A fast move: each report shows the window where the cursor was 60 px earlier.
    (void)r.nudge(60, 0);  // cursor 210
    (void)r.d.observe(kFrame);
    (void)r.nudge(60, 0);  // cursor 270
    (void)r.d.observe({160, 400, 260, 500});
    EXPECT_FALSE(r.d.lagging());
}

TEST(PointerDrag, OneReportFarOffIsNotLag) {  // SNAP-081
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250
    (void)r.d.observe({130, 400, 230, 500});
    (void)r.d.observe({200, 400, 300, 500});  // the window caught up
    (void)r.d.observe({130, 400, 230, 500});
    EXPECT_FALSE(r.d.lagging());
}

TEST(PointerDrag, ARescaledWindowIsNotLag) {  // SNAP-080, SNAP-081
    Rig r;
    (void)r.nudge(100, 0);  // cursor 250
    (void)r.d.observe({130, 400, 255, 525});
    (void)r.d.observe({130, 400, 255, 525});
    EXPECT_FALSE(r.d.lagging());
}

TEST(PointerDrag, AHeldAxisOnItsTargetChangesNothing) {  // SNAP-078
    Rig r;
    (void)r.nudge(-90, 0);  // held at x = 0, cursor x 50
    EXPECT_FALSE(r.d.observe({0, 400, 100, 500}).cursor);
    const Observation seen = r.d.observe({0, 400, 100, 500});
    EXPECT_FALSE(seen.grip);
    EXPECT_FALSE(seen.cursor);
}

TEST(PointerDrag, AHeldAxisOffItsTargetMovesTheCursorOntoIt) {  // SNAP-078
    Rig r;
    (void)r.nudge(-90, 0);  // held at x = 0, cursor x 50
    // Windows really keeps the window 45 px left of the cursor, so it landed at 5.
    EXPECT_FALSE(r.d.observe({5, 400, 105, 500}).cursor);  // one report could be stale
    const Observation seen = r.d.observe({5, 400, 105, 500});
    ASSERT_TRUE(seen.grip);
    EXPECT_EQ(seen.grip->after, (Point{45, 10}));
    ASSERT_TRUE(seen.cursor);
    EXPECT_EQ(*seen.cursor, (Point{45, 410}));
    EXPECT_EQ(r.d.cursor(), (Point{45, 410}));
    EXPECT_EQ(r.d.window(), (Rect{0, 400, 100, 500}));
    EXPECT_TRUE(r.d.attraction().held_x());
    // The mouse keeps pushing into the edge: the cursor stays where it now puts the window on it.
    EXPECT_EQ(r.nudge(-3, 0), (Point{45, 410}));
}

TEST(PointerDrag, ReportsFromBeforeACorrectionAreIgnored) {  // SNAP-078
    Rig r;
    (void)r.nudge(-90, 0);
    (void)r.d.observe({5, 400, 105, 500});
    ASSERT_TRUE(r.d.observe({5, 400, 105, 500}).cursor);  // cursor now 45
    // Two late reports of the old position would teach a grip of 40: they are ignored until the window lands.
    EXPECT_FALSE(r.d.observe({5, 400, 105, 500}).cursor);
    EXPECT_FALSE(r.d.observe({5, 400, 105, 500}).cursor);
    EXPECT_EQ(r.d.grip(), (Point{45, 10}));
    // The window lands on the edge; a later miss is corrected again.
    (void)r.d.observe({0, 400, 100, 500});
    (void)r.d.observe({0, 400, 100, 500});
    (void)r.d.observe({2, 400, 102, 500});
    const Observation seen = r.d.observe({2, 400, 102, 500});
    ASSERT_TRUE(seen.cursor);
    EXPECT_EQ(*seen.cursor, (Point{43, 410}));
}

namespace {
/// Returns two windows with a slot between them exactly as wide as the dragged window: A ends at x = 100 and B starts at
/// x = 200 (the snap trap, SNAP-044).
std::vector<Rect> slot() { return {{0, 300, 100, 600}, {200, 300, 300, 600}}; }

/// Pushes the mouse `steps` times by `dx` and returns the window's left edge after each push.
std::vector<int> push_x(PointerDrag& d, Point& cursor, std::uint64_t& t, int dx, int steps) {
    std::vector<int> lefts;
    for (int i = 0; i < steps; ++i) {
        t += 16;
        cursor = d.move({cursor.x + dx, cursor.y}, t);
        lefts.push_back(d.window().l);
    }
    return lefts;
}
}  // namespace

TEST(PointerDrag, AWindowThatFitsASlotCanBeDraggedOut) {  // SNAP-044, SNAP-045
    for (const auto& [dx, pull_in] :
         {std::pair{1, 16}, std::pair{-1, 16}, std::pair{1, 0}, std::pair{-1, 0}}) {
        AttractionConfig cfg;
        cfg.pull_in = pull_in;
        PointerDrag d(Attraction(cfg, slot(), kWork, {}), kFrame, kGrab);
        Point cursor = kGrab;
        std::uint64_t t = 0;
        const std::vector<int> lefts = push_x(d, cursor, t, dx, 120);
        // The window never moves against the mouse, and it ends well outside the slot.
        for (std::size_t i = 1; i < lefts.size(); ++i) {
            if (dx > 0)
                EXPECT_GE(lefts[i], lefts[i - 1]) << "step " << i;
            else
                EXPECT_LE(lefts[i], lefts[i - 1]) << "step " << i;
        }
        EXPECT_GT(std::abs(lefts.back() - kFrame.l), 40) << "dx " << dx << " pull-in " << pull_in;
    }
}

TEST(PointerDrag, AWindowSlightlyNarrowerThanASlotCanBeDraggedOut) {  // SNAP-044
    const Rect narrow{100, 400, 190, 500};                            // a 10 px gap to B
    PointerDrag d(Attraction({}, slot(), kWork, {}), narrow, kGrab);
    Point cursor = kGrab;
    std::uint64_t t = 0;
    const std::vector<int> lefts = push_x(d, cursor, t, 1, 120);
    for (std::size_t i = 1; i < lefts.size(); ++i)
        EXPECT_GE(lefts[i], lefts[i - 1]) << "step " << i;
    EXPECT_GT(lefts.back(), 160);
}

TEST(PointerDrag, AResizeMovesOnlyTheGrabbedEdgeAndLearnsItsGrip) {  // SNAP-090, SNAP-091
    AttractionConfig cfg;
    cfg.edges = {false, false, true, false};  // only the right edge follows the cursor
    // The cursor at (190, 450) holds the right edge at 200, 10 px left of it.
    PointerDrag d(Attraction(cfg, std::vector<Rect>{}, kWork, {}), kFrame, {190, 450});
    EXPECT_EQ(d.grip(), (Point{-10, 50}));
    EXPECT_EQ(d.move({240, 470}, 100), (Point{240, 470}));
    EXPECT_EQ(d.window(), (Rect{100, 400, 250, 500}));  // wider, nothing else moved
    // Windows really keeps the right edge 12 px right of the cursor: two reports teach that grip.
    (void)d.observe({100, 400, 252, 500});
    (void)d.observe({100, 400, 252, 500});
    EXPECT_EQ(d.grip().x, -12);
    // Pulled to the screen edge at 1000: the cursor goes where Windows puts the edge on the line.
    EXPECT_EQ(d.move({980, 470}, 200).x, 988);
    EXPECT_EQ(d.window().r, 1000);
}
