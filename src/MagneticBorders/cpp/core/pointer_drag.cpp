// PointerDrag implementation.
#include "pointer_drag.hpp"

#include <algorithm>
#include <cstdlib>
#include <utility>

namespace mb {

PointerDrag::PointerDrag(Attraction attraction, const Rect& frame, const Point& cursor)
    : attraction_(attraction), fresh_(std::move(attraction)), frame0_(frame), cursor0_(cursor),
      cursor_(cursor), free_(frame) {}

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

int PointerDrag::grip_step() const noexcept {
    return std::max(attraction_.config().breakaway / 2, kMinGripStep);
}

std::optional<Rect> PointerDrag::drop(const Rect& frame, std::uint64_t now_ms) const {
    if (!lagging_ && !attraction_.held()) return std::nullopt;
    // No speed and no history, so a line within the pull-in distance takes the edge.
    Attraction fresh = fresh_;
    const Rect held = fresh.update(frame, now_ms);
    if (held == frame) return std::nullopt;
    return held;
}

int PointerDrag::lag_limit() const noexcept {
    return std::max(attraction_.config().breakaway * 2, kMinLagPx);
}

Observation PointerDrag::observe(const Rect& frame) {
    const Point seen{cursor_.x - attraction_.anchor(frame, true),
                     cursor_.y - attraction_.anchor(frame, false)};
    const bool repeated = seen_ && *seen_ == seen;
    seen_ = seen;
    // SNAP-080: whether the cursor stood still on each axis since the report before, and how far it went.
    const Point travel{seen_cursor_ ? std::abs(cursor_.x - seen_cursor_->x) : 0,
                       seen_cursor_ ? std::abs(cursor_.y - seen_cursor_->y) : 0};
    const bool still_x = seen_cursor_ && travel.x == 0;
    const bool still_y = seen_cursor_ && travel.y == 0;
    seen_cursor_ = cursor_;
    if (lagging_) return {};
    const bool held_x = attraction_.held_x();
    const bool held_y = attraction_.held_y();
    const Point before = grip();
    // SNAP-081: a window far off the grip, report after report, does not follow the cursor. A report can trail the
    // cursor by up to the distance it went since the report before, so that much does not count. A window that
    // Windows resized for another monitor's DPI really has a new grip (SNAP-080), so it does not count either.
    const auto& edges = attraction_.config().edges;
    const bool moving_window = std::ranges::all_of(edges, [](bool e) { return e; });
    const bool rescaled =
        moving_window && (frame.width() != frame0_.width() || frame.height() != frame0_.height());
    const int limit = lag_limit();
    const bool off =
        (attraction_.moves_axis(true) && std::abs(seen.x - before.x) > limit + travel.x) ||
        (attraction_.moves_axis(false) && std::abs(seen.y - before.y) > limit + travel.y);
    lag_reports_ = off && !rescaled ? lag_reports_ + 1 : 0;
    if (lag_reports_ >= kLagReports) {
        lagging_ = true;
        return {};
    }
    // SNAP-078: a correction has landed once a report shows the window where the cursor puts it.
    if (!held_x || seen.x == before.x) settling_x_ = false;
    if (!held_y || seen.y == before.y) settling_y_ = false;
    if (!repeated) return {};  // the cursor may have moved on before Windows reported this frame

    const Rect target = window();
    bool corrected = false;
    // SNAP-080: a report taken while the window lags behind the cursor shows its lag, not the grip. A change of more
    // than grip_step() counts only when Windows resized a moved window (another monitor's DPI), or, on a free axis,
    // when the cursor stood still since the report before, so the window has caught up.
    const int step = grip_step();
    const bool take_x = rescaled || std::abs(seen.x - before.x) <= step || (!held_x && still_x);
    const bool take_y = rescaled || std::abs(seen.y - before.y) <= step || (!held_y && still_y);
    // SNAP-077: a free axis takes the grip. SNAP-078: a held axis takes it only when the window landed off its target
    // and no earlier correction is still on its way, since reports from before it would teach the wrong grip.
    // An axis whose edges stay put (the other axis of a side resize) has no grip to learn.
    if (attraction_.moves_axis(true) && take_x &&
        (!held_x || (!settling_x_ && seen.x != before.x))) {
        frame0_ = with_axis(frame0_, frame, true);
        cursor0_.x = cursor_.x;
        if (held_x) {
            cursor_.x =
                cursor0_.x + attraction_.anchor(target, true) - attraction_.anchor(frame0_, true);
            settling_x_ = true;
            corrected = true;
        }
    }
    if (attraction_.moves_axis(false) && take_y &&
        (!held_y || (!settling_y_ && seen.y != before.y))) {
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
        seen_cursor_.reset();
    }
    return out;
}

Point PointerDrag::move(const Point& proposed, std::uint64_t now_ms) {
    if (lagging_) {  // SNAP-081: the cursor goes where the mouse sends it
        cursor_ = proposed;
        return proposed;
    }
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
