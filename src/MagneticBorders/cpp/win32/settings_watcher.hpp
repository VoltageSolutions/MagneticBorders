// SettingsWatcher, a background folder watcher that notifies the UI thread.
#pragma once
#include <filesystem>
#include <functional>
#include <string>
#include <thread>

#include "win_common.hpp"

namespace mb::win32 {

/// Background thread watching a directory; it only posts `message` to `target` (the UI thread does the work).
/// When the folder cannot be watched it reports that once through `warn` and tries again every 5 seconds (CFG-030).
/// Owns the thread and a stop event; stops and joins on destruction.
class SettingsWatcher {
public:
    /// Reports a problem worth a log line, from the watcher thread.
    using Warn = std::function<void(const std::string& message)>;
    /// How long the watcher waits before trying again to watch a folder it could not watch.
    static constexpr DWORD kRetryMs = 5000;
    /// Starts watching `dir` for file changes; `retry_ms` is the retry delay (shorter in tests).
    SettingsWatcher(const std::filesystem::path& dir, HWND target, UINT message, Warn warn = {},
                    DWORD retry_ms = kRetryMs);
    /// Signals the stop event and joins the thread.
    ~SettingsWatcher();
    SettingsWatcher(const SettingsWatcher&) = delete;
    SettingsWatcher& operator=(const SettingsWatcher&) = delete;

private:
    UniqueHandle stop_;
    std::thread thread_;
};

}  // namespace mb::win32
