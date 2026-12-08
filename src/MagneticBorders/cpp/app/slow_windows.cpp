// SlowWindows implementation.
#include "slow_windows.hpp"

namespace mb {

void SlowWindows::batch_took(std::span<const WindowId> ids, std::uint64_t ms) {
    if (ms <= kSlowBatchMs) return;
    for (const WindowId id : ids) slow_.insert(id);
}

void SlowWindows::posted(WindowId id, const Rect& request, const Rect& before,
                         std::uint64_t now_ms) {
    flights_[id] = Flight{request, before, now_ms};
}

bool SlowWindows::landed(WindowId id, const Rect& current, std::uint64_t now_ms) {
    const auto it = flights_.find(id);
    if (it == flights_.end()) return true;
    const Flight& flight = it->second;
    const std::uint64_t age = now_ms - flight.at;
    const bool moved = current == flight.request || current != flight.before;
    if (!moved && age < kLandTimeoutMs) return false;
    if (moved && age <= kQuickMs) slow_.erase(id);
    flights_.erase(it);
    return true;
}

std::optional<Rect> SlowWindows::take_waiting(WindowId id) {
    const auto it = waiting_.find(id);
    if (it == waiting_.end()) return std::nullopt;
    const Rect request = it->second;
    waiting_.erase(it);
    return request;
}

}  // namespace mb
