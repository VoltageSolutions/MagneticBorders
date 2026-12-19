// GoogleTest cases for the Win32 adapters and the host settings file helpers (Windows only).
// LOCALAPPDATA points at a temporary folder for the whole run, so no test touches the user's data.
#include <aclapi.h>
#include <gtest/gtest.h>
#include <sddl.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <optional>
#include <sstream>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include "app/settings.hpp"
#include "host/settings.hpp"
#include "win32/elevation.hpp"
#include "win32/file_log.hpp"
#include "win32/message_window.hpp"
#include "win32/paths.hpp"
#include "win32/pipe_server.hpp"
#include "win32/pointer_hook.hpp"
#include "win32/settings_watcher.hpp"
#include "win32/system_adapters.hpp"
#include "win32/system_diagnostics.hpp"
#include "win32/tray_icon.hpp"
#include "win32/win32_event_source.hpp"
#include "win32/win32_inventory.hpp"
#include "win32/win32_mover.hpp"
#include "win32/win_common.hpp"

using namespace mb;
namespace fs = std::filesystem;

namespace {

/// Redirects LOCALAPPDATA to a temporary folder and removes it afterwards.
class TempDataEnvironment final : public ::testing::Environment {
public:
    void SetUp() override {
        root_ = fs::temp_directory_path() / ("mb-tests-" + std::to_string(GetCurrentProcessId()));
        fs::create_directories(root_);
        SetEnvironmentVariableW(L"LOCALAPPDATA", root_.c_str());
    }
    void TearDown() override {
        std::error_code ec;
        fs::remove_all(root_, ec);
    }

private:
    fs::path root_;
};

// gtest takes ownership of the environment.
// NOLINTNEXTLINE(cppcoreguidelines-owning-memory,bugprone-throwing-static-initialization): registered once at start-up.
const auto* const kEnvironment = ::testing::AddGlobalTestEnvironment(new TempDataEnvironment);

/// Runs the message loop until done() is true or the limit passes.
template <class Done>
bool pump_until(Done done, std::chrono::milliseconds limit = std::chrono::milliseconds(3000)) {
    const auto end = std::chrono::steady_clock::now() + limit;
    while (!done()) {
        if (std::chrono::steady_clock::now() > end) return false;
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        MsgWaitForMultipleObjects(0, nullptr, FALSE, 20, QS_ALLINPUT);
    }
    return true;
}

/// Window message handler that records every message id.
struct Recorder final : win32::MessageHandler {
    std::vector<UINT> seen;
    LRESULT on_message(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) override {
        seen.push_back(msg);
        return DefWindowProcW(hwnd, msg, wp, lp);
    }
    [[nodiscard]] bool saw(UINT msg) const { return std::ranges::find(seen, msg) != seen.end(); }
};

struct TimerSink final : TimerEvents {
    std::vector<TimerKind> fired;
    void on_timer(TimerKind kind) override { fired.push_back(kind); }
};

struct NullEvents final : DragEvents {
    void on_move_size_start(WindowId) override {}
    void on_location_change(WindowId) override {}
    void on_move_size_end(WindowId) override {}
};

std::string slurp(const fs::path& p) {
    std::ifstream in(p, std::ios::binary);
    std::ostringstream ss;
    ss << in.rdbuf();
    return ss.str();
}

}  // namespace

TEST(Win32Registry, ExcludedExecutablesAreMatchedCaseInsensitively) {
    win32::WindowRegistry registry({L"First.exe"});
    EXPECT_TRUE(registry.is_excluded_exe(L"FIRST.EXE"));
    EXPECT_FALSE(registry.is_excluded_exe(L"other.exe"));
    registry.set_excluded({L"Other.exe"});
    EXPECT_FALSE(registry.is_excluded_exe(L"first.exe"));
    EXPECT_TRUE(registry.is_excluded_exe(L"other.EXE"));
}

TEST(Win32Registry, RemembersOffsetsAndBans) {
    win32::WindowRegistry registry({});
    EXPECT_FALSE(registry.offsets(7));
    registry.remember_offsets(7, {-7, 0, 7, 7});
    ASSERT_TRUE(registry.offsets(7));
    EXPECT_EQ(registry.offsets(7)->l, -7);
    EXPECT_FALSE(registry.banned(7));
    registry.ban(7);
    EXPECT_TRUE(registry.banned(7));
}

TEST(Win32Handles, UniqueHandleOwnsAndMoves) {
    win32::UniqueHandle a{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    EXPECT_TRUE(static_cast<bool>(a));
    win32::UniqueHandle b{std::move(a)};
    // NOLINTNEXTLINE(bugprone-use-after-move): a moved-from handle is documented to be empty.
    EXPECT_FALSE(static_cast<bool>(a));
    EXPECT_TRUE(static_cast<bool>(b));
    win32::UniqueHandle c;
    c = std::move(b);
    EXPECT_TRUE(static_cast<bool>(c));
    c.reset();
    EXPECT_FALSE(static_cast<bool>(c));
    EXPECT_EQ(c.get(), nullptr);
}

TEST(Win32Handles, UniqueWinEventHookMovesAndResets) {
    win32::UniqueWinEventHook empty;
    EXPECT_FALSE(static_cast<bool>(empty));
    win32::UniqueWinEventHook hook{SetWinEventHook(
        EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr,
        [](HWINEVENTHOOK, DWORD, HWND, LONG, LONG, DWORD, DWORD) {}, 0, 0, WINEVENT_OUTOFCONTEXT)};
    EXPECT_TRUE(static_cast<bool>(hook));
    win32::UniqueWinEventHook moved{std::move(hook)};
    EXPECT_TRUE(static_cast<bool>(moved));
    moved.reset();
    EXPECT_FALSE(static_cast<bool>(moved));
}

TEST(Win32Paths, Utf8RoundTrip) {
    const std::string text = "M\xC3\xBCll \xE6\x97\xA5\xE6\x9C\xAC.exe";
    const std::wstring wide = win32::utf8_to_wide(text);
    EXPECT_EQ(wide, L"Müll 日本.exe");
    EXPECT_EQ(win32::wide_to_utf8(wide), text);
    EXPECT_TRUE(win32::utf8_to_wide("").empty());
    EXPECT_TRUE(win32::wide_to_utf8(L"").empty());
}

TEST(Win32Paths, DataFolderLivesUnderLocalAppData) {
    const auto dir = win32::data_dir();
    EXPECT_TRUE(fs::is_directory(dir));
    EXPECT_EQ(dir.filename(), fs::path(L"MagneticBorders"));
    EXPECT_EQ(win32::settings_path(), dir / L"settings.json");
    const auto log = win32::log_path("cpp");
    EXPECT_EQ(log.filename(), fs::path(L"cpp.log"));
    EXPECT_TRUE(fs::is_directory(log.parent_path()));
}

TEST(Win32Paths, ExecutablePathExists) { EXPECT_TRUE(fs::exists(win32::exe_path())); }

TEST(Win32Paths, SettingsAppIsNotLaunchedWhenMissing) {
    // The test executables never have the settings app beside them, so this checks the missing case.
    ASSERT_FALSE(win32::find_settings_app())
        << "a settings app was found next to the test executable";
    EXPECT_FALSE(win32::launch_settings_app(nullptr));
}

TEST(HostSettingsFile, MissingFileReadsAsNothing) {
    std::error_code ec;
    fs::remove(win32::settings_path(), ec);
    EXPECT_FALSE(host::read_settings_file());
}

TEST(HostSettingsFile, WriteReplacesAtomicallyAndReadsBack) {
    ASSERT_TRUE(host::write_settings_file(R"({"enabled":false})"));
    ASSERT_TRUE(host::write_settings_file(R"({"enabled":true,"coupling":{"tolerance_px":20}})"));
    const auto text = host::read_settings_file();
    ASSERT_TRUE(text);
    const auto parsed = parse_settings(*text);
    ASSERT_TRUE(parsed);
    EXPECT_TRUE(parsed->enabled);
    EXPECT_EQ(parsed->coupling_tolerance_px, 20);
    EXPECT_FALSE(fs::exists(win32::settings_path().wstring() + L".tmp"));
}

TEST(Win32FileLog, WritesTimestampedLinesAndHonoursDebugFlag) {
    const auto file = win32::data_dir() / L"test-a.log";
    std::error_code ec;
    fs::remove(file, ec);
    {
        win32::FileLog log(file, false, false);
        log.info("hello");
        log.debug("hidden");
        log.warn("careful");
    }
    {
        win32::FileLog log(file, false, true);
        log.debug("shown");
    }
    const auto text = slurp(file);
    EXPECT_NE(text.find(" hello\n"), std::string::npos);
    EXPECT_NE(text.find("WARNING: careful"), std::string::npos);
    EXPECT_EQ(text.find("hidden"), std::string::npos);
    EXPECT_NE(text.find("shown"), std::string::npos);
}

TEST(Win32FileLog, TruncatesFilesOverOneMegabyte) {
    const auto file = win32::data_dir() / L"test-b.log";
    {
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        out << std::string(1024 * 1024 + 10, 'x');
    }
    {
        win32::FileLog log(file, true, false);
        log.info("fresh");
    }
    EXPECT_LT(fs::file_size(file), 1024u);
}

TEST(Win32FileLog, DebugOutputCanBeSwitchedWhileRunning) {  // ENG-008
    const auto file = win32::data_dir() / L"test-c.log";
    std::error_code ec;
    fs::remove(file, ec);
    {
        win32::FileLog log(file, false, false);
        log.debug("before");
        log.set_debug(true);
        EXPECT_TRUE(log.debug_enabled());
        log.debug("during");
        log.set_debug(false);
        log.debug("after");
    }
    const auto text = slurp(file);
    EXPECT_EQ(text.find("before"), std::string::npos);
    EXPECT_NE(text.find("during"), std::string::npos);
    EXPECT_EQ(text.find("after"), std::string::npos);
}

TEST(Win32FileLog, RollsOverToDotOneWhenItGrowsPastTheLimit) {  // ENG-054
    const auto file = win32::data_dir() / L"test-d.log";
    auto old = file;
    old += L".1";
    std::error_code ec;
    fs::remove(file, ec);
    fs::remove(old, ec);
    {
        win32::FileLog log(file, false, false, 200);
        for (int i = 0; i < 10; ++i)
            log.info("line " + std::to_string(i) + " " + std::string(20, 'x'));
    }
    ASSERT_TRUE(fs::exists(old));
    EXPECT_LT(fs::file_size(file), 200u);
    EXPECT_LT(fs::file_size(old), 260u);
    EXPECT_NE(slurp(file).find("line 9"), std::string::npos);
    fs::remove(old, ec);
}

TEST(Win32System, SteadyClockNeverGoesBackwards) {
    win32::SteadyClock clock;
    const auto a = clock.now_ms();
    std::this_thread::sleep_for(std::chrono::milliseconds(5));
    EXPECT_GE(clock.now_ms(), a);
}

TEST(Win32System, ConsoleLogPrintsOnlyEnabledDebugLines) {
    win32::ConsoleLog quiet;
    quiet.info("console info");
    quiet.debug("not printed");
    win32::ConsoleLog loud(true);
    loud.debug("console debug");
    SUCCEED();
}

TEST(Win32Timer, FiresOneShotTimersOnTheMessageLoop) {
    TimerSink sink;
    win32::Win32Timer timer;
    timer.set_sink(sink);
    timer.arm(TimerKind::Flush, 1);
    timer.arm(TimerKind::Flush, 5);  // re-arming replaces the pending timer
    timer.arm(TimerKind::Verify, 1);
    ASSERT_TRUE(pump_until([&] { return sink.fired.size() >= 2; }));
    EXPECT_EQ(std::ranges::count(sink.fired, TimerKind::Flush), 1);
    EXPECT_EQ(std::ranges::count(sink.fired, TimerKind::Verify), 1);
}

TEST(Win32Timer, TheToolEndTimerHasItsOwnSlot) {  // SNAP-102
    TimerSink sink;
    win32::Win32Timer timer;
    timer.set_sink(sink);
    timer.arm(TimerKind::ToolEnd, 1);
    timer.arm(TimerKind::Settle, 1);
    ASSERT_TRUE(pump_until([&] { return sink.fired.size() >= 2; }));
    EXPECT_EQ(std::ranges::count(sink.fired, TimerKind::ToolEnd), 1);
    EXPECT_EQ(std::ranges::count(sink.fired, TimerKind::Settle), 1);
}

TEST(Win32Timer, CancelAllStopsPendingTimers) {
    TimerSink sink;
    win32::Win32Timer timer;
    timer.set_sink(sink);
    timer.arm(TimerKind::Settle, 1);
    timer.cancel_all();
    EXPECT_FALSE(pump_until([&] { return !sink.fired.empty(); }, std::chrono::milliseconds(100)));
}

TEST(Win32Timer, OnlyOneInstancePerThread) {
    win32::Win32Timer first;
    EXPECT_THROW(win32::Win32Timer second, std::logic_error);
}

TEST(Win32EventSource, InstallsHooksAndAllowsOnlyOnePerThread) {
    NullEvents events;
    win32::WinEventSource source{events};
    EXPECT_THROW(win32::WinEventSource second{events}, std::logic_error);
}

namespace {
/// A visible top-level popup of window class `cls` (registered on first use) at `r`, destroyed with the object.
class PopupWindow {
public:
    PopupWindow(const wchar_t* cls, const RECT& r, DWORD ex_style)
        : hwnd_(create(cls, r, ex_style)) {}
    ~PopupWindow() {
        if (hwnd_) DestroyWindow(hwnd_);
    }
    PopupWindow(const PopupWindow&) = delete;
    PopupWindow& operator=(const PopupWindow&) = delete;
    PopupWindow(PopupWindow&&) = delete;
    PopupWindow& operator=(PopupWindow&&) = delete;
    [[nodiscard]] HWND hwnd() const { return hwnd_; }

private:
    static HWND create(const wchar_t* cls, const RECT& r, DWORD ex_style) {
        WNDCLASSEXW wc{};
        wc.cbSize = sizeof(wc);
        wc.lpfnWndProc = DefWindowProcW;
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.lpszClassName = cls;
        RegisterClassExW(&wc);  // fails harmlessly when the class exists
        return CreateWindowExW(ex_style, cls, L"MB tool overlay test", WS_POPUP | WS_VISIBLE,
                               r.left, r.top, r.right - r.left, r.bottom - r.top, nullptr, nullptr,
                               GetModuleHandleW(nullptr), nullptr);
    }
    HWND hwnd_;
};

constexpr DWORD kOverlayStyle = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
}  // namespace

TEST(Win32ToolOverlay, OnlyTheGrabAndMoveOverlayClassesAreOverlays) {  // SNAP-100
    const RECT r{120, 140, 420, 340};
    const PopupWindow move{L"GrabAndMove_Overlay", r, kOverlayStyle};
    const PopupWindow fill{L"GrabAndMove_ResizeFill", r, kOverlayStyle};
    const PopupWindow border{L"GrabAndMove_ResizeBorder", r, kOverlayStyle};
    const PopupWindow other{L"GrabAndMove_MsgWnd", r, 0};
    ASSERT_TRUE(move.hwnd() && fill.hwnd() && border.hwnd() && other.hwnd());
    EXPECT_TRUE(win32::is_tool_overlay(move.hwnd()));
    EXPECT_TRUE(win32::is_tool_overlay(fill.hwnd()));
    EXPECT_TRUE(win32::is_tool_overlay(border.hwnd()));
    EXPECT_FALSE(win32::is_tool_overlay(other.hwnd()));
    EXPECT_FALSE(win32::is_tool_overlay(nullptr));
}

TEST(Win32ToolOverlay, TheTargetIsTheWindowUnderTheOverlay) {  // SNAP-100
    const RECT r{131, 151, 431, 351};
    const PopupWindow target{L"MbToolTarget", r, 0};
    const PopupWindow overlay{L"GrabAndMove_Overlay", r, kOverlayStyle};
    ASSERT_TRUE(target.hwnd() && overlay.hwnd());
    // The cursor is far away: the window whose rectangle equals the overlay's wins.
    EXPECT_EQ(win32::find_tool_target(overlay.hwnd(), POINT{-30000, -30000}), target.hwnd());
}

TEST(Win32ToolOverlay, WithoutAMatchingWindowTheTargetIsTheWindowUnderTheCursor) {  // SNAP-100
    const PopupWindow target{L"MbToolTarget", RECT{143, 163, 443, 363}, 0};
    const PopupWindow overlay{L"GrabAndMove_Overlay", RECT{150, 170, 460, 380}, kOverlayStyle};
    ASSERT_TRUE(target.hwnd() && overlay.hwnd());
    // Topmost, so no other window on the desktop is above it at the cursor.
    SetWindowPos(target.hwnd(), HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    EXPECT_EQ(win32::find_tool_target(overlay.hwnd(), POINT{300, 300}), target.hwnd());
    EXPECT_EQ(win32::find_tool_target(nullptr, POINT{300, 300}), nullptr);
}

TEST(Win32Elevation, AWindowOfThisProcessIsElevatedExactlyWhenThisProcessIs) {  // ENG-110, ENG-116
    const PopupWindow own{L"MbElevationTest", RECT{160, 160, 260, 260}, 0};
    ASSERT_TRUE(own.hwnd());
    win32::Win32Elevation elevation;
    EXPECT_EQ(elevation.is_elevated(win32::to_id(own.hwnd())), elevation.self_elevated());
    EXPECT_EQ(elevation.self_elevated(), win32::process_elevated(GetCurrentProcess()));
    EXPECT_FALSE(win32::window_elevated(nullptr));
    EXPECT_FALSE(win32::process_elevated(nullptr));
}

TEST(Win32Elevation, ReadsWhenTheNoticeWasDismissed) {  // ENG-113
    // A leaf key next to the real one, so deleting it leaves nothing behind.
    const std::wstring key =
        LR"(SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\MagneticBorders.IntegrationTest)";
    RegDeleteKeyW(HKEY_CURRENT_USER, key.c_str());
    win32::Win32Elevation elevation{key};
    EXPECT_FALSE(elevation.notice_dismissed_at().has_value());
    const std::uint64_t at = 1'700'000'000;
    ASSERT_EQ(RegSetKeyValueW(HKEY_CURRENT_USER, key.c_str(), nullptr, REG_QWORD, &at, sizeof(at)),
              ERROR_SUCCESS);
    EXPECT_EQ(elevation.notice_dismissed_at(), 1'700'000'000);
    EXPECT_GT(elevation.now_seconds(), 1'700'000'000);
    EXPECT_EQ(RegDeleteKeyW(HKEY_CURRENT_USER, key.c_str()), ERROR_SUCCESS);
}

TEST(Win32MessageWindow, DeliversPostedMessagesToTheHandler) {
    Recorder recorder;
    win32::MessageWindow window{recorder};
    ASSERT_NE(window.hwnd(), nullptr);
    PostMessageW(window.hwnd(), WM_APP + 5, 0, 0);
    EXPECT_TRUE(pump_until([&] { return recorder.saw(WM_APP + 5); }));
}

TEST(Win32TrayIcon, AddsUpdatesAndRemovesTheIcon) {
    Recorder recorder;
    win32::MessageWindow window{recorder};
    win32::TrayIcon tray{window.hwnd(), WM_APP + 6};
    tray.set_tooltip(L"before add is ignored");
    tray.add(L"Magnetic Borders tests");
    tray.set_tooltip(L"updated");
    tray.remove();
    tray.remove();
    SUCCEED();
}

TEST(Win32SettingsWatcher, PostsAMessageWhenTheFolderChanges) {
    Recorder recorder;
    win32::MessageWindow window{recorder};
    const auto dir = win32::data_dir() / L"watched";
    fs::create_directories(dir);
    win32::SettingsWatcher watcher{dir, window.hwnd(), WM_APP + 7};
    std::this_thread::sleep_for(std::chrono::milliseconds(100));
    std::ofstream(dir / L"settings.json") << "{}";
    EXPECT_TRUE(pump_until([&] { return recorder.saw(WM_APP + 7); }));
}

TEST(Win32SettingsWatcher, WarnsOnceAndRetriesWhenTheFolderCannotBeWatched) {  // CFG-030
    Recorder recorder;
    win32::MessageWindow window{recorder};
    const auto dir = win32::data_dir() / L"watched-later";
    std::error_code ec;
    fs::remove_all(dir, ec);
    std::atomic<int> warnings{0};
    win32::SettingsWatcher watcher{dir, window.hwnd(), WM_APP + 8,
                                   [&](const std::string& m) {
                                       if (m.starts_with("settings: could not watch")) ++warnings;
                                   },
                                   50};
    std::this_thread::sleep_for(std::chrono::milliseconds(200));
    EXPECT_EQ(warnings.load(), 1);
    fs::create_directories(dir);
    // Once the folder exists the watcher starts and posts once for changes it may have missed.
    EXPECT_TRUE(pump_until([&] { return recorder.saw(WM_APP + 8); }));
    fs::remove_all(dir,
                   ec);  // may fail while the watcher holds the folder; data_dir is a test folder
}

TEST(Win32Inventory, SnapshotOfTheDesktopHasAPositiveDpiScale) {
    win32::WindowRegistry registry({});
    win32::Win32Inventory inventory{registry};
    const auto desktop = win32::to_id(GetDesktopWindow());
    const Snapshot snap = inventory.snapshot(desktop);
    EXPECT_GT(snap.dpi_scale, 0.0);
    EXPECT_GT(snap.work_area.width(), 0);
    (void)inventory.frame_of(desktop);
    EXPECT_FALSE(win32::visual_frame(nullptr));
}

namespace {
/// A visible top-level window created on this thread under a DPI awareness context, destroyed with the object.
class DpiWindow {
public:
    explicit DpiWindow(DPI_AWARENESS_CONTEXT context) : hwnd_(create(context)) {}
    ~DpiWindow() {
        if (hwnd_) DestroyWindow(hwnd_);
    }
    DpiWindow(const DpiWindow&) = delete;
    DpiWindow& operator=(const DpiWindow&) = delete;
    DpiWindow(DpiWindow&&) = delete;
    DpiWindow& operator=(DpiWindow&&) = delete;
    [[nodiscard]] HWND hwnd() const { return hwnd_; }

private:
    static HWND create(DPI_AWARENESS_CONTEXT context) {
        const DPI_AWARENESS_CONTEXT previous = SetThreadDpiAwarenessContext(context);
        const HWND hwnd =
            CreateWindowExW(0, L"STATIC", L"dpi test", WS_POPUP | WS_VISIBLE, 100, 100, 300, 200,
                            nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (previous) SetThreadDpiAwarenessContext(previous);
        return hwnd;
    }
    HWND hwnd_;
};
}  // namespace

TEST(Win32Inventory, TheDpiScaleComesFromTheMonitorNotTheWindow) {  // X-02, RESIZE-014, SNAP-010
    // A DPI-unaware window reports 96 on any monitor. With its monitor at 144 dpi, distances must scale by 1.5.
    const DpiWindow window{DPI_AWARENESS_CONTEXT_UNAWARE};
    ASSERT_NE(window.hwnd(), nullptr);
    EXPECT_EQ(GetDpiForWindow(window.hwnd()), 96U);
    HMONITOR asked = nullptr;
    win32::WindowRegistry registry({});
    win32::Win32Inventory inventory{registry, nullptr, [&](HMONITOR m) {
                                        asked = m;
                                        return 144U;
                                    }};
    const Snapshot snap = inventory.snapshot(win32::to_id(window.hwnd()));
    EXPECT_DOUBLE_EQ(snap.dpi_scale, 1.5);
    EXPECT_EQ(asked, MonitorFromWindow(window.hwnd(), MONITOR_DEFAULTTONEAREST));
}

TEST(Win32Inventory, AnUnknownMonitorDpiScalesByOne) {
    const DpiWindow window{DPI_AWARENESS_CONTEXT_UNAWARE};
    win32::WindowRegistry registry({});
    win32::Win32Inventory inventory{registry, nullptr, [](HMONITOR) { return 0U; }};
    EXPECT_DOUBLE_EQ(inventory.snapshot(win32::to_id(window.hwnd())).dpi_scale, 1.0);
}

TEST(Win32Inventory, EveryKindOfWindowGetsItsMonitorsScale) {  // X-02 on the real display
    // On a scaled display (125 percent: 120 dpi) this tells the monitor's DPI from the window's: an unaware window
    // reports 96 and a system-aware one the system DPI. At 96 dpi, as on CI runners, all agree.
    win32::WindowRegistry registry({});
    win32::Win32Inventory inventory{registry};
    for (const DPI_AWARENESS_CONTEXT context :
         {DPI_AWARENESS_CONTEXT_UNAWARE, DPI_AWARENESS_CONTEXT_SYSTEM_AWARE,
          DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, DPI_AWARENESS_CONTEXT_UNAWARE_GDISCALED}) {
        const DpiWindow window{context};
        ASSERT_NE(window.hwnd(), nullptr);
        const UINT expected =
            win32::monitor_dpi(MonitorFromWindow(window.hwnd(), MONITOR_DEFAULTTONEAREST));
        ASSERT_GT(expected, 0U);
        EXPECT_DOUBLE_EQ(inventory.snapshot(win32::to_id(window.hwnd())).dpi_scale,
                         expected / 96.0);
    }
}

TEST(Win32Mover, SkipsUnknownBannedAndMovesOwnWindows) {
    win32::WindowRegistry registry({});
    win32::Win32Mover mover{registry};
    EXPECT_TRUE(mover.apply({}).empty());
    const std::vector<Move> unknown{{12345, {0, 0, 10, 10}}};
    EXPECT_TRUE(mover.apply(unknown).empty());

    Recorder recorder;
    win32::MessageWindow window{recorder};
    const WindowId id = win32::to_id(window.hwnd());
    registry.remember_offsets(id, {});
    const std::vector<Move> own{{id, {10, 10, 210, 110}}};
    (void)mover.apply(own);  // the frame read back depends on DWM; the call must not throw

    registry.ban(id);
    EXPECT_TRUE(mover.apply(own).empty());
}

/// Log that keeps every line, for the diagnostics tests.
struct CaptureLog final : Log {
    std::vector<std::string> lines;
    void info(std::string_view msg) override { lines.emplace_back(msg); }
    void debug(std::string_view msg) override { lines.emplace_back(msg); }
};

TEST(Win32Mover, DiagnosticsLogSkipsAndBatchLines) {
    win32::WindowRegistry registry({});
    CaptureLog log;
    win32::Win32Mover mover{registry, &log};
    const std::vector<Move> unknown{{12345, {0, 0, 10, 10}}};
    EXPECT_TRUE(mover.apply(unknown).empty());
    ASSERT_EQ(log.lines.size(), 1U);
    EXPECT_EQ(log.lines[0], "move: skipped hwnd=0x3039 reason=no-offsets");

    log.lines.clear();
    Recorder recorder;
    win32::MessageWindow window{recorder};
    const WindowId id = win32::to_id(window.hwnd());
    registry.remember_offsets(id, {});
    const std::vector<Move> own{{id, {10, 10, 210, 110}}};
    (void)mover.apply(own);
    EXPECT_TRUE(std::ranges::any_of(log.lines, [](const std::string& l) {
        return l.starts_with("move: batch windows=1 mode=");
    }));
}

TEST(Win32Inventory, DiagnosticsLogsCandidatesAndMoveResults) {
    win32::WindowRegistry registry({});
    CaptureLog log;
    win32::Win32Inventory inventory{registry, &log};
    const auto desktop = win32::to_id(GetDesktopWindow());
    (void)inventory.snapshot(desktop);
    EXPECT_TRUE(std::ranges::all_of(
        log.lines, [](const std::string& l) { return l.starts_with("diag: window id="); }));
    log.lines.clear();
    inventory.report_move_result(desktop, std::nullopt);
    ASSERT_EQ(log.lines.size(), 1U);
    EXPECT_TRUE(log.lines[0].starts_with("diag: move result id="));
    EXPECT_TRUE(log.lines[0].ends_with(" held=none"));
}

TEST(Win32SystemDiagnostics, ReportsSystemAndMonitorLines) {
    CaptureLog log;
    win32::log_system_diagnostics(log);
    ASSERT_FALSE(log.lines.empty());
    EXPECT_TRUE(log.lines[0].starts_with("diag: system os_build="));
}

namespace {
/// A pipe name of its own for each test, so a running engine or another test cannot answer.
std::wstring test_pipe_name() {
    static std::atomic<int> n{0};
    return L"\\\\.\\pipe\\MagneticBordersTest-" + std::to_wstring(GetCurrentProcessId()) + L"-" +
           std::to_wstring(n++);
}

/// Asks `name` until the server answers (its accept thread may still be starting).
std::optional<std::string> ask(const std::wstring& name, const std::string& line) {
    std::optional<std::string> reply;
    for (int i = 0; i < 40 && !reply; ++i) {
        reply = win32::pipe_request(line, 250, name);
        if (!reply) std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    return reply;
}
}  // namespace

TEST(Win32Pipe, ServerAnswersRequestLines) {
    const std::wstring name = test_pipe_name();
    win32::PipeServer server(
        [](const std::string& line) { return win32::PipeServer::Reply{"echo:" + line, {}}; }, {},
        name);
    const auto reply = ask(name, "hi");
    ASSERT_TRUE(reply);
    EXPECT_EQ(*reply, "echo:hi");
}

TEST(Win32Pipe, TheAfterActionRunsOnceTheReplyIsWritten) {  // PIPE-014
    const std::wstring name = test_pipe_name();
    std::atomic<int> after{0};
    win32::PipeServer server(
        [&](const std::string&) { return win32::PipeServer::Reply{"bye", [&] { ++after; }}; }, {},
        name);
    const auto reply = ask(name, R"({"cmd":"quit"})");
    ASSERT_TRUE(reply);
    EXPECT_EQ(*reply, "bye");
    for (int i = 0; i < 100 && after == 0; ++i)
        std::this_thread::sleep_for(std::chrono::milliseconds(10));
    EXPECT_EQ(after.load(), 1);
}

TEST(Win32Pipe, DestructionEndsAClientThatNeverWrites) {
    const std::wstring name = test_pipe_name();
    std::atomic<int> calls{0};
    auto server = std::make_unique<win32::PipeServer>(
        [&](const std::string&) {
            ++calls;
            return win32::PipeServer::Reply{"x", {}};
        },
        win32::PipeServer::Warn{}, name);
    ASSERT_TRUE(ask(name, "ready"));
    // A client that connects and sends nothing keeps its server thread blocked in a read.
    win32::UniqueHandle idle;
    for (int i = 0; i < 40 && !idle; ++i) {
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
            idle = win32::UniqueHandle{h};
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    ASSERT_TRUE(static_cast<bool>(idle));
    std::this_thread::sleep_for(std::chrono::milliseconds(100));
    const auto start = std::chrono::steady_clock::now();
    server.reset();  // must cancel the blocked read and join its thread
    EXPECT_LT(std::chrono::steady_clock::now() - start, std::chrono::seconds(2));
    EXPECT_EQ(calls.load(), 1);
}

TEST(Win32Pipe, DestructionNeverWaitsForAConnectionThatWillNotCome) {
    // Right after a client connects, the server has no free instance until the accept thread creates the next one.
    // The pause holds the accept thread in that moment, past its stop check, and the server is destroyed while it
    // is held. The thread then creates an instance and waits for a client that never comes; destruction must still
    // return.
    std::atomic<bool> pause{false};
    std::atomic<bool> held{false};
    const std::wstring name = test_pipe_name();
    win32::PipeServer::Hooks hooks;
    hooks.between_instances = [&] {
        if (!pause) return;
        held = true;
        std::this_thread::sleep_for(std::chrono::milliseconds(300));
    };
    auto server = std::make_unique<win32::PipeServer>(
        [](const std::string&) { return win32::PipeServer::Reply{"ok", {}}; },
        win32::PipeServer::Warn{}, name, std::move(hooks));
    ASSERT_TRUE(ask(name, "ready"));
    pause = true;
    win32::UniqueHandle client;
    for (int i = 0; i < 40 && !client; ++i) {
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
            client = win32::UniqueHandle{h};
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    ASSERT_TRUE(static_cast<bool>(client));
    for (int i = 0; i < 200 && !held; ++i)
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    ASSERT_TRUE(held.load());
    const auto start = std::chrono::steady_clock::now();
    server.reset();  // while the accept thread is held between instances
    EXPECT_LT(std::chrono::steady_clock::now() - start, std::chrono::seconds(5));
}

TEST(Win32Pipe, DestructionEndsAFlushTheClientNeverReads) {
    // The reply fits in the pipe's buffer, so the write completes and the server thread waits in FlushFileBuffers
    // until the client reads. This client never reads; destruction must still end that wait.
    const std::wstring name = test_pipe_name();
    std::atomic<int> flushes{0};
    win32::PipeServer::Hooks hooks;
    hooks.before_flush = [&] { ++flushes; };
    auto server = std::make_unique<win32::PipeServer>(
        [](const std::string&) { return win32::PipeServer::Reply{"x", {}}; },
        win32::PipeServer::Warn{}, name, std::move(hooks));
    ASSERT_TRUE(ask(name, "ready"));  // the first flush
    win32::UniqueHandle mute;
    for (int i = 0; i < 40 && !mute; ++i) {
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
            mute = win32::UniqueHandle{h};
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    ASSERT_TRUE(static_cast<bool>(mute));
    const std::string request = "status\n";
    DWORD written = 0;
    ASSERT_TRUE(WriteFile(mute.get(), request.data(), static_cast<DWORD>(request.size()), &written,
                          nullptr));
    // The hook shows the thread has reached the flush for this client. The destructor cancels a flush that is
    // under way and repeats the cancel for one that starts after it, so either way it must return.
    for (int i = 0; i < 400 && flushes < 2; ++i)
        std::this_thread::sleep_for(std::chrono::milliseconds(5));
    ASSERT_EQ(flushes.load(), 2);
    std::this_thread::sleep_for(std::chrono::milliseconds(20));
    const auto start = std::chrono::steady_clock::now();
    server.reset();
    EXPECT_LT(std::chrono::steady_clock::now() - start, std::chrono::seconds(2));
}

TEST(Win32Pipe, WithoutAUserOnlyDescriptorThePipeStaysOff) {  // PIPE-002
    // A pipe with the default DACL would be open to others, so the server creates none and says so once.
    const std::wstring name = test_pipe_name();
    std::atomic<int> warnings{0};
    win32::PipeServer::Hooks no_sid;
    no_sid.user_sid = [] { return std::wstring{}; };
    {
        win32::PipeServer server(
            [](const std::string&) { return win32::PipeServer::Reply{"ok", {}}; },
            [&](const std::string& m) {
                if (m.starts_with("pipe: could not build the user-only security descriptor"))
                    ++warnings;
            },
            name, std::move(no_sid));
        for (int i = 0; i < 200 && warnings == 0; ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
        std::this_thread::sleep_for(std::chrono::milliseconds(200));
        EXPECT_EQ(warnings.load(), 1);
        EXPECT_FALSE(win32::pipe_request("status", 200, name));
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        const DWORD error = GetLastError();
        EXPECT_EQ(h, INVALID_HANDLE_VALUE);
        EXPECT_EQ(error, static_cast<DWORD>(ERROR_FILE_NOT_FOUND));
        if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
    }
    EXPECT_EQ(warnings.load(), 1);
}

TEST(Win32Pipe, DestructionReturnsPromptlyEveryTime) {
    // Shutdown must not depend on timing: many servers, each destroyed right after a client connects and is held,
    // so the accept thread is somewhere between that connection and its next instance.
    for (int round = 0; round < 200; ++round) {
        const std::wstring name = test_pipe_name();
        auto server = std::make_unique<win32::PipeServer>(
            [](const std::string&) { return win32::PipeServer::Reply{"ok", {}}; },
            win32::PipeServer::Warn{}, name);
        ASSERT_TRUE(ask(name, "ready")) << "round " << round;
        win32::UniqueHandle held;
        for (int i = 0; i < 40 && !held; ++i) {
            const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                         OPEN_EXISTING, 0, nullptr);
            if (h != INVALID_HANDLE_VALUE)
                held = win32::UniqueHandle{h};
            else
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
        }
        ASSERT_TRUE(static_cast<bool>(held)) << "round " << round;
        const auto start = std::chrono::steady_clock::now();
        server.reset();
        ASSERT_LT(std::chrono::steady_clock::now() - start, std::chrono::seconds(2))
            << "round " << round;
    }
}

TEST(Win32Pipe, TheNameIsPerUserAndSession) {  // PIPE-001
    const std::wstring sid = win32::current_user_sid();
    ASSERT_FALSE(sid.empty());
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    EXPECT_EQ(win32::pipe_name(),
              L"\\\\.\\pipe\\MagneticBorders-" + sid + L"-" + std::to_wstring(session));
}

TEST(Win32Pipe, ThePipeIsOwnedByAndOpenToTheCurrentUserOnly) {  // PIPE-002
    const std::wstring name = test_pipe_name();
    win32::PipeServer server([](const std::string&) { return win32::PipeServer::Reply{"ok", {}}; },
                             {}, name);
    ASSERT_TRUE(ask(name, "ready"));
    win32::UniqueHandle client;
    for (int i = 0; i < 40 && !client; ++i) {
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE | READ_CONTROL, 0,
                                     nullptr, OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
            client = win32::UniqueHandle{h};
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    ASSERT_TRUE(static_cast<bool>(client));
    // Compared as SIDs: SDDL text may print a well-known account as an alias (the runner's built-in Administrator is
    // "LA"). The owner stays the user on the elevated CI runner too.
    PSID owner = nullptr;
    PACL dacl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    ASSERT_EQ(GetSecurityInfo(client.get(), SE_KERNEL_OBJECT,
                              OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION, &owner,
                              nullptr, &dacl, nullptr, &sd),
              static_cast<DWORD>(ERROR_SUCCESS));
    PSID me = nullptr;
    ASSERT_TRUE(ConvertStringSidToSidW(win32::current_user_sid().c_str(), &me));
    EXPECT_TRUE(EqualSid(owner, me));
    // One allow entry, for the user, and nothing inherited.
    ASSERT_NE(dacl, nullptr);
    EXPECT_EQ(dacl->AceCount, 1);
    void* ace = nullptr;
    ASSERT_TRUE(GetAce(dacl, 0, &ace));
    auto* allowed = static_cast<ACCESS_ALLOWED_ACE*>(ace);
    EXPECT_EQ(allowed->Header.AceType, ACCESS_ALLOWED_ACE_TYPE);
    EXPECT_TRUE(EqualSid(&allowed->SidStart, me));
    SECURITY_DESCRIPTOR_CONTROL control = 0;
    DWORD revision = 0;
    ASSERT_TRUE(GetSecurityDescriptorControl(sd, &control, &revision));
    EXPECT_NE(control & SE_DACL_PROTECTED, 0);
    LocalFree(me);
    LocalFree(sd);
}

TEST(Win32Pipe, AClientThatNeverReadsDoesNotStallThePipe) {  // R-01
    const std::wstring name = test_pipe_name();
    win32::PipeServer server(
        [](const std::string& line) { return win32::PipeServer::Reply{"echo:" + line, {}}; }, {},
        name);
    ASSERT_TRUE(ask(name, "ready"));
    win32::UniqueHandle idle;
    for (int i = 0; i < 40 && !idle; ++i) {
        const HANDLE h = CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                                     OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE)
            idle = win32::UniqueHandle{h};
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
    ASSERT_TRUE(static_cast<bool>(idle));
    const std::string request = "status\n";
    DWORD written = 0;
    ASSERT_TRUE(WriteFile(idle.get(), request.data(), static_cast<DWORD>(request.size()), &written,
                          nullptr));
    // The idle client never reads its reply; another client is still answered.
    const auto reply = ask(name, "hi");
    ASSERT_TRUE(reply);
    EXPECT_EQ(*reply, "echo:hi");
}

TEST(Win32Pipe, ASecondServerOnTheSameNameWarnsOnceAndKeepsTrying) {  // PIPE-001
    // Another program holding the name: the server does not take it over, warns once, and keeps trying.
    const std::wstring name = test_pipe_name();
    win32::PipeServer first(
        [](const std::string&) { return win32::PipeServer::Reply{"first", {}}; }, {}, name);
    ASSERT_TRUE(ask(name, "ready"));
    std::atomic<int> warnings{0};
    {
        win32::PipeServer second(
            [](const std::string&) { return win32::PipeServer::Reply{"second", {}}; },
            [&](const std::string& m) {
                if (m.starts_with("pipe: could not create")) ++warnings;
            },
            name);
        for (int i = 0; i < 100 && warnings == 0; ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(20));
        std::this_thread::sleep_for(std::chrono::milliseconds(500));
        EXPECT_EQ(warnings.load(), 1);
        EXPECT_EQ(ask(name, "who"), std::optional<std::string>{"first"});
    }
}

namespace {
/// Pointer sink that lets every movement through.
struct PassThrough : PointerEvents {
    std::optional<Point> on_pointer_move(const Point&) override { return std::nullopt; }
    void on_pointer_release(const Point&) override {}
};
}  // namespace

TEST(Win32PointerHook, StartsOncePerThreadAndStops) {  // SNAP-070
    PassThrough sink;
    win32::Win32PointerHook first;
    win32::Win32PointerHook second;
    ASSERT_TRUE(first.start(sink)) << "no low-level hooks on this desktop";
    EXPECT_FALSE(second.start(sink));
    first.stop();
    EXPECT_TRUE(second.start(sink));
    second.stop();
    second.stop();  // safe when not started
}

TEST(Win32PointerHook, ReadsTheCursorWhenThereIsOne) {
    win32::Win32PointerHook hook;
    POINT p{};
    EXPECT_EQ(hook.cursor().has_value(), GetCursorPos(&p) != FALSE);
}
