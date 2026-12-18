// SettingsWatcher implementation (FindFirstChangeNotification loop).
#include "settings_watcher.hpp"

namespace mb::win32 {

SettingsWatcher::SettingsWatcher(const std::filesystem::path& dir, HWND target, UINT message,
                                 Warn warn, DWORD retry_ms)
    : stop_(CreateEventW(nullptr, TRUE, FALSE, nullptr)) {
    const HANDLE stop = stop_.get();
    const std::wstring d = dir.wstring();
    thread_ = std::thread([d, target, message, stop, retry_ms, warn = std::move(warn)] {
        bool warned = false;
        for (;;) {
            const HANDLE change = FindFirstChangeNotificationW(d.c_str(), FALSE,
                                                               FILE_NOTIFY_CHANGE_FILE_NAME |
                                                                   FILE_NOTIFY_CHANGE_LAST_WRITE |
                                                                   FILE_NOTIFY_CHANGE_SIZE);
            if (change == INVALID_HANDLE_VALUE) {
                if (!warned && warn) {
                    warn("settings: could not watch the data folder (error " +
                         std::to_string(GetLastError()) + "); retrying every 5 s");
                }
                warned = true;
                if (WaitForSingleObject(stop, retry_ms) == WAIT_OBJECT_0) return;
                continue;
            }
            if (warned) {
                if (warn) warn("settings: watching the data folder");
                warned = false;
                PostMessageW(target, message, 0, 0);  // changes made while it was not watched
            }
            const HANDLE handles[2] = {stop, change};
            DWORD woke = WAIT_FAILED;
            while ((woke = WaitForMultipleObjects(2, handles, FALSE, INFINITE)) ==
                   WAIT_OBJECT_0 + 1) {
                PostMessageW(target, message, 0, 0);
                if (!FindNextChangeNotification(change)) break;
            }
            FindCloseChangeNotification(change);
            if (woke == WAIT_OBJECT_0) return;
            // The watch failed: start a new one after the retry delay.
            if (WaitForSingleObject(stop, retry_ms) == WAIT_OBJECT_0) return;
        }
    });
}

SettingsWatcher::~SettingsWatcher() {
    SetEvent(stop_.get());
    if (thread_.joinable()) thread_.join();
}

}  // namespace mb::win32
