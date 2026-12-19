// ElevatedNotice: once per run, dismissed for 30 days, off by setting, never when elevated itself.
#include "elevated_notice.hpp"

#include <string>

namespace mb {

bool ElevatedNotice::check(std::span<const WindowId> ids) {
    if (shown_ || !enabled_ || ids.empty()) return false;  // ENG-111, ENG-112
    if (self_elevated_ < 0) self_elevated_ = elevation_.self_elevated() ? 1 : 0;
    if (self_elevated_ == 1) return false;  // ENG-110: an elevated Magnetic Borders can move them
    const WindowId* found = nullptr;
    for (const WindowId& id : ids) {
        if (elevation_.is_elevated(id)) {
            found = &id;
            break;
        }
    }
    if (found == nullptr) return false;
    shown_ = true;  // ENG-111: once per run, whatever happens next
    // ENG-113: Don't show again keeps it quiet for 30 days.
    if (const auto at = elevation_.notice_dismissed_at();
        at && elevation_.now_seconds() - *at < kDismissSeconds) {
        log_.info("elevated window id=" + std::to_string(*found) + " notice dismissed");
        return false;
    }
    const bool started = elevation_.show_notice();  // ENG-114
    log_.info("elevated window id=" + std::to_string(*found) +
              (started ? " notice shown" : " notice not shown: settings app not found"));
    return started;
}

}  // namespace mb
