// PointerDrag implementation.
#include "pointer_drag.hpp"

#include <utility>

namespace mb {
namespace {
/// Returns r with its left edge at x, same width.
Rect at_x(Rect r, int x) {
    r.r += x - r.l;
    r.l = x;
    return r;
}
/// Returns r with its top edge at y, same height.
Rect at_y(Rect r, int y) {
    r.b += y - r.t;
    r.t = y;
    return r;
}
}  // namespace

PointerDrag::PointerDrag(Attraction attraction, const Rect& frame, const Point& cursor)
    : attraction_(std::move(attraction)), frame0_(frame), cursor0_(cursor), cursor_(cursor),
      free_(frame) {}

Rect PointerDrag::window() const noexcept {
    return at_y(at_x(frame0_, frame0_.l + cursor_.x - cursor0_.x),
                frame0_.t + cursor_.y - cursor0_.y);
}

Observation PointerDrag::observe(const Rect& frame) {
    const Point seen{cursor_.x - frame.l, cursor_.y - frame.t};
    const bool repeated = seen_ && *seen_ == seen;
    seen_ = seen;
    const bool held_x = attraction_.held_x();
    const bool held_y = attraction_.held_y();
    const Point before = grip();
    // SNAP-078: a correction has landed once a report shows the window where the cursor puts it.
    if (!held_x || seen.x == before.x) settling_x_ = false;
    if (!held_y || seen.y == before.y) settling_y_ = false;
    if (!repeated) return {};  // the cursor may have moved on before Windows reported this frame

    const Rect target = window();
    bool corrected = false;
    // SNAP-077: a free axis takes the grip. SNAP-078: a held axis takes it only when the window landed off its target
    // and no earlier correction is still on its way, since reports from before it would teach the wrong grip.
    if (!held_x || (!settling_x_ && seen.x != before.x)) {
        frame0_ = at_x(frame0_, frame.l);
        cursor0_.x = cursor_.x;
        if (held_x) {
            cursor_.x = cursor0_.x + target.l - frame0_.l;
            settling_x_ = true;
            corrected = true;
        }
    }
    if (!held_y || (!settling_y_ && seen.y != before.y)) {
        frame0_ = at_y(frame0_, frame.t);
        cursor0_.y = cursor_.y;
        if (held_y) {
            cursor_.y = cursor0_.y + target.t - frame0_.t;
            settling_y_ = true;
            corrected = true;
        }
    }
    Observation out;
    const Point after = grip();
    if (after != before) out.grip = GripChange{before, after};
    if (corrected) {
        out.cursor = cursor_;
        seen_.reset();  // the next two reports must come from the new cursor position
    }
    return out;
}

Point PointerDrag::move(const Point& proposed, std::uint64_t now_ms) {
    const int dx = proposed.x - cursor_.x;
    const int dy = proposed.y - cursor_.y;
    const bool held_x = attraction_.held_x();
    const bool held_y = attraction_.held_y();
    // SNAP-071: a held axis builds up the mouse's movement; a free axis follows the cursor, so a free position
    // left far out by an earlier hold starts again from where the window is.
    free_ = held_x ? at_x(free_, free_.l + dx) : at_x(free_, frame0_.l + proposed.x - cursor0_.x);
    free_ = held_y ? at_y(free_, free_.t + dy) : at_y(free_, frame0_.t + proposed.y - cursor0_.y);

    const Rect held = attraction_.update(free_, now_ms);
    // SNAP-072: the cursor goes where the held window position puts it.
    Point out{cursor0_.x + held.l - frame0_.l, cursor0_.y + held.t - frame0_.t};
    // SNAP-073: an axis let go in this move carries on from where the cursor is, so neither the cursor nor the
    // window jumps.
    if (held_x && !attraction_.held_x()) out.x = cursor_.x + dx;
    if (held_y && !attraction_.held_y()) out.y = cursor_.y + dy;
    if (!attraction_.held_x()) settling_x_ = false;
    if (!attraction_.held_y()) settling_y_ = false;
    cursor_ = out;
    return out;
}

}  // namespace mb
