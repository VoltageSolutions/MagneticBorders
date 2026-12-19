// Win32Elevation: elevation of this process and of other windows' processes, the notice's dismissal time in the
// registry, and the request to the settings app to show the notice (ENG-110 to ENG-115).
#pragma once
#include <cstdint>
#include <optional>
#include <string>

#include "app/ports.hpp"
#include "win_common.hpp"

namespace mb::win32 {

/// Registry key (under HKEY_CURRENT_USER) whose default value holds when the user chose Don't show again on the
/// notice, as a REG_QWORD of seconds since 1970. The settings app writes it (UI-072); the engine reads it (ENG-113).
inline constexpr wchar_t kElevatedNoticeKey[] =
    LR"(SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\{69557e3a-943d-47b2-862f-fd9a57010d88})";

/// True when `process` runs elevated (TokenElevation). False when its token cannot be read.
[[nodiscard]] bool process_elevated(HANDLE process);
/// True when the process of `hwnd` runs elevated. False when that cannot be read.
[[nodiscard]] bool window_elevated(HWND hwnd);

/// The Elevation port on Win32. `key` is the registry key of the dismissal time (kElevatedNoticeKey outside tests).
class Win32Elevation final : public Elevation {
public:
    explicit Win32Elevation(std::wstring key = kElevatedNoticeKey) : key_(std::move(key)) {}
    bool self_elevated() override;
    bool is_elevated(WindowId id) override;
    std::optional<std::int64_t> notice_dismissed_at() override;
    std::int64_t now_seconds() override;
    /// Starts the settings app with `--elevated-notice` (ENG-114).
    bool show_notice() override;

private:
    std::wstring key_;
};

}  // namespace mb::win32
