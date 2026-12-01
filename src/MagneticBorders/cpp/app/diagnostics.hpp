// Text of the verbose `diag:` lines that the drag controller writes. No Win32 types, so the formatting is
// unit-testable on any platform. The same text is produced by the Rust engine (docs/spec/engine.md).
#pragma once
#include <string>

#include "core/geometry.hpp"

namespace mb::drag_diag {

/// Formats a rectangle as `l,t,r,b`.
[[nodiscard]] inline std::string rect_text(const Rect& r) {
    return std::to_string(r.l) + "," + std::to_string(r.t) + "," + std::to_string(r.r) + "," +
           std::to_string(r.b);
}

/// Formats a point as `x,y`.
[[nodiscard]] inline std::string point_text(const Point& p) {
    return std::to_string(p.x) + "," + std::to_string(p.y);
}

/// Line for a mouse movement that the hook changed: the position Windows proposed, the cursor position the engine
/// set instead, and the window frame that cursor position gives.
[[nodiscard]] inline std::string pointer_hold_line(const Point& proposed, const Point& cursor,
                                                   const Rect& window) {
    return "diag: pointer hold proposed=" + point_text(proposed) + " cursor=" + point_text(cursor) +
           " window=" + rect_text(window);
}

/// Line for a button release seen by the hook: the position of the release event and the cursor position the engine
/// last set or let through.
[[nodiscard]] inline std::string pointer_release_line(const Point& cursor, const Point& expected) {
    return "diag: pointer release cursor=" + point_text(cursor) +
           " expected=" + point_text(expected);
}

/// Line for a grip learned from where Windows put the window: the cursor's offset from the window's top-left corner
/// before and after.
[[nodiscard]] inline std::string pointer_grip_line(const Point& before, const Point& after) {
    return "diag: pointer grip before=" + point_text(before) + " after=" + point_text(after);
}

/// Line for a held axis that landed off its target: the cursor position that puts the window on it and that window
/// position.
[[nodiscard]] inline std::string pointer_settle_line(const Point& cursor, const Rect& window) {
    return "diag: pointer settle cursor=" + point_text(cursor) + " window=" + rect_text(window);
}

}  // namespace mb::drag_diag
