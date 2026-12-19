// ElevatedNotice: when Magnetic Borders asks the settings app to show the notice for apps running as administrator
// (ENG-110 to ENG-115).
#include <gtest/gtest.h>

#include <set>
#include <string>
#include <vector>

#include "app/elevated_notice.hpp"

using namespace mb;

namespace {

struct FakeElevation : Elevation {
    bool self{false};
    std::set<WindowId> elevated;
    std::optional<std::int64_t> dismissed_at;
    std::int64_t now{1'800'000'000};
    bool can_show{true};
    int self_reads{0};
    int shows{0};
    bool self_elevated() override {
        ++self_reads;
        return self;
    }
    bool is_elevated(WindowId id) override { return elevated.contains(id); }
    std::optional<std::int64_t> notice_dismissed_at() override { return dismissed_at; }
    std::int64_t now_seconds() override { return now; }
    bool show_notice() override {
        ++shows;
        return can_show;
    }
};

struct Lines : Log {
    std::vector<std::string> lines;
    void info(std::string_view msg) override { lines.emplace_back(msg); }
    void debug(std::string_view msg) override { lines.emplace_back(msg); }
};

struct NoticeTest : ::testing::Test {
    FakeElevation elevation;
    Lines log;
    ElevatedNotice notice{elevation, log};
    std::vector<WindowId> ids{1, 2};
};

}  // namespace

TEST_F(NoticeTest, ShowsWhenAWindowBelongsToAnAppRunningAsAdministrator) {  // ENG-110, ENG-114
    elevation.elevated = {2};
    EXPECT_TRUE(notice.check(ids));
    EXPECT_EQ(elevation.shows, 1);
    EXPECT_TRUE(notice.shown());
    ASSERT_EQ(log.lines.size(), 1u);
    EXPECT_EQ(log.lines[0], "elevated window id=2 notice shown");
}

TEST_F(NoticeTest, StaysQuietWhenNoWindowIsElevated) {  // ENG-110
    EXPECT_FALSE(notice.check(ids));
    EXPECT_FALSE(notice.check({}));
    EXPECT_EQ(elevation.shows, 0);
    EXPECT_FALSE(notice.shown());
    EXPECT_TRUE(log.lines.empty());
}

TEST_F(NoticeTest, ShowsAtMostOncePerRun) {  // ENG-111
    elevation.elevated = {1};
    EXPECT_TRUE(notice.check(ids));
    EXPECT_FALSE(notice.check(ids));
    EXPECT_EQ(elevation.shows, 1);
}

TEST_F(NoticeTest, NeverShowsWhenMagneticBordersRunsAsAdministrator) {  // ENG-110
    elevation.self = true;
    elevation.elevated = {1};
    EXPECT_FALSE(notice.check(ids));
    EXPECT_FALSE(notice.check(ids));
    EXPECT_EQ(elevation.shows, 0);
    EXPECT_EQ(elevation.self_reads, 1);  // read once: it cannot change while the process runs
}

TEST_F(NoticeTest, NeverShowsWhenTurnedOff) {  // ENG-112
    elevation.elevated = {1};
    notice.set_enabled(false);
    EXPECT_FALSE(notice.check(ids));
    EXPECT_EQ(elevation.shows, 0);
    notice.set_enabled(true);
    EXPECT_TRUE(notice.check(ids));
}

TEST_F(NoticeTest, DontShowAgainKeepsItQuietFor30Days) {  // ENG-113
    elevation.elevated = {1};
    elevation.dismissed_at = elevation.now - ElevatedNotice::kDismissSeconds + 1;
    EXPECT_FALSE(notice.check(ids));
    EXPECT_EQ(elevation.shows, 0);
    ASSERT_EQ(log.lines.size(), 1u);
    EXPECT_EQ(log.lines[0], "elevated window id=1 notice dismissed");
    EXPECT_FALSE(notice.check(ids));  // and does not look again in this run (ENG-111)
    EXPECT_EQ(log.lines.size(), 1u);
}

TEST_F(NoticeTest, ShowsAgain30DaysAfterDontShowAgain) {  // ENG-113
    elevation.elevated = {1};
    elevation.dismissed_at = elevation.now - ElevatedNotice::kDismissSeconds;
    EXPECT_TRUE(notice.check(ids));
}

TEST_F(NoticeTest, ReportsWhenTheSettingsAppCannotBeStarted) {  // ENG-114, ENG-115
    elevation.elevated = {1};
    elevation.can_show = false;
    EXPECT_FALSE(notice.check(ids));
    ASSERT_EQ(log.lines.size(), 1u);
    EXPECT_EQ(log.lines[0], "elevated window id=1 notice not shown: settings app not found");
    EXPECT_FALSE(notice.check(ids));  // once per run, even when it failed
    EXPECT_EQ(elevation.shows, 1);
}
