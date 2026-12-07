// PointerDrag: Magnetic attraction driven by the mouse cursor during a move (SNAP-070 to SNAP-080). No OS types.
#pragma once
#include <cstdint>
#include <optional>

#include "attraction.hpp"
#include "geometry.hpp"

namespace mb {

/// A change of the grip, the cursor's offset from the window's top-left corner (SNAP-077).
struct GripChange {
    Point before;
    Point after;
};

/// What a location report taught: the grip change, if any, and where the cursor must go when a held axis landed off
/// its target (SNAP-078).
struct Observation {
    std::optional<GripChange> grip;
    std::optional<Point> cursor;
};

/// Runs an Attraction from mouse movement instead of from window positions. Windows keeps the window, or the grabbed
/// edges of a resize, at a fixed offset from the cursor, so holding the window means holding the cursor: on a held axis the cursor
/// stays put while the mouse's movement builds up in the free position, and on a free axis the cursor goes where
/// the mouse sends it. Windows then moves the window to the held position itself; when the grip turns out wrong, the
/// cursor is moved once more (SNAP-078). Single-threaded and pure: the caller supplies the clock.
class PointerDrag {
public:
    /// The smallest grip change a report may make while the cursor moves (SNAP-080).
    static constexpr int kMinGripStep = 2;

    /// Starts from the window's frame and the cursor position at the same moment.
    PointerDrag(Attraction attraction, const Rect& frame, const Point& cursor);

    /// Takes the position Windows is about to give the cursor and returns where the cursor must go instead. The
    /// result equals `proposed` when nothing is held.
    [[nodiscard]] Point move(const Point& proposed, std::uint64_t now_ms);

    /// Learns the grip from where Windows put the window (SNAP-077, SNAP-078). Windows puts the window at the cursor
    /// position it was given minus the grip, so the cursor returned by the last move minus `frame` is the grip. When
    /// two reports in a row give the same grip, the free axes take it. A held axis takes it too when the window landed
    /// off its target, and the result then names the cursor position that puts the window on the target. After such a
    /// correction the axis waits until a report shows the window on the target before it corrects again. While the
    /// cursor moves, a report may change the grip by at most grip_step(), so a window that lags behind the cursor
    /// does not teach its lag (SNAP-080).
    Observation observe(const Rect& frame);
    /// The largest grip change a report may make while the cursor moves: half the breakaway distance, and at least
    /// kMinGripStep (SNAP-080).
    [[nodiscard]] int grip_step() const noexcept;
    /// The grip the cursor positions are worked out with: the cursor's offset from the window's top-left corner
    /// for a move, or from the grabbed edges for a resize (SNAP-091).
    [[nodiscard]] Point grip() const noexcept {
        return {cursor0_.x - attraction_.anchor(frame0_, true),
                cursor0_.y - attraction_.anchor(frame0_, false)};
    }

    /// The attraction, for its events and counters.
    [[nodiscard]] Attraction& attraction() noexcept { return attraction_; }
    /// The cursor position returned by the last move (the start position before the first).
    [[nodiscard]] Point cursor() const noexcept { return cursor_; }
    /// The window position that matches the cursor returned by the last move.
    [[nodiscard]] Rect window() const noexcept;

    /// Returns `frame` with its edges on the vertical axis (left and right) or the horizontal axis taken from `from`.
    [[nodiscard]] static Rect with_axis(Rect frame, const Rect& from, bool vertical) noexcept;

private:
    Attraction attraction_;
    Rect frame0_;
    Point cursor0_;
    Point cursor_;
    Rect free_;
    std::optional<Point> seen_;
    std::optional<Point> seen_cursor_;  // the cursor at the last report (SNAP-080)
    bool settling_x_{false};  // a held-axis correction was made and has not been seen to land
    bool settling_y_{false};
};

}  // namespace mb
