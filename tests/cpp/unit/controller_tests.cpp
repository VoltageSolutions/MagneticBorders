// GoogleTest cases for DragController using fake ports.
#include <gtest/gtest.h>

#include <algorithm>
#include <map>
#include <set>
#include <utility>

#include "app/drag_controller.hpp"

using namespace mb;

namespace {

/// Inventory returning a canned Snapshot and settable frames.
struct FakeInventory : WindowInventory {
    Snapshot snap;
    std::map<WindowId, Rect> frames;
    std::vector<std::pair<WindowId, std::optional<Rect>>> results;
    Snapshot snapshot(WindowId) override { return snap; }
    void report_move_result(WindowId id, const std::optional<Rect>& held) override {
        results.emplace_back(id, held);
    }
    std::optional<Rect> frame_of(WindowId id) override {
        const auto it = frames.find(id);
        return it == frames.end() ? std::nullopt : std::optional{it->second};
    }
};

/// Manually advanced clock.
struct FakeClock : Clock {
    std::uint64_t t{1000};
    std::uint64_t now_ms() override { return t; }
};

/// Mover that records batches and echoes requested frames.
struct FakeMover : WindowMover {
    std::vector<std::vector<Move>> batches;
    std::map<WindowId, Rect> force;  // optional override of the applied frame
    FakeClock* clock{nullptr};       // advanced by `cost` milliseconds per batch when set
    std::uint64_t cost{0};
    std::vector<bool> live;  // parallel to `batches`: whether the batch came through apply_live
    std::set<WindowId> busy_ids;  // windows reported busy (RESIZE-049)
    std::vector<Move> apply(std::span<const Move> moves) override {
        batches.emplace_back(moves.begin(), moves.end());
        live.push_back(false);
        if (clock != nullptr) clock->t += cost;
        std::vector<Move> out(moves.begin(), moves.end());
        for (auto& m : out)
            if (const auto it = force.find(m.id); it != force.end()) m.frame = it->second;
        return out;
    }
    std::vector<Move> apply_live(std::span<const Move> moves) override {
        auto out = apply(moves);
        live.back() = true;
        return out;
    }
    bool busy(WindowId id) override { return busy_ids.contains(id); }
};

/// Timer that records armed kinds without firing.
struct FakeTimer : Timer {
    std::map<TimerKind, unsigned> armed;
    void arm(TimerKind k, unsigned ms) override { armed[k] = ms; }
    void cancel_all() override { armed.clear(); }
    [[nodiscard]] bool is_armed(TimerKind k) const { return armed.contains(k); }
};

/// Log that discards output.
struct NullLog : Log {
    void info(std::string_view) override {}
    void debug(std::string_view) override {}
};

/// Test fixture: two side-by-side windows and a controller wired to the fakes.
struct Fixture : ::testing::Test {
    FakeInventory inv;
    FakeMover mover;
    FakeClock clock;
    FakeTimer timer;
    NullLog log;
    DragController ctl{inv, mover, clock, timer, log};

    Fixture() {
        inv.snap.work_area = {0, 0, 3440, 1440};
        inv.snap.dpi_scale = 1.0;
        inv.snap.windows = {{1, {0, 0, 1720, 1440}, 1, 1}, {2, {1720, 0, 3440, 1440}, 1, 1}};
        inv.frames[1] = inv.snap.windows[0].frame;
    }
    void drag_a_to(int right) {
        inv.frames[1] = {0, 0, right, 1440};
        ctl.on_location_change(1);
    }
};

}  // namespace

TEST_F(Fixture, ResizeAppliesNeighbourInOneBatch) {
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{1820, 0, 3440, 1440}));
}

TEST_F(Fixture, MoveIsIgnoredWithAttractionOff) {  // SNAP-001
    ctl.set_attraction_active(false);
    ctl.on_move_size_start(1);
    inv.frames[1] = {50, 50, 1770, 1490};
    ctl.on_location_change(1);
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, IneligibleDraggedWindowIsIgnored) {
    inv.snap.windows.erase(inv.snap.windows.begin());
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, ScreenEdgeResizeIsIgnored) {
    inv.snap.windows = {{1, {0, 0, 1720, 1440}, 1, 1}};
    ctl.on_move_size_start(1);
    inv.frames[1] = {0, 0, 3440, 1440};
    ctl.on_location_change(1);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, ThrottleSkipsAndEndAppliesLatest) {
    ctl.on_move_size_start(1);
    drag_a_to(1800);
    clock.t += 3;
    drag_a_to(1850);
    EXPECT_EQ(mover.batches.size(), 1u);
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame.l, 1850);
}

TEST_F(Fixture, ThrottleWindowStartsWhenTheBatchStarts) {  // RESIZE-040
    mover.clock = &clock;
    mover.cost = 6;
    ctl.on_move_size_start(1);
    drag_a_to(1800);
    EXPECT_EQ(clock.t, 1006u);
    clock.t = 1009;
    drag_a_to(1810);
    EXPECT_EQ(mover.batches.size(), 2u);  // 9 ms after the first batch started
}

TEST_F(Fixture, CornerDragKeepsTheEdgeThatHasASeam) {  // RESIZE-027, RESIZE-028
    inv.snap.windows[1].frame = {1720, 0, 3440, 1000};
    ctl.on_move_size_start(1);
    inv.frames[1] = {0, 0, 1820, 1340};
    ctl.on_location_change(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{1820, 0, 3440, 1000}));
}

TEST_F(Fixture, EndReplansWhenTheBatchTeachesAMinimum) {  // RESIZE-037, RESIZE-045
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    mover.force[2] = {1760, 0, 3440, 1440};  // the app keeps 1680 px
    ctl.on_move_size_end(1);
    const auto& last = mover.batches.back();
    const auto dragged = std::ranges::find(last, WindowId{1}, &Move::id);
    ASSERT_NE(dragged, last.end());
    EXPECT_EQ(dragged->frame, (Rect{0, 0, 1760, 1440}));
}

TEST_F(Fixture, SnapBackWhenNeighbourHitsMinimum) {
    inv.snap.windows[1].min_w = 1600;
    ctl.on_move_size_start(1);
    drag_a_to(2020);
    ctl.on_move_size_end(1);
    const auto& last = mover.batches.back();
    ASSERT_EQ(last.size(), 2u);
    EXPECT_EQ(last[0].frame.l, 1840);
    EXPECT_EQ(last[1].id, 1u);
    EXPECT_EQ(last[1].frame, (Rect{0, 0, 1840, 1440}));
}

TEST_F(Fixture, LearnsMinimumFromAppliedFrame) {
    mover.force[2] = {1900, 0, 3440, 1440};  // window refuses to shrink below 1540 wide
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    clock.t += 20;
    drag_a_to(2100);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame.l, 1900);  // clamped by the learned minimum
}

TEST_F(Fixture, TrailingFlushAppliesLastFrameWhileMouseIsStill) {
    ctl.on_move_size_start(1);
    drag_a_to(1800);
    clock.t += 3;
    drag_a_to(1850);  // throttled
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_TRUE(timer.is_armed(TimerKind::Flush));
    clock.t += 10;
    ctl.on_timer(TimerKind::Flush);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame.l, 1850);
    ctl.on_timer(TimerKind::Flush);  // nothing pending
    EXPECT_EQ(mover.batches.size(), 2u);
}

TEST_F(Fixture, EndCancelsFlushAndSettleAndArmsVerify) {
    ctl.on_move_size_start(1);
    drag_a_to(1800);
    EXPECT_TRUE(timer.is_armed(TimerKind::Settle));
    ctl.on_move_size_end(1);
    EXPECT_FALSE(timer.is_armed(TimerKind::Flush));
    EXPECT_FALSE(timer.is_armed(TimerKind::Settle));
    EXPECT_TRUE(timer.is_armed(TimerKind::Verify));
}

TEST_F(Fixture, SettleLearnsAsynchronouslyEnforcedMinimum) {
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame.l, 2000);
    inv.frames[2] = {1900, 0, 3440, 1440};  // the app enforced a 1540 minimum after the fact
    ctl.on_timer(TimerKind::Settle);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame.l, 1900);
}

TEST_F(Fixture, VerifyReappliesOverwrittenSnapBack) {
    inv.snap.windows[1].min_w = 1600;
    ctl.on_move_size_start(1);
    drag_a_to(2020);
    ctl.on_move_size_end(1);
    const auto before = mover.batches.size();
    inv.frames[1] = {0, 0, 2020,
                     1440};  // the system's end-of-drag handling overwrote the snap-back
    inv.frames[2] = {1840, 0, 3440, 1440};
    ctl.on_timer(TimerKind::Verify);
    ASSERT_EQ(mover.batches.size(), before + 1);
    const auto& last = mover.batches.back();
    const auto it = std::ranges::find(last, 1u, &Move::id);
    ASSERT_NE(it, last.end());
    EXPECT_EQ(it->frame, (Rect{0, 0, 1840, 1440}));
}

TEST_F(Fixture, CountersTrackResizeAndCoupledDrags) {
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    ctl.on_move_size_end(1);
    EXPECT_EQ(ctl.drags(), 1u);
    EXPECT_EQ(ctl.coupled_drags(), 1u);
    ctl.on_move_size_start(1);
    inv.frames[1] = {50, 50, 1770, 1490};  // a move: not counted
    ctl.on_location_change(1);
    ctl.on_move_size_end(1);
    EXPECT_EQ(ctl.drags(), 1u);
}

TEST_F(Fixture, InactiveCouplingIgnoresDrags) {
    ctl.set_coupling_active(false);
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_EQ(ctl.drags(), 0u);
    ctl.set_coupling_active(true);
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(Fixture, ToleranceChangeAppliesOnNextDrag) {
    inv.snap.windows[1].frame = {1740, 0, 3440, 1440};  // 20 px gap
    ctl.set_coupling_tolerance(12);
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    ctl.on_move_size_end(1);
    EXPECT_EQ(ctl.coupled_drags(), 0u);
    ctl.set_coupling_tolerance(24);
    ctl.on_move_size_start(1);
    drag_a_to(1820);
    EXPECT_EQ(ctl.coupled_drags(), 1u);
}

namespace {

/// Log that keeps every line.
struct RecordingLog : Log {
    std::vector<std::string> lines;
    void info(std::string_view msg) override { lines.emplace_back(msg); }
    void debug(std::string_view msg) override { lines.emplace_back(msg); }
    [[nodiscard]] bool contains(std::string_view needle) const {
        return std::ranges::any_of(
            lines, [&](const std::string& l) { return l.find(needle) != std::string::npos; });
    }
};

/// Four equal quadrants on a 1440x1440 work area.
struct QuadFixture : ::testing::Test {
    FakeInventory inv;
    FakeMover mover;
    FakeClock clock;
    FakeTimer timer;
    RecordingLog log;
    DragController ctl{inv, mover, clock, timer, log, ControllerOptions{12, "Test", true}};

    QuadFixture() {
        inv.snap.work_area = {0, 0, 1440, 1440};
        inv.snap.windows = {{1, {0, 0, 720, 720}, 1, 1},
                            {2, {720, 0, 1440, 720}, 1, 1},
                            {3, {0, 720, 720, 1440}, 1, 1},
                            {4, {720, 720, 1440, 1440}, 1, 1}};
        inv.frames[4] = inv.snap.windows[3].frame;
    }
};

}  // namespace

TEST_F(QuadFixture, CornerDragBuildsTwoSeamsAndMergesMovesPerWindow) {
    ctl.on_move_size_start(4);
    inv.frames[4] = {820, 820, 1440, 1440};
    ctl.on_location_change(4);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 3u);
    for (const auto& m : mover.batches[0]) {
        if (m.id == 1) {
            EXPECT_EQ(m.frame, (Rect{0, 0, 820, 820}));
        }
        if (m.id == 2) {
            EXPECT_EQ(m.frame, (Rect{820, 0, 1440, 820}));
        }
        if (m.id == 3) {
            EXPECT_EQ(m.frame, (Rect{0, 820, 820, 1440}));
        }
    }
    EXPECT_EQ(ctl.drags(), 1u);
    EXPECT_EQ(ctl.coupled_drags(), 1u);
}

TEST_F(QuadFixture, VerboseLogsStartAndApply) {
    ctl.on_move_size_start(4);
    inv.frames[4] = {820, 720, 1440, 1440};
    ctl.on_location_change(4);
    EXPECT_TRUE(log.contains("[Test +"));
    EXPECT_TRUE(log.contains("resize start id=4 left=[1,2,3]"));
    EXPECT_TRUE(log.contains("apply left=820 clamp=820 members=3"));
}

TEST_F(QuadFixture, SettleLogsClampAndGap) {
    ctl.on_move_size_start(4);
    inv.frames[4] = {820, 720, 1440, 1440};
    ctl.on_location_change(4);
    ctl.on_timer(TimerKind::Settle);
    EXPECT_TRUE(log.contains("settled +"));
    EXPECT_TRUE(log.contains("left=820 clamp=820 gap=0"));
}

TEST_F(QuadFixture, EndWithoutMismatchVerifiesOk) {
    ctl.on_move_size_start(4);
    inv.frames[4] = {820, 720, 1440, 1440};
    ctl.on_location_change(4);
    ctl.on_move_size_end(4);
    EXPECT_TRUE(log.contains("resize end id=4 ok"));
    for (const auto& m : mover.batches.back()) inv.frames[m.id] = m.frame;
    ctl.on_timer(TimerKind::Verify);
    EXPECT_TRUE(log.contains("ok"));
    const auto before = mover.batches.size();
    ctl.on_timer(TimerKind::Verify);  // already verified
    EXPECT_EQ(mover.batches.size(), before);
}

TEST_F(QuadFixture, TopEdgeDragMovesWindowsAboveAndAcross) {
    ctl.on_move_size_start(4);
    inv.frames[4] = {720, 620, 1440, 1440};
    ctl.on_location_change(4);
    ASSERT_EQ(mover.batches.size(), 1u);
    for (const auto& m : mover.batches[0]) {
        if (m.id == 1 || m.id == 2) {
            EXPECT_EQ(m.frame.b, 620);
        }
        if (m.id == 3) {
            EXPECT_EQ(m.frame.t, 620);
        }
    }
}

TEST_F(QuadFixture, BottomEdgeDragUsesHeights) {
    ctl.on_move_size_start(1);
    inv.frames[1] = {0, 0, 720, 800};
    ctl.on_location_change(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    for (const auto& m : mover.batches[0]) {
        if (m.id == 3 || m.id == 4) {
            EXPECT_EQ(m.frame.t, 800);
        }
    }
}

TEST_F(QuadFixture, HighDpiScalesTolerance) {
    inv.snap.dpi_scale = 2.0;
    inv.snap.windows[3].frame = {744, 720, 1440, 1440};  // 24 px gap to window 3
    inv.snap.windows[1].frame = {744, 0, 1440, 720};
    ctl.on_move_size_start(3);
    inv.frames[3] = {0, 720, 820, 1440};
    ctl.on_location_change(3);
    EXPECT_EQ(ctl.coupled_drags(), 1u);
}

TEST_F(Fixture, UnknownDraggedFrameIsIgnored) {
    ctl.on_move_size_start(1);
    inv.frames.erase(1);
    ctl.on_location_change(1);
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, EventsForOtherWindowsAreIgnored) {
    ctl.on_move_size_start(1);
    inv.frames[2] = {1800, 0, 3440, 1440};
    ctl.on_location_change(2);
    ctl.on_move_size_end(2);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_EQ(ctl.drags(), 0u);
}

TEST_F(Fixture, LocationChangeBeforeStartIsIgnored) {
    drag_a_to(1820);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, TimersWithoutDragDoNothing) {
    ctl.on_timer(TimerKind::Flush);
    ctl.on_timer(TimerKind::Settle);
    ctl.on_timer(TimerKind::Verify);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(Fixture, EndAfterIgnoredDragClearsState) {
    ctl.set_coupling_active(false);
    ctl.on_move_size_start(1);
    ctl.on_move_size_end(1);
    EXPECT_FALSE(timer.is_armed(TimerKind::Verify));
}

TEST_F(Fixture, LearnedMinimumPersistsIntoNextDrag) {
    mover.force[2] = {1900, 0, 3440, 1440};
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ctl.on_move_size_end(1);
    mover.force.clear();
    mover.batches.clear();
    inv.snap.windows[0].frame = {0, 0, 1900, 1440};
    inv.snap.windows[1].frame = {1900, 0, 3440, 1440};
    inv.frames[1] = inv.snap.windows[0].frame;
    ctl.on_move_size_start(1);
    drag_a_to(2500);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame.l, 1900);  // the neighbour keeps its learned width
}

TEST_F(Fixture, VerifyLearnsFromMismatchedMember) {
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ctl.on_move_size_end(1);
    inv.frames[1] = {0, 0, 2000, 1440};
    inv.frames[2] = {2100, 0, 3440, 1440};  // the app refused to shrink below 1340
    const auto before = mover.batches.size();
    ctl.on_timer(TimerKind::Verify);
    EXPECT_EQ(mover.batches.size(), before + 1);
}

TEST_F(Fixture, UnreadableMemberFrameIsSkippedWhenVerifying) {
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ctl.on_move_size_end(1);
    inv.frames[1] = {0, 0, 2000, 1440};
    ctl.on_timer(TimerKind::Verify);  // member 2 has no readable frame
    SUCCEED();
}

TEST_F(Fixture, SettleWithoutMismatchDoesNotReapply) {
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    inv.frames[1] = {0, 0, 2000, 1440};
    inv.frames[2] = {2000, 0, 3440, 1440};
    ctl.on_timer(TimerKind::Settle);
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(Fixture, LiveUpdatesAreLiveAndTheEndIsNot) {  // RESIZE-049
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.live.size(), 2u);
    EXPECT_TRUE(mover.live[0]);
    EXPECT_FALSE(mover.live[1]);
}

TEST_F(Fixture, SettleAppliesForABusyMemberWithoutLearningFromIt) {  // RESIZE-044, RESIZE-049
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    inv.frames[1] = {0, 0, 2000, 1440};
    inv.frames[2] = {1900, 0, 3440, 1440};  // still where an earlier move put it
    mover.busy_ids.insert(2);
    ctl.on_timer(TimerKind::Settle);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_FALSE(mover.live[1]);
    EXPECT_EQ(mover.batches[1][0].frame.l, 2000);  // no minimum learned from the lag
}

TEST_F(Fixture, VerifySkipsABusyMember) {  // RESIZE-047, RESIZE-049
    ctl.on_move_size_start(1);
    drag_a_to(2000);
    ctl.on_move_size_end(1);
    inv.frames[1] = {0, 0, 2000, 1440};
    inv.frames[2] = {2100, 0, 3440, 1440};
    mover.busy_ids.insert(2);
    const auto before = mover.batches.size();
    ctl.on_timer(TimerKind::Verify);
    EXPECT_EQ(mover.batches.size(), before);
}

TEST_F(Fixture, FlushOutsideResizeIsIgnored) {
    ctl.on_move_size_start(1);
    ctl.on_timer(TimerKind::Flush);
    EXPECT_TRUE(mover.batches.empty());
}

namespace {

/// A dragged window (id 1, 200x200) with one other window (id 2) to its right on a 1000x800 work area.
struct MoveFixture : ::testing::Test {
    FakeInventory inv;
    FakeMover mover;
    FakeClock clock;
    FakeTimer timer;
    RecordingLog log;
    DragController ctl{inv, mover, clock, timer, log, ControllerOptions{12, "Test", false, {}}};

    MoveFixture() {
        inv.snap.work_area = {0, 0, 1000, 800};
        inv.snap.work_areas = {inv.snap.work_area};
        inv.snap.windows = {{1, {200, 250, 400, 450}, 1, 1}, {2, {500, 200, 700, 400}, 1, 1}};
        inv.frames[1] = inv.snap.windows[0].frame;
    }
    /// Reports the dragged window at `frame` and delivers a location change.
    void move_to(const Rect& frame) {
        inv.frames[1] = frame;
        clock.t += 100;
        ctl.on_location_change(1);
    }
    /// The held position for a free position whose right edge is 5 px short of window 2.
    static constexpr Rect kNear{295, 250, 495, 450};
    static constexpr Rect kHeld{300, 250, 500, 450};
};

}  // namespace

TEST_F(MoveFixture, AMoveWithAttractionAppliesTheHeldPosition) {  // SNAP-020, SNAP-023, SNAP-040
    ctl.on_move_size_start(1);
    move_to(kNear);  // the first location change classifies the move and is handled too
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].id, 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
    EXPECT_EQ(ctl.move_drags(), 1u);
    EXPECT_EQ(ctl.snaps(), 1u);
    EXPECT_EQ(ctl.drags(), 0u);
    EXPECT_TRUE(log.contains("snap hold right=500 target=edge-to-edge"));
}

TEST_F(MoveFixture, AFreePositionIsNotMoved) {  // SNAP-023
    ctl.on_move_size_start(1);
    move_to({100, 250, 300, 450});
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(MoveFixture, TheOwnMoveEchoIsIgnoredAndTheNextFreePositionIsHandled) {  // SNAP-024, SNAP-025
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    move_to(kHeld);  // Windows reports the position we just set
    EXPECT_EQ(mover.batches.size(), 1u);
    clock.t += 1;  // no throttling of the dragged window
    move_to({296, 250, 496, 450});
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame, kHeld);
}

TEST_F(MoveFixture, TheEchoAsReadBackFromTheMoverIsIgnoredToo) {  // SNAP-024
    mover.force[1] = {301, 250, 501, 450};
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    move_to({301, 250, 501, 450});
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(MoveFixture, SlidingAndBreakaway) {  // SNAP-022, SNAP-041
    ctl.on_move_size_start(1);
    move_to(kNear);
    move_to({292, 300, 492, 500});  // the window slides down while held
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame, (Rect{300, 300, 500, 500}));
    move_to({270, 300, 470,
             500});  // 30 px from the line: released, the window is already at the free position
    EXPECT_EQ(mover.batches.size(), 2u);
    EXPECT_TRUE(log.contains("snap release right=500 reason=breakaway"));
}

TEST_F(MoveFixture, AFastMoveDoesNotSnap) {  // SNAP-012
    ctl.on_move_size_start(1);
    move_to({100, 250, 300, 450});
    clock.t += 5;
    inv.frames[1] = {295, 250, 495, 450};
    ctl.on_location_change(1);  // 195 px in 5 ms
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_EQ(ctl.snaps(), 0u);
}

TEST_F(MoveFixture, AVerboseMoveEndReportsTheHeldPositionToTheInventory) {
    DragController verbose{inv, mover, clock, timer, log, ControllerOptions{12, "Test", true, {}}};
    verbose.on_move_size_start(1);
    inv.frames[1] = kNear;
    clock.t += 100;
    verbose.on_location_change(1);
    verbose.on_move_size_end(1);
    ASSERT_EQ(inv.results.size(), 1U);
    EXPECT_EQ(inv.results[0].first, 1U);
    EXPECT_EQ(inv.results[0].second, std::optional<Rect>{kHeld});
}

TEST_F(MoveFixture, AVerboseMoveEndWithoutAHeldAxisReportsNone) {
    DragController verbose{inv, mover, clock, timer, log, ControllerOptions{12, "Test", true, {}}};
    verbose.on_move_size_start(1);
    inv.frames[1] = {400, 500, 600, 700};
    clock.t += 100;
    verbose.on_location_change(1);
    verbose.on_move_size_end(1);
    ASSERT_EQ(inv.results.size(), 1U);
    EXPECT_FALSE(inv.results[0].second.has_value());
}

TEST_F(MoveFixture, AQuietMoveEndDoesNotReport) {
    ctl.on_move_size_start(1);
    move_to(kNear);
    ctl.on_move_size_end(1);
    EXPECT_TRUE(inv.results.empty());
}

TEST_F(MoveFixture, TheEndAppliesTheHeldPositionOnceWhenWindowsPutTheWindowBackAtTheFreePosition) {
    // SNAP-050, SNAP-052
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    inv.frames[1] = kNear;
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.batches.size(), 2u);
    EXPECT_EQ(mover.batches[1][0].frame, kHeld);
    EXPECT_FALSE(timer.is_armed(TimerKind::Verify));
    EXPECT_TRUE(log.contains("move end id=1 snaps=1 applied"));
    ctl.on_timer(TimerKind::Verify);
    ctl.on_timer(TimerKind::Settle);
    ctl.on_timer(TimerKind::Flush);
    EXPECT_EQ(mover.batches.size(), 2u);
}

TEST_F(MoveFixture, TheEndDoesNothingWhenTheWindowIsAlreadyHeld) {  // SNAP-050
    ctl.on_move_size_start(1);
    move_to(kNear);
    inv.frames[1] = kHeld;
    ctl.on_move_size_end(1);
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(MoveFixture, TheEndDoesNothingWhenAnotherToolPlacedTheWindow) {  // SNAP-051
    ctl.on_move_size_start(1);
    move_to(kNear);
    inv.frames[1] = {0, 0, 500, 800};  // FancyZones or Windows Snap
    ctl.on_move_size_end(1);
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(MoveFixture, TheEndDoesNothingWhenTheSizeChanged) {  // SNAP-051
    ctl.on_move_size_start(1);
    move_to(kNear);
    move_to({296, 250, 496, 500});  // another tool resized the window during the drag
    const auto before = mover.batches.size();
    ctl.on_move_size_end(1);
    EXPECT_EQ(mover.batches.size(), before);
}

TEST_F(MoveFixture, TheEndDoesNothingWhenNothingIsHeldOrTheFrameIsUnreadable) {  // SNAP-050
    ctl.on_move_size_start(1);
    move_to({100, 250, 300, 450});
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.contains("move end id=1 snaps=0"));
    ctl.on_move_size_start(1);
    move_to(kNear);
    inv.frames.erase(1);
    ctl.on_move_size_end(1);
    EXPECT_EQ(mover.batches.size(), 1u);
}

TEST_F(MoveFixture, AttractionOffIgnoresMoves) {  // SNAP-001
    ctl.set_attraction_active(false);
    ctl.on_move_size_start(1);
    move_to(kNear);
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_EQ(ctl.move_drags(), 0u);
}

TEST_F(MoveFixture, AttractionStillHandlesMovesWhenCouplingIsOff) {
    ctl.set_coupling_active(false);
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
    ctl.on_move_size_end(1);
    const auto before = mover.batches.size();
    ctl.on_move_size_start(1);
    inv.frames[1] = {200, 250, 450, 450};  // a resize is ignored without coupling
    ctl.on_location_change(1);
    ctl.on_move_size_end(1);
    EXPECT_EQ(ctl.drags(), 0u);
    EXPECT_EQ(mover.batches.size(), before);
}

TEST_F(MoveFixture, ResizesStayCoupledWhenAttractionIsOff) {
    ctl.set_attraction_active(false);
    inv.snap.windows = {{1, {0, 0, 500, 800}, 1, 1}, {2, {500, 0, 1000, 800}, 1, 1}};
    inv.frames[1] = {0, 0, 500, 800};
    ctl.on_move_size_start(1);
    inv.frames[1] = {0, 0, 600, 800};
    ctl.on_location_change(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{600, 0, 1000, 800}));
}

TEST_F(MoveFixture, AnIneligibleDraggedWindowIsIgnored) {
    inv.snap.windows.erase(inv.snap.windows.begin());
    ctl.on_move_size_start(1);
    move_to(kNear);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(MoveFixture, DistancesAreScaledByTheDpi) {  // SNAP-010
    const Rect free{280, 250, 480, 450};           // 20 px from window 2
    ctl.on_move_size_start(1);
    move_to(free);
    EXPECT_TRUE(mover.batches.empty());
    inv.snap.dpi_scale = 2.0;  // 16 px become 32 px
    ctl.on_move_size_end(1);
    ctl.on_move_size_start(1);
    move_to(free);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

TEST_F(MoveFixture, OptionsApplyOnTheNextDrag) {  // SNAP-032, SNAP-043
    AttractionOptions o;
    o.windows = false;
    ctl.set_attraction_options(o);
    ctl.on_move_size_start(1);
    move_to(kNear);
    EXPECT_TRUE(mover.batches.empty());
    ctl.on_move_size_end(1);
    o.windows = true;
    o.distance_px = 0;
    ctl.set_attraction_options(o);
    ctl.on_move_size_start(1);
    move_to(kNear);
    EXPECT_TRUE(mover.batches.empty());  // 5 px is out of a 0 px pull-in
}

TEST_F(MoveFixture, ASideOnAnotherMonitorIsNotATarget) {  // SNAP-031
    inv.snap.windows = {{1, {700, 250, 900, 450}, 1, 1}};
    inv.snap.work_areas = {inv.snap.work_area, {1000, 0, 2000, 800}};
    inv.frames[1] = {700, 250, 900, 450};
    ctl.on_move_size_start(1);
    move_to({795, 250, 995, 450});
    EXPECT_TRUE(mover.batches.empty());
    move_to({600, 250, 800, 450});  // nothing near
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(MoveFixture, AMoveOnAScreenEdgeIsLogged) {  // SNAP-060
    inv.snap.windows = {{1, {200, 250, 400, 450}, 1, 1}};
    ctl.on_move_size_start(1);
    move_to({10, 250, 210, 450});
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{0, 250, 200, 450}));
    EXPECT_TRUE(log.contains("snap hold left=0 target=screen"));
    EXPECT_TRUE(log.contains("move start id=1"));
    move_to({-30, 250, 170, 450});
    EXPECT_TRUE(log.contains("snap release left=0 reason=breakaway"));
    ctl.on_move_size_end(1);
    EXPECT_TRUE(log.contains("move end id=1 snaps=1"));
}

TEST_F(MoveFixture, ASlideOffAWindowIsLoggedAsTargetGone) {  // SNAP-035, SNAP-060
    ctl.on_move_size_start(1);
    move_to(kNear);
    move_to({295, 600, 495, 800});  // far below window 2: it is no longer a target
    EXPECT_TRUE(log.contains("reason=target-gone"));
}

TEST_F(MoveFixture, AnAlignedHoldIsLogged) {  // SNAP-034, SNAP-060
    inv.snap.windows = {{1, {200, 250, 400, 450}, 1, 1}, {2, {500, 200, 700, 400}, 1, 1}};
    ctl.on_move_size_start(1);
    move_to({505, 410, 705, 610});  // below window 2, left edge 5 px from its left edge
    EXPECT_TRUE(log.contains("target=aligned"));
}

TEST_F(MoveFixture, AWindowHiddenBehindAnotherDoesNotAttract) {  // SNAP-038
    // Window 3 sits above window 2 and covers it completely.
    inv.snap.stack = {
        {1, inv.snap.windows[0].frame}, {3, {450, 150, 750, 450}}, {2, inv.snap.windows[1].frame}};
    ctl.on_move_size_start(1);
    move_to(kNear);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(MoveFixture, TheDraggedWindowNeverCoversATarget) {  // SNAP-038
    // The dragged window is on top and overlaps window 2's left edge at drag start.
    inv.snap.stack = {{1, {450, 200, 650, 400}}, {2, inv.snap.windows[1].frame}};
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

namespace {

/// Pointer hook that records start and stop and reports a settable cursor.
struct FakeHook : PointerHook {
    PointerEvents* sink{nullptr};
    bool fail{false};
    int starts{0};
    int stops{0};
    std::optional<Point> at{Point{300, 260}};
    bool start(PointerEvents& s) override {
        if (fail) return false;
        sink = &s;
        ++starts;
        return true;
    }
    void stop() override {
        if (sink != nullptr) ++stops;
        sink = nullptr;
    }
    std::optional<Point> cursor() override { return at; }
    std::optional<Point> moved;  // the last position set_cursor put the cursor at
    void set_cursor(const Point& to) override { moved = to; }
};

/// MoveFixture with a pointer hook. The cursor at (300, 260) grabs window 1 (200..400) 100 px right of its left.
struct PointerFixture : MoveFixture {
    FakeHook hook;
    PointerFixture() { ctl.set_pointer_hook(&hook); }
    /// Starts a move: the first location change leaves the window where it was.
    void begin() {
        ctl.on_move_size_start(1);
        move_to(inv.snap.windows[0].frame);
    }
    /// Sends a mouse movement to the controller as the hook would, one step of the clock later.
    std::optional<Point> pointer(int x, int y) {
        clock.t += 100;
        return ctl.on_pointer_move({x, y});
    }
};

}  // namespace

TEST_F(PointerFixture,
       AMoveStartsTheHookAndHoldsTheCursorInsteadOfMovingTheWindow) {  // SNAP-070, SNAP-072
    begin();
    EXPECT_EQ(hook.starts, 1);
    EXPECT_TRUE(log.contains("move start id=1 pointer"));
    // Window 1's right edge would be 5 px short of window 2 (at 500): the cursor goes 5 px further instead.
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.contains("snap hold right=500 target=edge-to-edge"));
}

TEST_F(PointerFixture, LocationChangesTeachTheGripWithoutMovingAnything) {  // SNAP-077
    begin();  // grip measured at the hook start: (100, 10)
    EXPECT_EQ(pointer(310, 270), std::nullopt);
    // Windows really keeps the window 105 px left of the cursor.
    move_to({205, 260, 405, 460});
    move_to({205, 260, 405, 460});
    EXPECT_TRUE(mover.batches.empty());
    // Window 1's right edge would be 5 px short of window 2 (at 500). With the learned grip the cursor goes to 405,
    // where Windows puts the window's right edge on 500.
    EXPECT_EQ(pointer(400, 260), (Point{405, 260}));
}

TEST_F(PointerFixture, AHeldWindowOffItsTargetIsPutOnItBeforeTheRelease) {  // SNAP-078
    begin();
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
    // Windows really keeps the window 105 px left of the cursor, so it lands 5 px short of window 2.
    move_to({295, 250, 495, 450});
    EXPECT_FALSE(hook.moved);  // one report could be stale
    move_to({295, 250, 495, 450});
    ASSERT_TRUE(hook.moved);
    EXPECT_EQ(*hook.moved, (Point{405, 260}));  // where Windows puts the right edge on 500
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(PointerFixture, AHeldWindowThatStopsReportingIsReadAgain) {  // SNAP-078
    begin();
    (void)pointer(395, 260);
    move_to({295, 250, 495, 450});  // one report, then the window stands still
    EXPECT_TRUE(timer.is_armed(TimerKind::Settle));
    ctl.on_timer(TimerKind::Settle);
    ASSERT_TRUE(hook.moved);
    EXPECT_EQ(*hook.moved, (Point{405, 260}));
}

TEST_F(PointerFixture, NothingIsCorrectedAfterTheRelease) {  // SNAP-078
    begin();
    (void)pointer(395, 260);
    ctl.on_pointer_release({400, 260});
    move_to({295, 250, 495, 450});
    move_to({295, 250, 495, 450});
    EXPECT_FALSE(hook.moved);
}

TEST_F(PointerFixture, AFreeMovementGoesThroughUnchanged) {  // SNAP-072
    begin();
    EXPECT_EQ(pointer(310, 270), std::nullopt);
}

TEST_F(PointerFixture, LocationChangesNeverMoveTheWindow) {  // SNAP-072
    begin();
    move_to(kNear);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(PointerFixture, TheEndStopsTheHookAndAppliesNothing) {  // SNAP-075
    begin();
    (void)pointer(395, 260);
    inv.frames[1] = kHeld;
    ctl.on_move_size_end(1);
    EXPECT_EQ(hook.stops, 1);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.contains("move end id=1 snaps=1 pointer"));
    EXPECT_EQ(pointer(390, 260), std::nullopt);
}

namespace {
/// A verbose controller on a PointerFixture's ports.
struct VerboseController {
    DragController ctl;
    explicit VerboseController(PointerFixture& f)
        : ctl(f.inv, f.mover, f.clock, f.timer, f.log, ControllerOptions{12, "Test", true, {}}) {
        ctl.set_pointer_hook(&f.hook);
    }
};
}  // namespace

TEST_F(PointerFixture,
       VerboseLinesDescribeTheHoldAndTheRelease) {  // ENG-088, ENG-089
    VerboseController v(*this);
    v.ctl.on_move_size_start(1);
    inv.frames[1] = inv.snap.windows[0].frame;
    clock.t += 100;
    v.ctl.on_location_change(1);
    clock.t += 100;
    EXPECT_EQ(v.ctl.on_pointer_move({310, 270}), std::nullopt);
    EXPECT_FALSE(log.contains("diag: pointer hold"));
    clock.t += 100;
    EXPECT_EQ(v.ctl.on_pointer_move({395, 260}), (Point{400, 260}));
    EXPECT_TRUE(log.contains("diag: pointer hold proposed=395,260 cursor=400,260 window=300,"));
    v.ctl.on_pointer_release({398, 260});
    EXPECT_TRUE(log.contains("diag: pointer release cursor=398,260 expected=400,260"));
}

TEST_F(PointerFixture, AVerboseCorrectionIsLogged) {  // ENG-091
    VerboseController v(*this);
    v.ctl.on_move_size_start(1);
    inv.frames[1] = inv.snap.windows[0].frame;
    clock.t += 100;
    v.ctl.on_location_change(1);
    clock.t += 100;
    (void)v.ctl.on_pointer_move({395, 260});
    inv.frames[1] = {295, 250, 495, 450};
    v.ctl.on_location_change(1);
    v.ctl.on_location_change(1);
    EXPECT_TRUE(log.contains("diag: pointer grip before=100,10 after=105,10"));
    EXPECT_TRUE(log.contains("diag: pointer settle cursor=405,260 window=300,250,500,450"));
}

TEST_F(PointerFixture, WithoutVerboseNoPointerLinesAreWritten) {  // ENG-088, ENG-089
    begin();
    (void)pointer(395, 260);
    ctl.on_pointer_release({400, 260});
    ctl.on_move_size_end(1);
    EXPECT_FALSE(log.contains("diag:"));
}

TEST_F(PointerFixture, AButtonReleaseStopsTheHookBeforeTheEndEvent) {  // SNAP-075
    begin();
    ctl.on_pointer_release({300, 260});
    EXPECT_EQ(hook.stops, 1);
    ctl.on_move_size_end(1);
    EXPECT_EQ(hook.stops, 1);
}

TEST_F(PointerFixture, ANewDragStopsAHookLeftRunning) {  // SNAP-075
    begin();
    ctl.on_move_size_start(1);
    EXPECT_EQ(hook.stops, 1);
}

TEST_F(PointerFixture, WithoutTheHookTheWindowIsMovedBack) {  // SNAP-076
    hook.fail = true;
    ctl.on_move_size_start(1);
    move_to(kNear);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

TEST_F(PointerFixture, AnUnreadableCursorStopsTheHookAndFallsBack) {  // SNAP-076
    hook.at.reset();
    ctl.on_move_size_start(1);
    move_to(kNear);
    EXPECT_EQ(hook.starts, 1);
    EXPECT_EQ(hook.stops, 1);
    ASSERT_EQ(mover.batches.size(), 1u);
}

TEST_F(PointerFixture, AResizeHoldsAFreeEdgeAtTheNextWindow) {  // SNAP-090, SNAP-091
    ctl.on_move_size_start(1);
    move_to({200, 250, 420, 450});  // the right edge was grabbed; it has no seam
    EXPECT_EQ(hook.starts, 1);
    EXPECT_TRUE(log.contains("resize start id=1 attract=right"));
    // At the start the cursor at (300, 260) held the right edge at 400 (SNAP-079). Moving it to 395 puts the edge
    // 5 px short of window 2 (at 500): the cursor goes 5 px further, so Windows sizes the window up to the line.
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
    EXPECT_TRUE(log.contains("snap hold right=500 target=edge-to-edge"));
    // Sideways movement goes through: the top and bottom edges do not follow this drag.
    EXPECT_EQ(pointer(390, 300), (Point{400, 300}));
    EXPECT_TRUE(mover.batches.empty());
    ctl.on_move_size_end(1);
    EXPECT_EQ(hook.stops, 1);
    EXPECT_TRUE(log.contains("resize end id=1 ok snaps=1"));
}

TEST_F(PointerFixture, AResizeAttractsWithCouplingOff) {  // SNAP-090
    ctl.set_coupling_active(false);
    ctl.on_move_size_start(1);
    move_to({200, 250, 420, 450});
    EXPECT_EQ(hook.starts, 1);
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
}

TEST_F(PointerFixture, TheGripComesFromTheStartOfTheDrag) {  // SNAP-079
    ctl.on_move_size_start(
        1);  // the cursor at (300, 260) grabs window 1 (200..400) 100 px right of its left
    // A slow app: the cursor is 60 px further on when the window first reports, still 10 px from where it started.
    hook.at = Point{360, 260};
    move_to({210, 250, 410, 450});
    // With the grip from the start, the cursor at 395 puts the right edge 5 px short of window 2 (at 500), so it is
    // pulled in. A grip taken from the late report would put the edge at 445, out of reach.
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
    EXPECT_TRUE(log.contains("snap hold right=500 target=edge-to-edge"));
}

TEST_F(PointerFixture, TheReportThatClassifiesAMoveIsNotObserved) {  // SNAP-081
    // The window reports 60 px off the grip with the cursor still at the start. Lag counts from the report after the
    // one that classified the move, so one more such report is not lag yet.
    ctl.on_move_size_start(1);
    move_to({260, 250, 460, 450});  // classifies the move
    move_to({260, 250, 460, 450});  // the first report observed
    // Not lagging: the cursor is still held, so the right edge stops 5 px short of window 2 and is pulled in.
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
}

TEST_F(PointerFixture, AMoveLagsAfterTwoObservedReportsOffTheGrip) {  // SNAP-081
    ctl.on_move_size_start(1);
    for (int i = 0; i < 3; ++i) move_to({260, 250, 460, 450});
    EXPECT_EQ(pointer(395, 260), std::nullopt);
}

TEST_F(PointerFixture,
       AWindowThatDoesNotFollowTheCursorIsSnappedWhenDropped) {  // SNAP-081, SNAP-082
    begin();                                                     // grip (100, 10)
    // The window falls 60 px behind the cursor and then further, report after report.
    EXPECT_EQ(pointer(360, 260), std::nullopt);
    move_to({200, 250, 400, 450});
    EXPECT_EQ(pointer(370, 260), std::nullopt);
    move_to({205, 250, 405, 450});
    EXPECT_EQ(pointer(380, 260), std::nullopt);
    move_to({210, 250, 410, 450});
    // Nothing is held any more: the cursor goes where the mouse sends it, even 5 px short of window 2.
    EXPECT_EQ(pointer(395, 260), std::nullopt);
    EXPECT_FALSE(hook.moved);
    // The window lands 5 px short of window 2 and is put on the line when it is dropped.
    inv.frames[1] = kNear;
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].id, 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
    EXPECT_TRUE(log.contains("move end id=1 snaps=0 pointer lag dropped"));
}

TEST_F(PointerFixture, ALaggingWindowDroppedAwayFromALineIsLeftWhereItIs) {  // SNAP-082
    begin();
    (void)pointer(360, 260);
    move_to({200, 250, 400, 450});
    (void)pointer(370, 260);
    move_to({205, 250, 405, 450});
    (void)pointer(380, 260);
    move_to({210, 250, 410, 450});
    inv.frames[1] = {240, 250, 440, 450};
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.contains("move end id=1 snaps=0 pointer lag"));
    EXPECT_FALSE(log.contains("dropped"));
}

TEST_F(PointerFixture, AHeldWindowThatLandsOffTheLineIsPutOnItWhenDropped) {  // SNAP-082
    begin();
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));  // held on window 2's edge at 500
    // A slow app shows its window only after the release, 7 px past the line.
    inv.frames[1] = {307, 250, 507, 450};
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
    EXPECT_TRUE(log.contains("move end id=1 snaps=1 pointer dropped"));
}

TEST_F(PointerFixture, AFollowingWindowIsNotSnappedWhenDropped) {  // SNAP-075, SNAP-082
    begin();
    inv.frames[1] = kNear;
    ctl.on_move_size_end(1);
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(PointerFixture, AResizeThatDoesNotFollowTheCursorIsSnappedWhenDropped) {  // SNAP-082
    ctl.on_move_size_start(1);
    move_to({200, 250, 420, 450});  // the right edge was grabbed at 400 by the cursor at 300
    // The edge stays at 400 while the cursor goes on: 60 px behind and then further, report after report.
    EXPECT_EQ(pointer(360, 260), std::nullopt);
    move_to({200, 250, 400, 450});
    EXPECT_EQ(pointer(370, 260), std::nullopt);
    move_to({200, 250, 400, 450});
    EXPECT_EQ(pointer(380, 260), std::nullopt);
    move_to({200, 250, 400, 450});
    inv.frames[1] = {200, 250, 494, 450};  // 6 px short of window 2
    ctl.on_move_size_end(1);
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].id, 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{200, 250, 500, 450}));
    EXPECT_TRUE(log.contains("resize end id=1 ok snaps=0 lag dropped"));
}

TEST_F(PointerFixture, WithoutACursorAtTheStartTheGripComesFromTheFirstReport) {  // SNAP-079
    hook.at.reset();
    ctl.on_move_size_start(1);
    hook.at = Point{300, 260};
    move_to({200, 250, 400, 450});
    EXPECT_EQ(hook.starts, 1);
    EXPECT_EQ(pointer(395, 260), (Point{400, 260}));
}

TEST_F(PointerFixture, AResizeIsNotAttractedWithAttractionOff) {  // SNAP-001
    ctl.set_attraction_active(false);
    ctl.on_move_size_start(1);
    move_to({200, 250, 420, 450});
    EXPECT_EQ(hook.starts, 0);
    EXPECT_EQ(ctl.on_pointer_move({1, 1}), std::nullopt);
}

TEST_F(PointerFixture, AnEdgeWithASeamIsLeftToCoupling) {  // SNAP-090, RESIZE-027
    inv.snap.windows[1].frame = {400, 200, 600, 400};      // window 2 touches window 1's right edge
    ctl.on_move_size_start(1);
    move_to({200, 250, 420, 470});  // a corner drag: right (coupled) and bottom (free)
    EXPECT_TRUE(log.contains("resize start id=1 right=[2] attract=bottom"));
    EXPECT_FALSE(mover.batches.empty());  // coupling moved window 2
}

TEST_F(PointerFixture, AnEdgeLeavesTheLineItStartsOn) {  // SNAP-092
    inv.snap.windows[0].frame = {200, 250, 400, 800};    // the bottom edge sits on the screen edge
    inv.frames[1] = inv.snap.windows[0].frame;
    ctl.on_move_size_start(1);
    move_to({200, 250, 400, 795});  // the bottom edge was grabbed and moves up
    EXPECT_EQ(hook.starts, 1);
    EXPECT_EQ(pointer(300, 250), std::nullopt);  // 15 px up: free, no pull back to the screen edge
    EXPECT_FALSE(log.contains("snap hold"));
}

TEST_F(PointerFixture, AResizeIsNotHeldBelowTheMinimumSize) {  // SNAP-093
    // Window 3 sits just below window 1 and ends at x = 380, so window 1's right edge may align with it.
    inv.snap.windows.push_back({3, {0, 460, 380, 700}, 1, 1});
    for (const int min_w : {170, 190}) {
        inv.snap.windows[0].min_w = min_w;
        log.lines.clear();
        ctl.on_move_size_start(1);
        move_to({200, 250, 398, 450});  // the right edge was grabbed and moves left
        (void)pointer(286, 260);        // the free right edge reaches 384, 4 px from the line
        // Holding at 380 leaves window 1 180 px wide: allowed above a 170 px minimum, refused below 190.
        EXPECT_EQ(log.contains("snap hold right=380"), min_w == 170) << "min " << min_w;
        ctl.on_move_size_end(1);
    }
}

TEST_F(QuadFixture, CornerDragLogsOneSeamPerEdge) {  // RESIZE-028, ENG-092
    ctl.on_move_size_start(4);
    inv.frames[4] = {820, 820, 1440, 1440};
    ctl.on_location_change(4);
    EXPECT_TRUE(log.contains("resize start id=4 left=[1,2,3] top=[1,2,3]"));
    EXPECT_TRUE(log.contains("apply left=820 clamp=820 members=3 top=820 clamp=820 members=3"));
}

namespace {

/// The move fixture with the Grab And Move setting on (SNAP-100 to SNAP-104).
struct ToolFixture : MoveFixture {
    ToolFixture() {
        AttractionOptions options;
        options.grab_and_move = true;
        ctl.set_attraction_options(options);
    }
    /// Grab And Move puts the window at `frame`, as it does every 16 ms during its drag.
    void tool_to(const Rect& frame) {
        inv.frames[1] = frame;
        clock.t += 16;
        ctl.on_location_change(1);
    }
    /// The overlay is hidden and the window stands still long enough.
    void release() {
        ctl.on_tool_drag_end(1);
        ASSERT_TRUE(timer.is_armed(TimerKind::ToolEnd));
        EXPECT_EQ(timer.armed[TimerKind::ToolEnd], 50u);
        timer.armed.erase(TimerKind::ToolEnd);
        clock.t += 50;
        ctl.on_timer(TimerKind::ToolEnd);
    }
};

}  // namespace

TEST_F(ToolFixture, ADroppedWindowIsPutOnALineWithinThePullInDistance) {  // SNAP-100, SNAP-102
    ctl.on_tool_drag_start(1);
    tool_to({250, 250, 450, 450});
    tool_to(kNear);
    EXPECT_TRUE(mover.batches.empty());  // SNAP-101: nothing is held during the drag
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    ASSERT_EQ(mover.batches[0].size(), 1u);
    EXPECT_EQ(mover.batches[0][0].id, 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
    EXPECT_EQ(ctl.snaps(), 1u);
    EXPECT_EQ(ctl.move_drags(), 0u);
    EXPECT_TRUE(log.contains("grab and move start id=1"));
    EXPECT_TRUE(log.contains("snap hold right=500 target=edge-to-edge speed=0"));
    EXPECT_TRUE(log.contains("grab and move end id=1 snaps=1 dropped"));
}

TEST_F(ToolFixture, AFastDropStillSnaps) {  // SNAP-102: no speed and no history
    ctl.on_tool_drag_start(1);
    tool_to({0, 250, 200, 450});
    inv.frames[1] = kNear;  // a jump of 295 px in one report
    clock.t += 1;
    ctl.on_location_change(1);
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

TEST_F(ToolFixture, ADropFarFromEveryLineIsLeftAlone) {  // SNAP-102
    ctl.on_tool_drag_start(1);
    tool_to({250, 300, 450, 500});
    release();
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.contains("grab and move end id=1 snaps=0"));
    EXPECT_FALSE(log.contains("dropped"));
}

TEST_F(ToolFixture, AHeldPauseDoesNotEndTheDrag) {  // SNAP-101
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    clock.t += 1400;  // the button is held still: Grab And Move reports nothing
    EXPECT_FALSE(timer.is_armed(TimerKind::ToolEnd));
    ctl.on_timer(TimerKind::ToolEnd);  // a stray expiry before the overlay is hidden does nothing
    EXPECT_TRUE(mover.batches.empty());
    tool_to({310, 250, 510, 450});
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

TEST_F(ToolFixture, TheEndWaitsUntilTheWindowStopsMoving) {  // SNAP-102
    ctl.on_tool_drag_start(1);
    tool_to({250, 250, 450, 450});
    ctl.on_tool_drag_end(1);
    timer.armed.clear();
    tool_to(kNear);  // the last move of Grab And Move lands after the overlay is hidden
    ASSERT_TRUE(timer.is_armed(TimerKind::ToolEnd));
    ctl.on_timer(TimerKind::ToolEnd);
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, kHeld);
}

TEST_F(ToolFixture, TheOverlayShowingAgainContinuesTheDrag) {  // SNAP-102
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    ctl.on_tool_drag_end(1);
    ctl.on_tool_drag_start(1);
    ctl.on_timer(TimerKind::ToolEnd);
    EXPECT_TRUE(mover.batches.empty());
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(std::ranges::count_if(log.lines,
                                    [](const std::string& l) {
                                        return l.find("grab and move start") != std::string::npos;
                                    }),
              1);
}

TEST_F(ToolFixture, AResizeMovesOnlyTheGrabbedEdge) {  // SNAP-102, SNAP-090
    ctl.on_tool_drag_start(1);
    tool_to({200, 250, 450, 450});
    tool_to({200, 250, 495, 450});
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{200, 250, 500, 450}));
}

TEST_F(ToolFixture, AResizeIsNotHeldBelowTheMinimumWidth) {  // SNAP-093
    // Window 1 is 300 wide; its left edge is dragged to 255, 5 px from window 2's right edge at 250. Holding it there
    // leaves the window 350 wide.
    inv.snap.windows = {{1, {300, 250, 600, 450}, 348, 1}, {2, {50, 200, 250, 400}, 1, 1}};
    inv.frames[1] = inv.snap.windows[0].frame;
    ctl.on_tool_drag_start(1);
    tool_to({255, 250, 600, 450});
    release();
    ASSERT_EQ(mover.batches.size(), 1u);
    EXPECT_EQ(mover.batches[0][0].frame, (Rect{250, 250, 600, 450}));

    mover.batches.clear();
    inv.snap.windows[0].min_w = 352;
    inv.frames[1] = inv.snap.windows[0].frame;
    ctl.on_tool_drag_start(1);
    tool_to({255, 250, 600, 450});
    release();
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(ToolFixture, NothingHappensWithTheSettingOff) {  // SNAP-100
    ctl.set_attraction_options({});
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    ctl.on_tool_drag_end(1);
    EXPECT_FALSE(timer.is_armed(TimerKind::ToolEnd));
    ctl.on_timer(TimerKind::ToolEnd);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_TRUE(log.lines.empty());
}

TEST_F(ToolFixture, NothingHappensWithAttractionOff) {  // SNAP-001, SNAP-100
    ctl.set_attraction_active(false);
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    ctl.on_tool_drag_end(1);
    EXPECT_FALSE(timer.is_armed(TimerKind::ToolEnd));
    EXPECT_TRUE(mover.batches.empty());
}

TEST_F(ToolFixture, AnIneligibleWindowIsIgnored) {  // SNAP-003, SNAP-100
    ctl.on_tool_drag_start(7);
    ctl.on_tool_drag_end(7);
    EXPECT_FALSE(timer.is_armed(TimerKind::ToolEnd));
    EXPECT_TRUE(log.lines.empty());
}

TEST_F(ToolFixture, TheEndOfAnotherWindowIsIgnored) {
    ctl.on_tool_drag_start(1);
    ctl.on_tool_drag_end(2);
    EXPECT_FALSE(timer.is_armed(TimerKind::ToolEnd));
}

TEST_F(ToolFixture, AnUnreadableWindowAtTheEndIsLeftAlone) {
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    inv.frames.erase(1);
    release();
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_FALSE(log.contains("grab and move end"));
}

TEST_F(ToolFixture, ADragRunByWindowsEndsAGrabAndMoveDrag) {  // SNAP-103
    ctl.on_tool_drag_start(1);
    tool_to(kNear);
    ctl.on_tool_drag_end(1);
    ctl.on_move_size_start(2);
    ctl.on_move_size_end(2);
    ctl.on_timer(TimerKind::ToolEnd);
    EXPECT_TRUE(mover.batches.empty());
    EXPECT_FALSE(log.contains("grab and move end"));
}

TEST_F(ToolFixture, NoGrabAndMoveDragStartsDuringADragRunByWindows) {  // SNAP-103
    ctl.on_move_size_start(1);
    ctl.on_tool_drag_start(1);
    EXPECT_FALSE(log.contains("grab and move start"));
}

TEST_F(ToolFixture, ALearnedMinimumLimitsAResize) {  // SNAP-093, RESIZE-037
    // Window 1 learns a minimum width of 290 in a coupled resize, then a Grab And Move resize may not hold it narrower.
    inv.snap.windows = {{1, {0, 0, 300, 800}, 1, 1}, {2, {300, 0, 1000, 800}, 1, 1}};
    inv.frames[2] = inv.snap.windows[1].frame;
    inv.frames[1] = inv.snap.windows[0].frame;
    mover.force[1] = {0, 0, 290, 800};
    ctl.on_move_size_start(2);
    inv.frames[2] = {280, 0, 1000, 800};
    ctl.on_location_change(2);
    ctl.on_move_size_end(2);
    mover.batches.clear();
    mover.force.clear();
    inv.snap.windows = {{1, {0, 0, 300, 800}, 1, 1}, {3, {250, 0, 1000, 100}, 1, 1}};
    inv.frames[1] = {0, 0, 300, 800};
    ctl.on_tool_drag_start(1);
    tool_to({0, 0, 255,
             800});  // the right edge 5 px from window 3's left edge, at 250, would leave 250 < 290
    release();
    EXPECT_TRUE(mover.batches.empty());
}

namespace {

/// The elevation port for the controller tests: window 2 belongs to an app running as administrator.
struct ElevatedTwo : Elevation {
    int shows{0};
    bool self_elevated() override { return false; }
    bool is_elevated(WindowId id) override { return id == 2; }
    std::optional<std::int64_t> notice_dismissed_at() override { return std::nullopt; }
    std::int64_t now_seconds() override { return 0; }
    bool show_notice() override {
        ++shows;
        return true;
    }
};

}  // namespace

TEST_F(MoveFixture, DraggingAWindowOfAnAppRunningAsAdministratorShowsTheNotice) {  // ENG-110
    ElevatedTwo elevation;
    ElevatedNotice notice{elevation, log};
    ctl.set_elevated_notice(&notice);
    ctl.on_move_size_start(1);
    EXPECT_EQ(elevation.shows, 0);
    ctl.on_move_size_end(1);
    ctl.on_move_size_start(2);
    EXPECT_EQ(elevation.shows, 1);
    EXPECT_TRUE(log.contains("elevated window id=2 notice shown"));
}

TEST_F(MoveFixture, AnIgnoredDragShowsNoNotice) {  // ENG-110
    ElevatedTwo elevation;
    ElevatedNotice notice{elevation, log};
    ctl.set_elevated_notice(&notice);
    ctl.set_attraction_active(false);
    ctl.set_coupling_active(false);
    ctl.on_move_size_start(2);
    EXPECT_EQ(elevation.shows, 0);
}

TEST_F(QuadFixture, ResizingNextToAWindowOfAnAppRunningAsAdministratorShowsTheNotice) {  // ENG-110
    ElevatedTwo elevation;
    ElevatedNotice notice{elevation, log};
    ctl.set_elevated_notice(&notice);
    ctl.on_move_size_start(1);
    inv.frames[1] = {0, 0, 740, 720};  // window 1's right edge: windows 2 and 4 share the seam
    ctl.on_location_change(1);
    EXPECT_EQ(elevation.shows, 1);
}
