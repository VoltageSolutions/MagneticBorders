// PointerDrag implementation.
#include "pointer_drag.hpp"

#include <utility>

namespace mb {

PointerDrag::PointerDrag(Attraction attraction, const Rect& frame, const Point& cursor)
    : attraction_(std::move(attraction)), frame0_(frame), cursor0_(cursor), cursor_(cursor),
      free_(frame) {}

Rect PointerDrag::with_axis(Rect frame, const Rect& from, bool vertical) noexcept {
    if (vertical) {
        frame.l = from.l;
        frame.r = from.r;
    } else {
        frame.t = from.t;
        frame.b = from.b;
    }
    return frame;
}

Rect PointerDrag::window() const noexcept {
    return attraction_.shift(frame0_, cursor_.x - cursor0_.x, cursor_.y - cursor0_.y);
}

Observation PointerDrag::observe(const Rect& frame) {
    const Point seen{cursor_.x - attraction_.anchor(frame, true),
                     cursor_.y - attraction_.anchor(frame, false)};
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
    // An axis whose edges stay put (the other axis of a side resize) has no grip to learn.
    if (attraction_.moves_axis(true) && (!held_x || (!settling_x_ && seen.x != before.x))) {
        frame0_ = with_axis(frame0_, frame, true);
        cursor0_.x = cursor_.x;
        if (held_x) {
            cursor_.x =
                cursor0_.x + attraction_.anchor(target, true) - attraction_.anchor(frame0_, true);
            settling_x_ = true;
            corrected = true;
        }
    }
    if (attraction_.moves_axis(false) && (!held_y || (!settling_y_ && seen.y != before.y))) {
        frame0_ = with_axis(frame0_, frame, false);
        cursor0_.y = cursor_.y;
        if (held_y) {
            cursor_.y =
                cursor0_.y + attraction_.anchor(target, false) - attraction_.anchor(frame0_, false);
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
    free_ = held_x ? attraction_.shift(free_, dx, 0)
                   : with_axis(free_, attraction_.shift(frame0_, proposed.x - cursor0_.x, 0), true);
    free_ = held_y
                ? attraction_.shift(free_, 0, dy)
                : with_axis(free_, attraction_.shift(frame0_, 0, proposed.y - cursor0_.y), false);

    const Rect held = attraction_.update(free_, now_ms);
    // SNAP-072: the cursor goes where the held window position puts it. On an axis whose edges stay put (the other
    // axis of a side resize) the cursor goes where the mouse sends it.
    Point out{cursor0_.x + attraction_.anchor(held, true) - attraction_.anchor(frame0_, true),
              cursor0_.y + attraction_.anchor(held, false) - attraction_.anchor(frame0_, false)};
    if (!attraction_.moves_axis(true)) out.x = proposed.x;
    if (!attraction_.moves_axis(false)) out.y = proposed.y;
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
