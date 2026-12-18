// GoogleTest cases for Attraction and screen_side_targets (SNAP rules without the OS).
#include <gtest/gtest.h>

#include <algorithm>
#include <utility>

#include "core/attraction.hpp"

using namespace mb;

namespace {

const Rect kWork{0, 0, 1000, 800};

/// A 100x100 window with its top-left at (l, t).
Rect box(int l, int t) { return {l, t, l + 100, t + 100}; }

/// An Attraction on kWork plus a clock that advances 100 ms per step, so steps never count as fast.
struct Rig {
    Attraction a;
    std::uint64_t t{0};
    explicit Rig(const std::vector<Rect>& others = {}, const AttractionConfig& cfg = {},
                 const SideTargets& sides = {})
        : a(cfg, others, kWork, sides) {}
    Rect step(const Rect& free) {
        t += 100;
        return a.update(free, t);
    }
};

/// Config with only the given switches on.
AttractionConfig only(bool screen, bool windows) {
    AttractionConfig c;
    c.screen_edges = screen;
    c.windows = windows;
    return c;
}

/// A window at x 300..500, y 300..500.
const Rect kW{300, 300, 500, 500};

}  // namespace

TEST(Attraction,
     PullsAnEdgeWithinThePullInDistanceOntoTheScreenEdge) {  // SNAP-010, SNAP-030, SNAP-040
    Rig r;
    EXPECT_EQ(r.step(box(10, 400)), (Rect{0, 400, 100, 500}));
    EXPECT_TRUE(r.a.held());
    EXPECT_EQ(r.a.snaps(), 1u);
    Rig right;
    EXPECT_EQ(right.step(box(890, 400)), (Rect{900, 400, 1000, 500}));
}

TEST(Attraction, PullInDistanceIsInclusive) {  // SNAP-010
    Rig in;
    EXPECT_EQ(in.step(box(16, 400)), box(0, 400));
    Rig out;
    EXPECT_EQ(out.step(box(17, 400)), box(17, 400));
    EXPECT_FALSE(out.a.held());
}

TEST(Attraction, SnapsTopAndBottomToTheWorkArea) {  // SNAP-030
    Rig top;
    EXPECT_EQ(top.step(box(400, 12)), box(400, 0));
    Rig bottom;
    EXPECT_EQ(bottom.step(box(400, 690)), box(400, 700));
}

TEST(Attraction, TheSizeNeverChanges) {
    Rig r;
    const Rect out = r.step({10, 12, 410, 312});
    EXPECT_EQ(out.width(), 400);
    EXPECT_EQ(out.height(), 300);
}

TEST(Attraction, ZeroDistanceHoldsWithoutMoving) {
    Rig r;
    EXPECT_EQ(r.step(box(0, 400)), box(0, 400));
    EXPECT_TRUE(r.a.held());
}

TEST(Attraction, ANegativePullInDistanceIsTreatedAsZero) {
    AttractionConfig c;
    c.pull_in = -5;
    Rig on(/*others=*/{}, c);
    EXPECT_EQ(on.step(box(0, 400)), box(0, 400));
    EXPECT_TRUE(on.a.held());
    Rig off(/*others=*/{}, c);
    EXPECT_EQ(off.step(box(1, 400)), box(1, 400));
    EXPECT_FALSE(off.a.held());
}

TEST(Attraction, AFastMoveDoesNotStartASnap) {  // SNAP-012, SNAP-040
    Attraction a({}, std::vector<Rect>{}, kWork, {});
    (void)a.update(box(500, 400), 0);
    const Rect out = a.update(box(10, 400), 10);  // 49 000 px/s
    EXPECT_EQ(out, box(10, 400));
    EXPECT_FALSE(a.held());
    EXPECT_GT(a.speed(), 600.0);
}

TEST(Attraction, TheSnappingSpeedIsInclusive) {  // SNAP-012
    Attraction at({}, std::vector<Rect>{}, kWork, {});
    (void)at.update(box(40, 400), 0);
    EXPECT_EQ(at.update(box(10, 400), 50), box(0, 400));  // exactly 600 px/s
    Attraction over({}, std::vector<Rect>{}, kWork, {});
    (void)over.update(box(41, 400), 0);
    EXPECT_EQ(over.update(box(10, 400), 50), box(10, 400));  // 620 px/s
}

TEST(Attraction, TheSpeedLimitScalesWithTheConfig) {  // SNAP-012
    AttractionConfig c;
    c.max_speed = 1000.0;
    Attraction a(c, std::vector<Rect>{}, kWork, {});
    (void)a.update(box(50, 400), 0);
    EXPECT_EQ(a.update(box(10, 400), 50), box(0, 400));  // 800 px/s is within 1000
}

TEST(Attraction, ASpeedLimitDoesNotReleaseAHeldEdge) {  // SNAP-014
    Rig r;
    EXPECT_EQ(r.step(box(10, 400)), box(0, 400));
    const Rect out = r.a.update(box(5, 450), r.t + 10);  // 5 000 px/s
    EXPECT_EQ(out, box(0, 450));
    EXPECT_TRUE(r.a.held());
}

TEST(Attraction, TheSpeedIsZeroAtTheStartAndMeasuredOverTheLast80Ms) {  // SNAP-013
    Attraction a({}, std::vector<Rect>{}, kWork, {});
    EXPECT_EQ(a.speed(), 0.0);
    (void)a.update(box(500, 400), 1000);
    EXPECT_EQ(a.speed(), 0.0);  // a single position
    (void)a.update(box(510, 400), 1010);
    EXPECT_DOUBLE_EQ(a.speed(), 1000.0);
    (void)a.update(box(520, 430), 1020);  // from (500,400) over 20 ms: hypot(20,30) / 0.02
    EXPECT_NEAR(a.speed(), 1802.775, 0.01);
}

TEST(Attraction, WithFewerThanTwoPositionsTheLastSpeedIsKept) {  // SNAP-013
    Attraction a({}, std::vector<Rect>{}, kWork, {});
    (void)a.update(box(500, 400), 1000);
    (void)a.update(box(510, 400), 1010);
    EXPECT_DOUBLE_EQ(a.speed(), 1000.0);
    (void)a.update(box(512, 400), 1500);  // the earlier positions are older than 80 ms
    EXPECT_DOUBLE_EQ(a.speed(), 1000.0);
    (void)a.update(box(512, 400), 1500);  // same millisecond: no time has passed
    EXPECT_DOUBLE_EQ(a.speed(), 1000.0);
}

TEST(Attraction, AHeldEdgeSlidesAlongTheLine) {  // SNAP-022
    Rig r;
    EXPECT_EQ(r.step(box(10, 100)), box(0, 100));
    EXPECT_EQ(r.step(box(5, 200)), box(0, 200));
    EXPECT_EQ(r.step(box(8, 300)), box(0, 300));
}

TEST(Attraction, BreakawayReleasesPastTheBreakawayDistanceAndJumpsBack) {  // SNAP-041
    Rig r;
    EXPECT_EQ(r.step(box(10, 400)), box(0, 400));
    EXPECT_EQ(r.step(box(-24, 400)), box(0, 400));    // exactly 24 away: still held
    EXPECT_EQ(r.step(box(-25, 400)), box(-25, 400));  // the window is back under the mouse
    EXPECT_FALSE(r.a.held());
    const auto events = r.a.take_events();
    ASSERT_EQ(events.size(), 2u);
    EXPECT_FALSE(events[1].engaged);
    EXPECT_EQ(events[1].edge, Edge::Left);
    EXPECT_EQ(events[1].line, 0);
    EXPECT_EQ(events[1].reason, ReleaseReason::Breakaway);
}

TEST(Attraction, ABreakawayBelowThePullInDistanceUsesThePullInDistance) {  // SNAP-043
    AttractionConfig c;
    c.breakaway = 5;
    Rig r({}, c);
    EXPECT_EQ(r.step(box(10, 400)), box(0, 400));
    EXPECT_EQ(r.step(box(-16, 400)), box(0, 400));  // 16 is the pull-in distance
    EXPECT_EQ(r.step(box(-17, 400)), box(-17, 400));
}

TEST(Attraction, AReleasedEdgeCanBeHeldAgainAfterLeavingTheZone) {  // SNAP-042
    Rig r;
    (void)r.step(box(10, 400));
    EXPECT_EQ(r.step(box(-30, 400)), box(-30, 400));  // breakaway
    EXPECT_EQ(r.step(box(-30, 400)),
              box(-30, 400));  // a later position out of the zone unblocks the line
    EXPECT_EQ(r.step(box(12, 400)), box(0, 400));
    EXPECT_EQ(r.a.snaps(), 2u);
}

TEST(Attraction, AReleasedLineStaysBlockedWhenTheNextPositionIsBackInTheZone) {  // SNAP-042
    Rig r;
    (void)r.step(box(10, 400));
    EXPECT_EQ(r.step(box(-30, 400)), box(-30, 400));  // breakaway
    EXPECT_EQ(r.step(box(5, 400)), box(5, 400));      // straight back into the zone: still blocked
    EXPECT_EQ(r.a.snaps(), 1u);
}

TEST(Attraction, NothingIsHeldOnAnAxisInTheUpdateThatReleasedIt) {  // SNAP-042
    // Two right edges 30 px apart. Breaking away from the first lands within the pull-in distance of the second
    // while the top snaps to the work area in the same update, which makes the x axis resolve twice.
    Rig r({{400, 0, 500, 600}, {430, 0, 530, 600}});
    EXPECT_EQ(r.step(box(490, 20)), box(500, 20));  // left held on 500
    EXPECT_EQ(r.step(box(525, 10)),
              box(525, 0));  // left released, top held on 0, left not held on 530
    EXPECT_FALSE(r.a.held_x());
    EXPECT_TRUE(r.a.held_y());
}

TEST(Attraction, AReleasedAxisCanHoldANewLineInALaterUpdate) {  // SNAP-042
    Rig r({{400, 0, 500, 600}, {430, 0, 530, 600}});
    (void)r.step(box(490, 20));
    (void)r.step(box(525, 10));
    EXPECT_EQ(r.step(box(526, 10)),
              box(530, 0));  // 530 was never released, so the next update may hold it
}

TEST(Attraction, ASlideOffTheEndOfAWindowReleasesAndBlocksTheLineUntilFarAway) {
    // SNAP-035, SNAP-042
    Rig r({kW}, only(false, true));
    EXPECT_EQ(r.step(box(505, 320)), box(500, 320));  // left edge on the right side of kW
    EXPECT_EQ(r.step(box(505, 330)), box(500, 330));  // sliding along the line
    // Slide until the vertical gap to kW exceeds the pull-in distance. On the way the top edge crosses kW's bottom
    // and stops on it (SNAP-045).
    EXPECT_EQ(r.step(box(505, 530)), box(505, 500));
    auto events = r.a.take_events();
    EXPECT_TRUE(std::ranges::any_of(events, [](const AttractionEvent& e) {
        return !e.engaged && e.edge == Edge::Left && e.reason == ReleaseReason::TargetGone;
    }));
    // Back in range with the edge still near the line: the line stays blocked.
    const Rect again = r.step(box(505, 510));
    EXPECT_EQ(again.l, 505);
    // Farther than the pull-in distance clears the block.
    EXPECT_EQ(r.step(box(520, 510)).l, 520);
    EXPECT_EQ(r.step(box(505, 510)).l, 500);
}

TEST(Attraction, ACornerHoldsTwoAxesAndEachReleasesOnItsOwn) {  // SNAP-021
    Rig r;
    EXPECT_EQ(r.step(box(10, 12)), box(0, 0));
    EXPECT_EQ(r.a.snaps(), 2u);
    EXPECT_EQ(r.step(box(10, -30)), box(0, -30));  // only y breaks away
    EXPECT_TRUE(r.a.held());
    EXPECT_EQ(r.step(box(-30, -30)), box(-30, -30));
    EXPECT_FALSE(r.a.held());
}

TEST(Attraction, EdgeToEdgeLeftOfAWindow) {  // SNAP-033
    Rig r({kW}, only(false, true));
    EXPECT_EQ(r.step(box(205, 350)), box(200, 350));
    const auto events = r.a.take_events();
    ASSERT_EQ(events.size(), 1u);
    EXPECT_EQ(events[0].edge, Edge::Right);
    EXPECT_EQ(events[0].line, 300);
    EXPECT_EQ(events[0].kind, TargetKind::EdgeToEdge);
}

TEST(Attraction, EdgeToEdgeRightOfAboveAndBelowAWindow) {  // SNAP-033
    Rig right({kW}, only(false, true));
    EXPECT_EQ(right.step(box(505, 350)), box(500, 350));
    Rig above({kW}, only(false, true));
    EXPECT_EQ(above.step(box(350, 195)), box(350, 200));
    Rig below({kW}, only(false, true));
    EXPECT_EQ(below.step(box(350, 505)), box(350, 500));
}

TEST(Attraction, EdgeToEdgeNeedsOverlapOrBeingWithinPullInOfOverlapping) {  // SNAP-033
    Rig near({kW}, only(false, true));
    // 10 px below kW: within pull-in of overlapping, so its right side is a target for the left edge.
    EXPECT_EQ(near.step(box(505, 510)), box(500, 500));
    Rig far({kW}, only(false, true));
    EXPECT_EQ(far.step(box(505, 530)), box(505, 530));  // 30 px below: no target at all
    EXPECT_FALSE(far.a.held());
}

TEST(Attraction, AlignedNeedsStackedWindows) {  // SNAP-034
    Rig stacked({kW}, only(false, true));
    EXPECT_EQ(stacked.step(box(305, 510)), box(300, 500));
    const auto events = stacked.a.take_events();
    ASSERT_FALSE(events.empty());
    EXPECT_EQ(events[0].edge, Edge::Left);
    EXPECT_EQ(events[0].kind, TargetKind::Aligned);
    Rig apart({kW}, only(false, true));
    EXPECT_EQ(apart.step(box(305, 530)), box(305, 530));
    Rig right({kW}, only(false, true));
    EXPECT_EQ(right.step(box(405, 510)), box(400, 500));  // right to right: 505 -> 500
}

TEST(Attraction, OverlappingWindowsHaveNoInnerTargets) {  // SNAP-036
    Rig r({kW}, only(false, true));
    EXPECT_EQ(r.step(box(305, 350)), box(305, 350));
    EXPECT_FALSE(r.a.held());
    EXPECT_EQ(r.step(box(395, 350)), box(395, 350));  // right 495 against kW.r 500 as well
    EXPECT_FALSE(r.a.held());
}

TEST(Attraction, SlidingOffTheEndOfAnAlignedTargetReleases) {  // SNAP-035
    Rig r({kW}, only(false, true));
    EXPECT_EQ(r.step(box(305, 510)), box(300, 500));
    EXPECT_EQ(r.step(box(305, 560)), box(305, 560));  // the gap grew to 60
    const auto events = r.a.take_events();
    const bool gone = std::ranges::any_of(events, [](const auto& e) {
        return !e.engaged && e.edge == Edge::Left && e.reason == ReleaseReason::TargetGone;
    });
    EXPECT_TRUE(gone);
}

TEST(Attraction, AWindowWinsATieAgainstAScreenEdge) {  // SNAP-037
    const Rect w{-90, 100, 10, 300};  // its right side is at x = 10, the screen edge at x = 0
    Rig r({w}, AttractionConfig{});
    EXPECT_EQ(r.step(box(5, 150)), box(10, 150));
    const auto events = r.a.take_events();
    ASSERT_FALSE(events.empty());
    EXPECT_EQ(events[0].kind, TargetKind::EdgeToEdge);
}

TEST(Attraction, TheNearestTargetWins) {  // SNAP-037
    const Rect w{-90, 100, 10, 300};
    Rig screen({w}, AttractionConfig{});
    EXPECT_EQ(screen.step(box(4, 150)), box(0, 150));  // the screen edge is 4 away, the window 6
    const Rect w3{-90, 350, 14, 500};
    Rig windows({w, w3}, only(false, true));
    EXPECT_EQ(windows.step(box(8, 280)), box(10, 280));
}

TEST(Attraction, ASideOnAnotherMonitorIsNotATarget) {  // SNAP-031
    const Rect primary{0, 0, 1920, 1080};
    const std::vector<Rect> all{primary, {1920, 0, 3840, 1080}};
    const SideTargets s = screen_side_targets(primary, all);
    EXPECT_TRUE(s.left);
    EXPECT_TRUE(s.top);
    EXPECT_FALSE(s.right);
    EXPECT_TRUE(s.bottom);
    EXPECT_FALSE(s.allows(Edge::Right));
    EXPECT_TRUE(s.allows(Edge::Left));
    EXPECT_TRUE(s.allows(Edge::Top));
    EXPECT_TRUE(s.allows(Edge::Bottom));
}

TEST(Attraction, EverySideCanTouchAnotherMonitor) {  // SNAP-031
    const Rect work{1000, 1000, 2000, 2000};
    const std::vector<Rect> all{work,
                                {0, 1000, 1000, 2000},
                                {2000, 1000, 3000, 2000},
                                {1000, 0, 2000, 1000},
                                {1000, 2000, 2000, 3000}};
    const SideTargets s = screen_side_targets(work, all);
    EXPECT_FALSE(s.left);
    EXPECT_FALSE(s.right);
    EXPECT_FALSE(s.top);
    EXPECT_FALSE(s.bottom);
}

TEST(Attraction, ASideIsATargetWhenTheOtherMonitorOnlyTouchesAtACornerOrIsOffset) {  // SNAP-031
    const Rect primary{0, 0, 1920, 1080};
    const std::vector<Rect> all{primary, {1920, 1080, 3840, 2160}, {2500, 0, 3000, 1080}};
    const SideTargets s = screen_side_targets(primary, all);
    EXPECT_TRUE(s.left);
    EXPECT_TRUE(s.top);
    EXPECT_TRUE(s.right);
    EXPECT_TRUE(s.bottom);
    const SideTargets alone = screen_side_targets(primary, std::vector<Rect>{primary});
    EXPECT_TRUE(alone.right);
}

TEST(Attraction, AnUntargetedSideDoesNotHold) {  // SNAP-031
    SideTargets sides;
    sides.right = false;
    Rig r({}, AttractionConfig{}, sides);
    EXPECT_EQ(r.step(box(895, 400)), box(895, 400));
    EXPECT_FALSE(r.a.held());
    EXPECT_EQ(r.step(box(10, 400)), box(0, 400));
}

TEST(Attraction, ScreenEdgesOffRemovesTheScreenTargets) {  // SNAP-030
    Rig r({}, only(false, true));
    EXPECT_EQ(r.step(box(10, 400)), box(10, 400));
    EXPECT_FALSE(r.a.held());
}

TEST(Attraction, WindowsOffRemovesTheWindowTargets) {  // SNAP-032
    Rig r({kW}, only(true, false));
    EXPECT_EQ(r.step(box(205, 350)), box(205, 350));
    EXPECT_FALSE(r.a.held());
    EXPECT_EQ(r.step(box(10, 350)), box(0, 350));
}

TEST(Attraction, EventsCarryEdgeLineKindAndSpeedAndAreCleared) {  // SNAP-060
    Rig r;
    (void)r.step(box(10, 400));
    const auto events = r.a.take_events();
    ASSERT_EQ(events.size(), 1u);
    EXPECT_TRUE(events[0].engaged);
    EXPECT_EQ(events[0].edge, Edge::Left);
    EXPECT_EQ(events[0].line, 0);
    EXPECT_EQ(events[0].kind, TargetKind::Screen);
    EXPECT_EQ(events[0].speed, 0.0);
    EXPECT_TRUE(r.a.take_events().empty());
}

TEST(Attraction, CurrentIsTheLastReturnedPosition) {
    Rig r;
    EXPECT_EQ(r.a.current(), Rect{});
    const Rect out = r.step(box(10, 400));
    EXPECT_EQ(r.a.current(), out);
}

TEST(Attraction, OnlyOneEdgePerAxisIsHeldAndItStaysUntilReleased) {  // SNAP-021, SNAP-040
    const Rect w{109, 300, 209, 500};
    Rig r({w}, AttractionConfig{});
    EXPECT_EQ(r.step(box(4, 350)),
              box(0, 350));  // left to the screen edge (4) beats right to w.l (5)
    EXPECT_EQ(r.a.snaps(), 1u);
    EXPECT_EQ(r.step(box(6, 350)),
              box(0, 350));  // right edge is now 3 from w.l, but left stays held
    EXPECT_EQ(r.a.snaps(), 1u);
}

TEST(AttractionTarget, EdgesAreFullyVisibleWithNothingAbove) {  // SNAP-038
    const TargetWindow t = make_target(kW, {});
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Left)], (std::vector<Span>{{300, 500}}));
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Top)], (std::vector<Span>{{300, 500}}));
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Right)], (std::vector<Span>{{300, 500}}));
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Bottom)], (std::vector<Span>{{300, 500}}));
}

TEST(AttractionTarget, AWindowAboveCutsTheEdgesItCovers) {  // SNAP-038
    // Covers the middle of the right edge (column 499) and nothing else.
    const std::vector<Rect> above{{450, 350, 700, 400}};
    const TargetWindow t = make_target(kW, above);
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Right)],
              (std::vector<Span>{{300, 350}, {400, 500}}));
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Left)], (std::vector<Span>{{300, 500}}));
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Top)], (std::vector<Span>{{300, 500}}));
}

TEST(AttractionTarget, AWindowThatOnlyTouchesTheEdgeDoesNotCoverIt) {  // SNAP-038
    // Starts at x 500, the first column right of the window: the right edge (column 499) stays visible.
    const std::vector<Rect> above{{500, 300, 700, 500}};
    const TargetWindow t = make_target(kW, above);
    EXPECT_EQ(t.visible[static_cast<int>(Edge::Right)], (std::vector<Span>{{300, 500}}));
}

TEST(AttractionTarget, AFullyCoveredWindowHasNoVisibleEdges) {  // SNAP-038
    const std::vector<Rect> above{{0, 0, 1000, 800}};
    const TargetWindow t = make_target(kW, above);
    for (const auto& spans : t.visible) EXPECT_TRUE(spans.empty());
}

TEST(Attraction, AHiddenWindowDoesNotAttract) {  // SNAP-038
    const std::vector<Rect> cover{{200, 200, 700, 700}};
    Attraction a(only(false, true), {make_target(kW, cover)}, kWork, {});
    // The left edge is 10 px right of the hidden window's right edge.
    EXPECT_EQ(a.update(box(510, 350), 100), box(510, 350));
    EXPECT_FALSE(a.held());
}

TEST(Attraction, OnlyTheVisiblePartOfAnEdgeAttracts) {  // SNAP-038
    // The window's right edge is covered from y 300 to 450; only 450..500 shows.
    const std::vector<Rect> cover{{400, 280, 600, 450}};
    Attraction high(only(false, true), {make_target(kW, cover)}, kWork, {});
    // Next to the covered part (y 300..400, 16 px pull-in reaches 416): no snap.
    EXPECT_EQ(high.update(box(510, 300), 100), box(510, 300));
    EXPECT_FALSE(high.held());
    Attraction low(only(false, true), {make_target(kW, cover)}, kWork, {});
    // Next to the visible part (y 420..520): snaps.
    EXPECT_EQ(low.update(box(510, 420), 100), box(500, 420));
    EXPECT_TRUE(low.held());
}

TEST(Attraction, AlignedNeedsTheFacingEdgeVisible) {  // SNAP-034, SNAP-038
    // Dragged window stacked below kW, its left edge 5 px off kW's left edge.
    const Rect free{305, 500, 405, 600};
    Attraction visible(only(false, true), {make_target(kW, {})}, kWork, {});
    EXPECT_EQ(visible.update(free, 100).l, 300);
    // Cover kW's bottom edge: no longer stacked against anything visible.
    const std::vector<Rect> cover{{250, 450, 550, 520}};
    Attraction hidden(only(false, true), {make_target(kW, cover)}, kWork, {});
    EXPECT_EQ(hidden.update(free, 100).l, 305);
}

namespace {
/// A ends at x = 100 and B starts at x = 200 + gap: the slot between them is a 100 px window plus the gap.
std::vector<Rect> slot(int gap) { return {{0, 300, 100, 600}, {200 + gap, 300, 300 + gap, 600}}; }
}  // namespace

TEST(Attraction, ABreakawayNeverHoldsALineBackAgainstIt) {  // SNAP-044
    // Without the pointer hold the window jumps to the free position on release. It must not jump back either.
    Rig r(slot(0));
    int last = 100;
    for (int l = 101; l <= 300; ++l) {
        const Rect out = r.step(box(l, 400));
        EXPECT_GE(out.l, last) << "free left " << l;
        last = out.l;
    }
    EXPECT_EQ(last, 300);
}

TEST(Attraction, ALineAheadMayHoldRightAfterABreakaway) {  // SNAP-044
    Rig r(slot(40));
    (void)r.step(box(101, 400));              // held on A at 100
    EXPECT_EQ(r.step(box(125, 400)).l, 125);  // broke away
    EXPECT_EQ(r.step(box(126, 400)),
              box(140, 400));  // B at 240 is 14 px ahead: the right edge holds it
    EXPECT_TRUE(r.a.held_x());
}

TEST(Attraction, TheBreakawayGuardEndsAfterThePullInDistance) {  // SNAP-044
    Rig r(slot(80));
    (void)r.step(box(101, 400));  // held on A at 100
    (void)r.step(box(125, 400));  // broke away to the right
    (void)r.step(box(126, 400));  // the guard starts at 126
    (void)r.step(
        box(143, 400));  // 17 px on: the guard ends, and A (43 px away) is no longer blocked
    EXPECT_EQ(r.step(box(110, 400)).l, 100);  // coming back, A holds again
}

TEST(Attraction, TheGuardWorksOnEachAxis) {  // SNAP-021, SNAP-044
    Rig r({{300, 0, 600, 100},
           {300, 200, 600, 300}});  // a 100 px tall slot between y = 100 and y = 200
    int last = 100;
    for (int t = 101; t <= 300; ++t) {
        const Rect out = r.step(box(400, t));
        EXPECT_GE(out.t, last) << "free top " << t;
        last = out.t;
    }
}

TEST(Attraction, AtPullInZeroAnEdgeStopsWhereItReachesALine) {  // SNAP-010, SNAP-045
    AttractionConfig cfg;
    cfg.pull_in = 0;
    Rig r({}, cfg);
    EXPECT_EQ(r.step(box(880, 400)).r, 980);          // 20 px from the screen edge: nothing happens
    EXPECT_EQ(r.step(box(898, 400)).r, 998);          // 2 px short: still free, no pull
    EXPECT_EQ(r.step(box(905, 400)), box(900, 400));  // crossed the screen edge: stops on it
    EXPECT_TRUE(r.a.held_x());
    EXPECT_EQ(r.step(box(924, 400)).r, 1000);  // held until the breakaway distance
    EXPECT_EQ(r.step(box(925, 400)).r, 1025);  // 25 px past: free
}

TEST(Attraction, AnEdgeThatReachesALineExactlyStops) {  // SNAP-045
    AttractionConfig cfg;
    cfg.pull_in = 0;
    Rig r({}, cfg);
    (void)r.step(box(890, 400));
    (void)r.step(box(900, 400));  // the right edge lands on 1000
    EXPECT_TRUE(r.a.held_x());
}

TEST(Attraction, ACrossingFartherThanThePullInDistanceStops) {  // SNAP-045
    Rig r;
    (void)r.step(box(860, 400));                      // 40 px from the screen edge
    EXPECT_EQ(r.step(box(930, 400)), box(900, 400));  // one step jumps 30 px past it: stops on it
}

TEST(Attraction, LeavingALineIsNotReachingIt) {  // SNAP-045, SNAP-092
    AttractionConfig cfg;
    cfg.pull_in = 0;
    Rig r({kW}, cfg);
    // The left edge starts on kW's right side, and that line is blocked as at the start of a resize.
    r.a.block_start(box(500, 320));
    EXPECT_EQ(r.step(box(500, 320)).l, 500);  // on the line, blocked
    EXPECT_EQ(r.step(box(501, 320)).l, 501);  // leaves it: not a crossing
    EXPECT_EQ(r.step(box(510, 320)).l, 510);
    EXPECT_FALSE(r.a.held());
}

TEST(Attraction, AFastCrossingPassesTheLine) {  // SNAP-012, SNAP-045
    Attraction a({}, std::vector<Rect>{}, kWork, {});
    (void)a.update(box(800, 400), 0);
    (void)a.update(box(850, 400), 20);  // 2500 px/s
    EXPECT_EQ(a.update(box(930, 400), 40), box(930, 400));
    EXPECT_FALSE(a.held());
}
