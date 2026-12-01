//! Text of the verbose `diag:` lines that the drag controller writes. No OS types, so the formatting is unit-testable
//! on any platform. The same text is produced by the C++ engine (`docs/spec/engine.md`).

use mb_core::{Point, Rect};

/// Formats a rectangle as `l,t,r,b`.
#[must_use]
pub fn rect_text(r: Rect) -> String {
    format!("{},{},{},{}", r.l, r.t, r.r, r.b)
}

/// Formats a point as `x,y`.
#[must_use]
pub fn point_text(p: Point) -> String {
    format!("{},{}", p.x, p.y)
}

/// Line for a mouse movement that the hook changed: the position Windows proposed, the cursor position the engine set
/// instead, and the window frame that cursor position gives.
#[must_use]
pub fn pointer_hold_line(proposed: Point, cursor: Point, window: Rect) -> String {
    format!(
        "diag: pointer hold proposed={} cursor={} window={}",
        point_text(proposed),
        point_text(cursor),
        rect_text(window)
    )
}

/// Line for a button release seen by the hook: the position of the release event and the cursor position the engine
/// last set or let through.
#[must_use]
pub fn pointer_release_line(cursor: Point, expected: Point) -> String {
    format!("diag: pointer release cursor={} expected={}", point_text(cursor), point_text(expected))
}

/// Line for a grip learned from where Windows put the window: the cursor's offset from the window's top-left corner
/// before and after.
#[must_use]
pub fn pointer_grip_line(before: Point, after: Point) -> String {
    format!("diag: pointer grip before={} after={}", point_text(before), point_text(after))
}

/// Line for a held axis that landed off its target: the cursor position that puts the window on it and that window
/// position.
#[must_use]
pub fn pointer_settle_line(cursor: Point, window: Rect) -> String {
    format!("diag: pointer settle cursor={} window={}", point_text(cursor), rect_text(window))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rect_and_point_text() {
        assert_eq!(rect_text(Rect::new(1, -2, 30, 40)), "1,-2,30,40");
        assert_eq!(point_text(Point { x: -5, y: 7 }), "-5,7");
    }

    #[test]
    fn pointer_lines_text() {
        assert_eq!(
            pointer_hold_line(Point { x: 395, y: 260 }, Point { x: 400, y: 260 }, Rect::new(300, 250, 500, 450)),
            "diag: pointer hold proposed=395,260 cursor=400,260 window=300,250,500,450"
        );
        assert_eq!(
            pointer_release_line(Point { x: 398, y: -3 }, Point { x: 400, y: 260 }),
            "diag: pointer release cursor=398,-3 expected=400,260"
        );
    }

    #[test]
    fn pointer_grip_line_text() {
        // ENG-090
        assert_eq!(
            pointer_grip_line(Point { x: 100, y: 10 }, Point { x: 105, y: 10 }),
            "diag: pointer grip before=100,10 after=105,10"
        );
    }

    #[test]
    fn pointer_settle_line_text() {
        // ENG-091
        assert_eq!(
            pointer_settle_line(Point { x: 45, y: 410 }, Rect::new(0, 400, 100, 500)),
            "diag: pointer settle cursor=45,410 window=0,400,100,500"
        );
    }
}
