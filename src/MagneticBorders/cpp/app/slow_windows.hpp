// SlowWindows: which windows are too slow to wait for during a drag, and the move each one has in flight.
#pragma once
#include <cstdint>
#include <optional>
#include <span>
#include <unordered_map>
#include <unordered_set>

#include "core/geometry.hpp"

namespace mb {

/// Bookkeeping for slow windows (RESIZE-048, RESIZE-049). Rects are window rectangles. No Win32 types, so it is
/// unit-testable. UI thread.
class SlowWindows {
public:
    /// A batch that takes longer than this marks its windows slow.
    static constexpr std::uint64_t kSlowBatchMs = 16;
    /// A slow window that applied its move this soon is no longer slow.
    static constexpr std::uint64_t kQuickMs = 20;
    /// A move in flight this long counts as applied, for a window that keeps its rect (for example at its minimum).
    static constexpr std::uint64_t kLandTimeoutMs = 250;

    /// Records that a batch of `ids` took `ms` milliseconds; a slow batch marks every window in it slow.
    void batch_took(std::span<const WindowId> ids, std::uint64_t ms);
    /// Returns whether the window is moved without waiting for it.
    [[nodiscard]] bool slow(WindowId id) const { return slow_.contains(id); }
    /// Records a move sent without waiting: the rect requested and the rect before it.
    void posted(WindowId id, const Rect& request, const Rect& before, std::uint64_t now_ms);
    /// Returns true when the window has no move in flight. A move lands when the window's rect is the request, when
    /// the rect changed, or after kLandTimeoutMs. A move that lands within kQuickMs makes the window fast again.
    bool landed(WindowId id, const Rect& current, std::uint64_t now_ms);
    /// Returns whether a move was sent and has not been seen landing.
    [[nodiscard]] bool in_flight(WindowId id) const { return flights_.contains(id); }
    /// Keeps `request` as the newest request of a window with a move in flight, replacing an older one.
    void wait(WindowId id, const Rect& request) { waiting_[id] = request; }
    /// Removes and returns the waiting request of a window.
    std::optional<Rect> take_waiting(WindowId id);
    /// Returns whether a request is waiting.
    [[nodiscard]] bool waiting(WindowId id) const { return waiting_.contains(id); }

private:
    struct Flight {
        Rect request;
        Rect before;
        std::uint64_t at{};
    };
    std::unordered_set<WindowId> slow_;
    std::unordered_map<WindowId, Flight> flights_;
    std::unordered_map<WindowId, Rect> waiting_;
};

}  // namespace mb
