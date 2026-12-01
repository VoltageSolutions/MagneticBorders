// FileLog, the Log adapter that writes the engine log file.
#pragma once
#include <atomic>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <mutex>

#include "app/ports.hpp"

namespace mb::win32 {

/// Log adapter: always writes to the log file; optionally mirrors to stdout. The file is truncated at start when it is
/// over 1 MB (ENG-051). While running, a file that grows past 8 MB is renamed to `<name>.1`, replacing an older one,
/// and a new file is started (ENG-054). Thread-safe: the pipe and watcher threads may log. Owns the file stream.
class FileLog final : public Log {
public:
    /// Size at which a running log is rolled over to `<name>.1`.
    static constexpr std::uintmax_t kRollBytes = std::uintmax_t{8} << 20;

    /// Opens `file` for appending (truncating it first when over 1 MB). `roll_bytes` is for tests.
    FileLog(const std::filesystem::path& file, bool mirror_console, bool debug_enabled,
            std::uintmax_t roll_bytes = kRollBytes);
    /// Appends a timestamped line.
    void info(std::string_view msg) override;
    /// Like info, but only when debug output is enabled.
    void debug(std::string_view msg) override;
    /// Logs msg prefixed with "WARNING: ".
    void warn(std::string_view msg) { info("WARNING: " + std::string(msg)); }
    /// Turns debug output on or off. Any thread.
    void set_debug(bool enabled) noexcept { debug_.store(enabled); }
    /// Whether debug output is on. Any thread.
    [[nodiscard]] bool debug_enabled() const noexcept { return debug_.load(); }

private:
    void roll_over();

    std::mutex mu_;
    std::filesystem::path path_;
    std::ofstream out_;
    std::uintmax_t bytes_{0};
    std::uintmax_t roll_bytes_;
    bool mirror_;
    std::atomic<bool> debug_;
};

}  // namespace mb::win32
