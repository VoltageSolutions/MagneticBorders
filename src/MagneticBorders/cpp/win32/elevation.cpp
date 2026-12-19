// Win32Elevation: TokenElevation of process tokens, the dismissal time in HKCU, and the settings app request.
#include "elevation.hpp"

#include <chrono>

#include "paths.hpp"

namespace mb::win32 {

bool process_elevated(HANDLE process) {
    HANDLE token = nullptr;
    if (process == nullptr || !OpenProcessToken(process, TOKEN_QUERY, &token)) return false;
    TOKEN_ELEVATION elevation{};
    DWORD size = 0;
    const BOOL ok =
        GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &size);
    CloseHandle(token);
    return ok != FALSE && elevation.TokenIsElevated != 0;
}

bool window_elevated(HWND hwnd) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == 0) return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (process == nullptr) return false;
    const bool elevated = process_elevated(process);
    CloseHandle(process);
    return elevated;
}

bool Win32Elevation::self_elevated() { return process_elevated(GetCurrentProcess()); }

bool Win32Elevation::is_elevated(WindowId id) { return window_elevated(to_hwnd(id)); }

std::optional<std::int64_t> Win32Elevation::notice_dismissed_at() {
    std::uint64_t value = 0;
    DWORD size = sizeof(value);
    if (RegGetValueW(HKEY_CURRENT_USER, key_.c_str(), nullptr, RRF_RT_REG_QWORD, nullptr, &value,
                     &size) != ERROR_SUCCESS)
        return std::nullopt;
    return static_cast<std::int64_t>(value);
}

std::int64_t Win32Elevation::now_seconds() {
    return std::chrono::duration_cast<std::chrono::seconds>(
               std::chrono::system_clock::now().time_since_epoch())
        .count();
}

bool Win32Elevation::show_notice() { return launch_settings_app(L"--elevated-notice"); }

}  // namespace mb::win32
