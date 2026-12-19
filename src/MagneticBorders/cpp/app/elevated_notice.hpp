// The notice for apps running as administrator: when to ask the settings app to show it (ENG-110 to ENG-116).
#pragma once
#include <cstdint>
#include <span>

#include "ports.hpp"

namespace mb {

/// Decides when Magnetic Borders tells the user that it cannot move the windows of apps running as administrator,
/// as FancyZones does: at most once per run, not while dismissed (30 days), and not when turned off or when Magnetic
/// Borders itself runs elevated. Borrows its ports. UI thread only.
class ElevatedNotice {
public:
    /// How long Don't show again keeps the notice quiet (ENG-113).
    static constexpr std::int64_t kDismissSeconds = 30LL * 24 * 60 * 60;

    /// Wires the notice to its ports (held by reference, not owned).
    ElevatedNotice(Elevation& elevation, Log& log) : elevation_(elevation), log_(log) {}

    /// Turns the notice on or off (`warnings.elevated_apps`, ENG-112).
    void set_enabled(bool on) { enabled_ = on; }
    /// Shows the notice when the window of `ids` that a drag would move belongs to an app running as administrator
    /// and the notice may show (ENG-110, ENG-111). Returns true when it asked the settings app.
    bool check(std::span<const WindowId> ids);
    /// True once the notice was asked for in this run.
    [[nodiscard]] bool shown() const { return shown_; }

private:
    Elevation& elevation_;
    Log& log_;
    bool enabled_{true};
    bool shown_{false};
    // Whether this process is elevated, read once: it cannot change while the process runs.
    int self_elevated_{-1};
};

}  // namespace mb
