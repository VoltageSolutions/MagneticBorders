// GoogleTest cases for SlowWindows (RESIZE-048, RESIZE-049).
#include <gtest/gtest.h>

#include <array>

#include "app/slow_windows.hpp"

using namespace mb;

namespace {

constexpr Rect kBefore{0, 0, 100, 100};
constexpr Rect kRequest{0, 0, 80, 100};

TEST(SlowWindows, AQuickBatchMarksNothing) {
    SlowWindows s;
    const std::array<WindowId, 2> ids{1, 2};
    s.batch_took(ids, SlowWindows::kSlowBatchMs);
    EXPECT_FALSE(s.slow(1));
    EXPECT_FALSE(s.slow(2));
}

TEST(SlowWindows, ASlowBatchMarksEveryWindowInIt) {
    SlowWindows s;
    const std::array<WindowId, 2> ids{1, 2};
    s.batch_took(ids, SlowWindows::kSlowBatchMs + 1);
    EXPECT_TRUE(s.slow(1));
    EXPECT_TRUE(s.slow(2));
    EXPECT_FALSE(s.slow(3));
}

TEST(SlowWindows, AWindowWithoutAFlightHasLanded) {
    SlowWindows s;
    EXPECT_TRUE(s.landed(1, kBefore, 0));
    EXPECT_FALSE(s.in_flight(1));
}

TEST(SlowWindows, AMoveIsInFlightUntilTheRectIsTheRequest) {
    SlowWindows s;
    const std::array<WindowId, 1> ids{1};
    s.batch_took(ids, 50);
    s.posted(1, kRequest, kBefore, 1000);
    EXPECT_TRUE(s.in_flight(1));
    EXPECT_FALSE(s.landed(1, kBefore, 1010));
    EXPECT_TRUE(s.in_flight(1));
    EXPECT_TRUE(s.landed(1, kRequest, 1050));
    EXPECT_FALSE(s.in_flight(1));
    EXPECT_TRUE(s.slow(1));  // it took 50 ms
}

TEST(SlowWindows, AnyChangeOfTheRectLands) {
    SlowWindows s;
    s.posted(1, kRequest, kBefore, 1000);
    EXPECT_TRUE(s.landed(1, Rect{0, 0, 90, 100}, 1030));  // corrected by the app
}

TEST(SlowWindows, AnUnchangedRectLandsAfterTheTimeout) {
    SlowWindows s;
    s.posted(1, kRequest, kBefore, 1000);
    EXPECT_FALSE(s.landed(1, kBefore, 1000 + SlowWindows::kLandTimeoutMs - 1));
    EXPECT_TRUE(s.landed(1, kBefore, 1000 + SlowWindows::kLandTimeoutMs));
}

TEST(SlowWindows, AQuickLandingMakesTheWindowFastAgain) {
    SlowWindows s;
    const std::array<WindowId, 1> ids{1};
    s.batch_took(ids, 50);
    s.posted(1, kRequest, kBefore, 1000);
    EXPECT_TRUE(s.landed(1, kRequest, 1000 + SlowWindows::kQuickMs));
    EXPECT_FALSE(s.slow(1));
}

TEST(SlowWindows, ATimeoutKeepsTheWindowSlow) {
    SlowWindows s;
    const std::array<WindowId, 1> ids{1};
    s.batch_took(ids, 50);
    s.posted(1, kRequest, kBefore, 1000);
    EXPECT_TRUE(s.landed(1, kBefore, 1000 + SlowWindows::kLandTimeoutMs));
    EXPECT_TRUE(s.slow(1));
}

TEST(SlowWindows, OnlyTheNewestRequestWaits) {
    SlowWindows s;
    EXPECT_FALSE(s.waiting(1));
    EXPECT_FALSE(s.take_waiting(1).has_value());
    s.wait(1, kBefore);
    s.wait(1, kRequest);
    EXPECT_TRUE(s.waiting(1));
    EXPECT_EQ(s.take_waiting(1), kRequest);
    EXPECT_FALSE(s.waiting(1));
}

}  // namespace
