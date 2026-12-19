// GoogleTest cases for parse_settings and handle_pipe_request.
#include <gtest/gtest.h>

#include <nlohmann/json.hpp>

#include "app/pipe_protocol.hpp"
#include "app/settings.hpp"

using namespace mb;

TEST(Settings, EmptyObjectGivesDefaults) {
    const auto s = parse_settings("{}");
    ASSERT_TRUE(s);
    EXPECT_EQ(*s, Settings{});
    EXPECT_EQ(s->coupling_tolerance_px, 12);
    EXPECT_EQ(s->attraction_distance_px, 16);
    EXPECT_TRUE(s->enabled);
}

TEST(Settings, FullFile) {
    const auto s = parse_settings(
        R"({"schema":1,"enabled":false,"coupling":{"enabled":false,"tolerance_px":0},
        "attraction":{"enabled":false,"distance_px":40},"excluded_apps":["b.exe","a.exe"],"extra":1})");
    ASSERT_TRUE(s);
    EXPECT_FALSE(s->enabled);
    EXPECT_FALSE(s->coupling_enabled);
    EXPECT_EQ(s->coupling_tolerance_px, 0);
    EXPECT_FALSE(s->attraction_enabled);
    EXPECT_EQ(s->attraction_distance_px, 40);
    EXPECT_EQ(s->excluded_apps, (std::vector<std::string>{"b.exe", "a.exe"}));
}

TEST(Settings, PartialFileKeepsDefaultsForMissingKeys) {
    const auto s = parse_settings(R"({"coupling":{"tolerance_px":30}})");
    ASSERT_TRUE(s);
    EXPECT_TRUE(s->coupling_enabled);
    EXPECT_EQ(s->coupling_tolerance_px, 30);
    EXPECT_TRUE(s->enabled);
}

TEST(Settings, ClampsAndIgnoresWrongTypes) {
    const auto s = parse_settings(
        R"({"coupling":{"tolerance_px":500},"attraction":{"distance_px":-5},"enabled":"yes","excluded_apps":[1,"",  "x.exe"]})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->coupling_tolerance_px, 64);
    EXPECT_EQ(s->attraction_distance_px, 0);
    EXPECT_TRUE(s->enabled);
    EXPECT_EQ(s->excluded_apps, (std::vector<std::string>{"x.exe"}));
}

TEST(Settings, LoggingVerbose) {  // CFG-019
    EXPECT_FALSE(parse_settings("{}")->logging_verbose);
    EXPECT_TRUE(parse_settings(R"({"logging":{"verbose":true}})")->logging_verbose);
    EXPECT_FALSE(parse_settings(R"({"logging":{"verbose":"yes"}})")->logging_verbose);
    EXPECT_FALSE(parse_settings(R"({"logging":true})")->logging_verbose);
}

TEST(Settings, BadJsonIsRejectedSoCallerKeepsPrevious) {
    EXPECT_FALSE(parse_settings(""));
    EXPECT_FALSE(parse_settings("{ not json"));
    EXPECT_FALSE(parse_settings("[1,2]"));
}

TEST(Settings, BomIsTolerated) { EXPECT_TRUE(parse_settings("\xEF\xBB\xBF{}")); }

TEST(Settings, CouplingActiveRule) {
    Settings s;
    EXPECT_TRUE(s.coupling_active());
    s.coupling_enabled = false;
    EXPECT_FALSE(s.coupling_active());
    s.coupling_enabled = true;
    s.enabled = false;
    EXPECT_FALSE(s.coupling_active());
}

TEST(Settings, WithEnabledPreservesUnknownKeys) {
    const std::string in =
        R"({"schema":1,"enabled":true,"future":{"a":[1,2,{"b":null}]},"coupling":{"enabled":true,"tolerance_px":12,"x":"y"},"zzz":"last"})";
    const auto out = with_enabled(in, false);
    ASSERT_TRUE(out);
    const auto j = nlohmann::json::parse(*out);
    auto expected = nlohmann::json::parse(in);
    expected["enabled"] = false;
    EXPECT_EQ(j, expected);
    const auto back = with_enabled(*out, true);
    ASSERT_TRUE(back);
    EXPECT_EQ(nlohmann::json::parse(*back), nlohmann::json::parse(in));
}

TEST(Settings, WithEnabledAddsKeyAndRejectsNonObjects) {
    const auto added = with_enabled(R"({"keep":1})", false);
    ASSERT_TRUE(added);
    EXPECT_EQ(nlohmann::json::parse(*added),
              nlohmann::json::parse(R"({"keep":1,"enabled":false})"));
    const auto fresh = with_enabled("  ", false);
    ASSERT_TRUE(fresh);
    EXPECT_EQ(nlohmann::json::parse(*fresh), nlohmann::json::parse(R"({"enabled":false})"));
    EXPECT_FALSE(with_enabled("[1]", true));
    EXPECT_FALSE(with_enabled("{ broken", true));
}

namespace {
EngineStatus sample() {
    EngineStatus st;
    st.pid = 1234;
    st.drags = 17;
    st.coupled_drags = 9;
    st.uptime_s = 360;
    return st;
}
}  // namespace

TEST(Pipe, StatusExactShape) {
    const auto r = handle_pipe_request(R"({"cmd":"status"})", sample());
    EXPECT_EQ(r.action, PipeAction::None);
    EXPECT_EQ(
        r.line,
        std::string(R"({"ok":true,"engine":"cpp","version":")") + std::string(kVersion) +
            R"(","pid":1234,"enabled":true,)"
            R"("coupling":{"enabled":true,"tolerance_px":12},"drags":17,"coupled_drags":9,"uptime_s":360})");
}

TEST(Pipe, Commands) {
    const auto st = sample();
    auto r = handle_pipe_request(R"({"cmd":"reload"})", st);
    EXPECT_EQ(r.line, R"({"ok":true})");
    EXPECT_EQ(r.action, PipeAction::Reload);
    r = handle_pipe_request(R"({"cmd":"quit"})", st);
    EXPECT_EQ(r.line, R"({"ok":true})");
    EXPECT_EQ(r.action, PipeAction::Quit);
}

TEST(Pipe, UnknownAndMalformed) {
    for (const char* req : {R"({"cmd":"dance"})", R"({"cmd":"pause"})", R"({"cmd":"resume"})",
                            "garbage", "{}", R"({"cmd":5})", "[]"}) {
        const auto r = handle_pipe_request(req, sample());
        EXPECT_EQ(r.line, R"({"ok":false,"error":"unknown command"})") << req;
        EXPECT_EQ(r.action, PipeAction::None);
    }
}

TEST(Pipe, StatusReportsDisabledAndTolerance) {
    auto st = sample();
    st.settings.enabled = false;
    st.settings.coupling_tolerance_px = 20;
    const auto r = handle_pipe_request(R"({"cmd":"status"})", st);
    const auto j = nlohmann::json::parse(r.line);
    EXPECT_TRUE(j["ok"].get<bool>());
    EXPECT_FALSE(j["enabled"].get<bool>());
    EXPECT_EQ(j["coupling"]["tolerance_px"].get<int>(), 20);
}

TEST(Settings, NonNumericPixelValuesFallBackToDefaults) {
    const auto s = parse_settings(R"({"coupling":{"tolerance_px":"wide"},"attraction":[1]})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->coupling_tolerance_px, 12);
    EXPECT_EQ(s->attraction_distance_px, 16);
}

TEST(Settings, AttractionKeysHaveDefaults) {  // CFG-005, CFG-006, CFG-015 to CFG-018
    const Settings s;
    EXPECT_TRUE(s.attraction_enabled);
    EXPECT_EQ(s.attraction_distance_px, 16);
    EXPECT_EQ(s.attraction_breakaway_px, 24);
    EXPECT_EQ(s.attraction_max_speed, 600);
    EXPECT_TRUE(s.attraction_screen_edges);
    EXPECT_TRUE(s.attraction_windows);
    EXPECT_FALSE(s.attraction_grab_and_move);
    EXPECT_EQ(*parse_settings("{}"), s);
}

TEST(Settings, ParsesTheElevatedAppsWarning) {  // CFG-027
    EXPECT_TRUE(Settings{}.warn_elevated_apps);
    auto s = parse_settings(R"({"warnings":{"elevated_apps":false}})");
    ASSERT_TRUE(s);
    EXPECT_FALSE(s->warn_elevated_apps);
    s = parse_settings(R"({"warnings":{"elevated_apps":"no"}})");
    ASSERT_TRUE(s);
    EXPECT_TRUE(s->warn_elevated_apps);  // CFG-010: the wrong type falls back to the default
}

TEST(Settings, ParsesTheGrabAndMoveSwitch) {  // CFG-026
    auto s = parse_settings(R"({"attraction":{"grab_and_move":true}})");
    ASSERT_TRUE(s);
    EXPECT_TRUE(s->attraction_grab_and_move);
    s = parse_settings(R"({"attraction":{"grab_and_move":1}})");
    ASSERT_TRUE(s);
    EXPECT_FALSE(s->attraction_grab_and_move);  // CFG-010: the wrong type falls back to the default
}

TEST(Settings, ParsesTheAttractionObject) {  // CFG-015 to CFG-018
    const auto s = parse_settings(
        R"({"attraction":{"enabled":false,"distance_px":8,"breakaway_px":40,"max_speed":1200,"screen_edges":false,"windows":false}})");
    ASSERT_TRUE(s);
    EXPECT_FALSE(s->attraction_enabled);
    EXPECT_EQ(s->attraction_distance_px, 8);
    EXPECT_EQ(s->attraction_breakaway_px, 40);
    EXPECT_EQ(s->attraction_max_speed, 1200);
    EXPECT_FALSE(s->attraction_screen_edges);
    EXPECT_FALSE(s->attraction_windows);
}

TEST(Settings, AttractionValuesAreClampedPerKey) {  // CFG-011
    auto s = parse_settings(
        R"({"attraction":{"distance_px":500,"breakaway_px":500,"max_speed":99999}})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->attraction_distance_px, 64);
    EXPECT_EQ(s->attraction_breakaway_px, 128);
    EXPECT_EQ(s->attraction_max_speed, 5000);
    s = parse_settings(R"({"attraction":{"distance_px":-1,"breakaway_px":-1,"max_speed":5}})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->attraction_distance_px, 0);
    EXPECT_EQ(s->attraction_breakaway_px, 0);
    EXPECT_EQ(s->attraction_max_speed, 100);
    s = parse_settings(R"({"coupling":{"tolerance_px":100}})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->coupling_tolerance_px, 64);
}

TEST(Settings, IllTypedAttractionValuesFallBackToDefaults) {
    const auto s = parse_settings(
        R"({"attraction":{"breakaway_px":"far","max_speed":null,"screen_edges":1,"windows":"yes"}})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->attraction_breakaway_px, 24);
    EXPECT_EQ(s->attraction_max_speed, 600);
    EXPECT_TRUE(s->attraction_screen_edges);
    EXPECT_TRUE(s->attraction_windows);
}

TEST(Settings, FractionalNumbersRoundHalvesAwayFromZero) {  // CFG-024
    const auto s = parse_settings(
        R"({"coupling":{"tolerance_px":12.5},"attraction":{"distance_px":3.2,"max_speed":99.5}})");
    ASSERT_TRUE(s);
    EXPECT_EQ(s->coupling_tolerance_px, 13);
    EXPECT_EQ(s->attraction_distance_px, 3);
    EXPECT_EQ(s->attraction_max_speed, 100);
}

TEST(Settings, AttractionActiveRule) {  // SNAP-001
    Settings s;
    EXPECT_TRUE(s.attraction_active());
    s.attraction_enabled = false;
    EXPECT_FALSE(s.attraction_active());
    s.attraction_enabled = true;
    s.enabled = false;
    EXPECT_FALSE(s.attraction_active());
}
