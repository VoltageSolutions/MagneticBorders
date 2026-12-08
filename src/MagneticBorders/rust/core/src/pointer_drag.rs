//! `PointerDrag`: magnetic attraction driven by the mouse cursor during a move (SNAP-070 to SNAP-082). No OS types.

use crate::{Attraction, Point, Rect};

/// The smallest grip change a report may make while the cursor moves (SNAP-080).
pub const MIN_GRIP_STEP: i32 = 2;
/// The smallest distance a report must be off the grip to count as lag (SNAP-081).
pub const MIN_LAG_PX: i32 = 16;
/// Reports in a row that must be off by more than `lag_limit()` before the drag stops holding (SNAP-081).
pub const LAG_REPORTS: u32 = 2;

/// Returns `frame` with its edges on the vertical axis (left and right) or the horizontal axis taken from `from`.
fn with_axis(frame: &Rect, from: &Rect, vertical: bool) -> Rect {
    if vertical {
        Rect::new(from.l, frame.t, from.r, frame.b)
    } else {
        Rect::new(frame.l, from.t, frame.r, from.b)
    }
}

/// What a location report taught: the grip before and after when it changed, and where the cursor must go when a held
/// axis landed off its target (SNAP-078).
#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub struct Observation {
    /// The grip before and after, when it changed.
    pub grip: Option<(Point, Point)>,
    /// Where the cursor must go so Windows puts the window on its target.
    pub cursor: Option<Point>,
}

/// Runs an `Attraction` from mouse movement instead of from window positions. Windows keeps the window, or the
/// grabbed edges of a resize, at a fixed offset from the cursor, so holding the window means holding the cursor: on a held axis the cursor
/// stays put while the mouse's movement builds up in the free position, and on a free axis the cursor goes where
/// the mouse sends it. Windows then moves the window to the held position itself; when the grip turns out wrong, the
/// cursor is moved once more (SNAP-078). Single-threaded and pure: the caller supplies the clock.
#[derive(Debug)]
pub struct PointerDrag {
    attraction: Attraction,
    /// The attraction as it was at the start, for `drop` (SNAP-082).
    fresh: Attraction,
    frame0: Rect,
    cursor0: Point,
    cursor: Point,
    free: Rect,
    seen: Option<Point>,
    /// The cursor at the last report (SNAP-080).
    seen_cursor: Option<Point>,
    /// Reports in a row off the grip by more than `lag_limit()` (SNAP-081).
    lag_reports: u32,
    /// The window does not follow the cursor (SNAP-081).
    lagging: bool,
    /// A held-axis correction was made and has not been seen to land.
    settling_x: bool,
    settling_y: bool,
}

impl PointerDrag {
    /// Starts from the window's frame and the cursor position at the same moment.
    pub fn new(attraction: Attraction, frame: Rect, cursor: Point) -> Self {
        Self {
            fresh: attraction.clone(),
            attraction,
            frame0: frame,
            cursor0: cursor,
            cursor,
            free: frame,
            seen: None,
            seen_cursor: None,
            lag_reports: 0,
            lagging: false,
            settling_x: false,
            settling_y: false,
        }
    }

    /// Learns the grip from where Windows put the window (SNAP-077, SNAP-078). Windows puts the window at the cursor
    /// position it was given minus the grip, so the cursor returned by the last move minus `frame` is the grip. When
    /// two reports in a row give the same grip, the free axes take it. A held axis takes it too when the window landed
    /// off its target, and the result then names the cursor position that puts the window on the target. After such a
    /// correction the axis waits until a report shows the window on the target before it corrects again. While the
    /// cursor moves, a report may change the grip by at most `grip_step()`, so a window that lags behind the cursor
    /// does not teach its lag (SNAP-080).
    pub fn observe(&mut self, frame: Rect) -> Observation {
        let a = &self.attraction;
        let seen = Point { x: self.cursor.x - a.anchor(&frame, true), y: self.cursor.y - a.anchor(&frame, false) };
        let repeated = self.seen == Some(seen);
        self.seen = Some(seen);
        // SNAP-080: whether the cursor stood still on each axis since the report before, and how far it went.
        let travel = self
            .seen_cursor
            .map_or(Point { x: 0, y: 0 }, |c| Point { x: (self.cursor.x - c.x).abs(), y: (self.cursor.y - c.y).abs() });
        let still_x = self.seen_cursor.is_some() && travel.x == 0;
        let still_y = self.seen_cursor.is_some() && travel.y == 0;
        self.seen_cursor = Some(self.cursor);
        if self.lagging {
            return Observation::default();
        }
        let held_x = self.attraction.held_x();
        let held_y = self.attraction.held_y();
        let before = self.grip();
        // SNAP-081: a window far off the grip, report after report, does not follow the cursor. A report can trail the
        // cursor by up to the distance it went since the report before, so that much does not count. A window that
        // Windows resized for another monitor's DPI really has a new grip (SNAP-080), so it does not count either.
        let moving_window = self.attraction.config().edges.iter().all(|&e| e);
        let rescaled =
            moving_window && (frame.width() != self.frame0.width() || frame.height() != self.frame0.height());
        let limit = self.lag_limit();
        let off = (self.attraction.moves_axis(true) && (seen.x - before.x).abs() > limit + travel.x)
            || (self.attraction.moves_axis(false) && (seen.y - before.y).abs() > limit + travel.y);
        self.lag_reports = if off && !rescaled { self.lag_reports + 1 } else { 0 };
        if self.lag_reports >= LAG_REPORTS {
            self.lagging = true;
            return Observation::default();
        }
        // SNAP-078: a correction has landed once a report shows the window where the cursor puts it.
        if !held_x || seen.x == before.x {
            self.settling_x = false;
        }
        if !held_y || seen.y == before.y {
            self.settling_y = false;
        }
        if !repeated {
            return Observation::default(); // the cursor may have moved on before Windows reported this frame
        }

        let target = self.window();
        let mut corrected = false;
        // SNAP-080: a report taken while the window lags behind the cursor shows its lag, not the grip. A change of
        // more than `grip_step()` counts only when Windows resized a moved window (another monitor's DPI), or, on a
        // free axis, when the cursor stood still since the report before, so the window has caught up.
        let step = self.grip_step();
        let take_x = rescaled || (seen.x - before.x).abs() <= step || (!held_x && still_x);
        let take_y = rescaled || (seen.y - before.y).abs() <= step || (!held_y && still_y);
        // SNAP-077: a free axis takes the grip. SNAP-078: a held axis takes it only when the window landed off its
        // target and no earlier correction is still on its way, since reports from before it would teach the wrong
        // grip.
        // An axis whose edges stay put (the other axis of a side resize) has no grip to learn.
        if self.attraction.moves_axis(true) && take_x && (!held_x || (!self.settling_x && seen.x != before.x)) {
            self.frame0 = with_axis(&self.frame0, &frame, true);
            self.cursor0.x = self.cursor.x;
            if held_x {
                let a = &self.attraction;
                self.cursor.x = self.cursor0.x + a.anchor(&target, true) - a.anchor(&self.frame0, true);
                self.settling_x = true;
                corrected = true;
            }
        }
        if self.attraction.moves_axis(false) && take_y && (!held_y || (!self.settling_y && seen.y != before.y)) {
            self.frame0 = with_axis(&self.frame0, &frame, false);
            self.cursor0.y = self.cursor.y;
            if held_y {
                let a = &self.attraction;
                self.cursor.y = self.cursor0.y + a.anchor(&target, false) - a.anchor(&self.frame0, false);
                self.settling_y = true;
                corrected = true;
            }
        }
        let after = self.grip();
        let mut out = Observation { grip: (after != before).then_some((before, after)), cursor: None };
        if corrected {
            out.cursor = Some(self.cursor);
            self.seen = None; // the next two reports must come from the new cursor position
            self.seen_cursor = None;
        }
        out
    }

    /// The largest grip change a report may make while the cursor moves: half the breakaway distance, and at least
    /// `MIN_GRIP_STEP` (SNAP-080).
    pub fn grip_step(&self) -> i32 {
        (self.attraction.config().breakaway / 2).max(MIN_GRIP_STEP)
    }

    /// How far a report must be off the grip, beyond the cursor's travel since the report before, to count as lag:
    /// twice the breakaway distance, and at least `MIN_LAG_PX` (SNAP-081).
    pub fn lag_limit(&self) -> i32 {
        (self.attraction.config().breakaway * 2).max(MIN_LAG_PX)
    }

    /// True once `LAG_REPORTS` reports in a row showed the window more than `lag_limit()` off the grip: the window
    /// does not follow the cursor, so the drag holds nothing and learns nothing more (SNAP-081).
    pub fn lagging(&self) -> bool {
        self.lagging
    }

    /// For a drag that is `lagging()` or holds an edge: where the attraction puts the window dropped at `frame`, as
    /// if the drag had just reached it, or `None` when that is `frame` itself or neither applies (SNAP-082).
    pub fn drop_at(&self, frame: Rect, now_ms: u64) -> Option<Rect> {
        if !self.lagging && !self.attraction.held() {
            return None;
        }
        // No speed and no history, so a line within the pull-in distance takes the edge.
        let mut fresh = self.fresh.clone();
        let held = fresh.update(&frame, now_ms);
        (held != frame).then_some(held)
    }

    /// The grip the cursor positions are worked out with: the cursor's offset from the window's top-left corner for
    /// a move, or from the grabbed edges for a resize (SNAP-091).
    pub fn grip(&self) -> Point {
        let a = &self.attraction;
        Point { x: self.cursor0.x - a.anchor(&self.frame0, true), y: self.cursor0.y - a.anchor(&self.frame0, false) }
    }

    /// Takes the position Windows is about to give the cursor and returns where the cursor must go instead. The
    /// result equals `proposed` when nothing is held, and always once the window does not follow the cursor
    /// (SNAP-081).
    pub fn move_cursor(&mut self, proposed: Point, now_ms: u64) -> Point {
        if self.lagging {
            self.cursor = proposed;
            return proposed;
        }
        let dx = proposed.x - self.cursor.x;
        let dy = proposed.y - self.cursor.y;
        let held_x = self.attraction.held_x();
        let held_y = self.attraction.held_y();
        // SNAP-071: a held axis builds up the mouse's movement; a free axis follows the cursor, so a free position
        // left far out by an earlier hold starts again from where the window is.
        let a = &self.attraction;
        self.free = if held_x {
            a.shift(&self.free, dx, 0)
        } else {
            with_axis(&self.free, &a.shift(&self.frame0, proposed.x - self.cursor0.x, 0), true)
        };
        self.free = if held_y {
            a.shift(&self.free, 0, dy)
        } else {
            with_axis(&self.free, &a.shift(&self.frame0, 0, proposed.y - self.cursor0.y), false)
        };

        let held = self.attraction.update(&self.free, now_ms);
        // SNAP-072: the cursor goes where the held window position puts it. On an axis whose edges stay put (the other
        // axis of a side resize) the cursor goes where the mouse sends it.
        let a = &self.attraction;
        let mut out = Point {
            x: self.cursor0.x + a.anchor(&held, true) - a.anchor(&self.frame0, true),
            y: self.cursor0.y + a.anchor(&held, false) - a.anchor(&self.frame0, false),
        };
        if !a.moves_axis(true) {
            out.x = proposed.x;
        }
        if !a.moves_axis(false) {
            out.y = proposed.y;
        }
        // SNAP-073: an axis let go in this move carries on from where the cursor is, so neither the cursor nor the
        // window jumps.
        if held_x && !self.attraction.held_x() {
            out.x = self.cursor.x + dx;
        }
        if held_y && !self.attraction.held_y() {
            out.y = self.cursor.y + dy;
        }
        self.settling_x &= self.attraction.held_x();
        self.settling_y &= self.attraction.held_y();
        self.cursor = out;
        out
    }

    /// The attraction, for its events and counters.
    pub fn attraction(&mut self) -> &mut Attraction {
        &mut self.attraction
    }

    /// The cursor position returned by the last move (the start position before the first).
    pub fn cursor(&self) -> Point {
        self.cursor
    }

    /// The window position that matches the cursor returned by the last move.
    pub fn window(&self) -> Rect {
        self.attraction.shift(&self.frame0, self.cursor.x - self.cursor0.x, self.cursor.y - self.cursor0.y)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{AttractionConfig, SideTargets};

    const WORK: Rect = Rect { l: 0, t: 0, r: 1000, b: 800 };
    /// The dragged window: 100x100 at (100, 400), grabbed with the cursor at (150, 410).
    const FRAME: Rect = Rect { l: 100, t: 400, r: 200, b: 500 };
    const GRAB: Point = Point { x: 150, y: 410 };

    fn pt(x: i32, y: i32) -> Point {
        Point { x, y }
    }

    /// A `PointerDrag` with only screen edges as targets and a clock that advances 100 ms per move (never fast).
    /// Windows reports each mouse movement as the cursor's position plus that movement, so `nudge` does the same.
    struct Rig {
        d: PointerDrag,
        cursor: Point,
        t: u64,
    }

    impl Rig {
        fn new() -> Self {
            Self {
                d: PointerDrag::new(
                    Attraction::from_frames(AttractionConfig::default(), &[], WORK, SideTargets::default()),
                    FRAME,
                    GRAB,
                ),
                cursor: GRAB,
                t: 0,
            }
        }

        fn nudge(&mut self, dx: i32, dy: i32) -> Point {
            self.t += 100;
            self.cursor = self.d.move_cursor(pt(self.cursor.x + dx, self.cursor.y + dy), self.t);
            self.cursor
        }
    }

    #[test]
    fn the_cursor_goes_where_the_mouse_sends_it_when_nothing_is_held() {
        // SNAP-072
        let mut r = Rig::new();
        assert_eq!(r.nudge(10, 10), pt(160, 420));
        assert_eq!(r.d.window(), Rect::new(110, 410, 210, 510));
        assert!(!r.d.attraction().held());
    }

    #[test]
    fn pull_in_moves_the_cursor_so_the_window_lands_on_the_line() {
        // SNAP-040, SNAP-072: the left edge would be at 10, so the cursor lands 10 px further left.
        let mut r = Rig::new();
        assert_eq!(r.nudge(-90, 0), pt(50, 410));
        assert_eq!(r.d.window().l, 0);
        assert!(r.d.attraction().held_x());
    }

    #[test]
    fn a_held_axis_keeps_the_cursor_still_while_the_other_axis_slides() {
        // SNAP-022, SNAP-071
        let mut r = Rig::new();
        r.nudge(-90, 0); // held at x = 0, cursor x 50
        assert_eq!(r.nudge(-5, 40), pt(50, 450)); // pushing left and down: only y moves
        assert_eq!(r.nudge(8, 50), pt(50, 500)); // a small wiggle right: x stays
        assert_eq!(r.d.window(), Rect::new(0, 490, 100, 590));
    }

    #[test]
    fn breakaway_lets_go_without_a_jump() {
        // SNAP-041, SNAP-073
        let mut r = Rig::new();
        r.nudge(-90, 0); // free left edge 10, held at 0, cursor x 50
                         // Push left: the free position builds up (0, then -20) while the cursor stays.
        assert_eq!(r.nudge(-10, 0), pt(50, 410));
        assert_eq!(r.nudge(-20, 0), pt(50, 410));
        // The next push takes the free position to -25, past the 24 px breakaway: the cursor moves by this push only.
        assert_eq!(r.nudge(-5, 0), pt(45, 410));
        assert!(!r.d.attraction().held_x());
        assert_eq!(r.d.window().l, -5);
    }

    #[test]
    fn after_breakaway_the_line_waits_until_the_window_leaves_the_zone() {
        // SNAP-042, SNAP-074
        let mut r = Rig::new();
        r.nudge(-90, 0);
        r.nudge(-30, 0);
        r.nudge(-5, 0); // let go, window left edge at -5
        assert!(!r.d.attraction().held_x());
        // Back toward the line: still blocked, the cursor moves freely.
        assert_eq!(r.nudge(10, 0), pt(55, 410));
        assert!(!r.d.attraction().held_x());
        // Out of the zone (left edge 25, more than 16 px away), then back in: held again.
        assert_eq!(r.nudge(20, 0), pt(75, 410));
        assert_eq!(r.nudge(-10, 0), pt(50, 410));
        assert!(r.d.attraction().held_x());
    }

    #[test]
    fn a_corner_holds_the_cursor_on_both_axes() {
        // SNAP-021: left edge 10 from 0 and bottom edge 795 from 800: both pulled.
        let mut r = Rig::new();
        assert_eq!(r.nudge(-90, 295), pt(50, 710));
        assert_eq!(r.nudge(-3, 3), pt(50, 710));
        assert_eq!(r.d.window(), Rect::new(0, 700, 100, 800));
    }

    #[test]
    fn a_fast_move_passes_through_the_line() {
        // SNAP-012
        let mut d = PointerDrag::new(
            Attraction::from_frames(AttractionConfig::default(), &[], WORK, SideTargets::default()),
            FRAME,
            GRAB,
        );
        d.move_cursor(pt(150, 410), 0); // the first move gives the speed its first sample
                                        // 90 px in 10 ms is 9000 px/s: nothing is held.
        assert_eq!(d.move_cursor(pt(60, 410), 10), pt(60, 410));
        assert!(!d.attraction().held());
    }

    #[test]
    fn two_matching_reports_teach_the_grip() {
        // SNAP-077: the grip measured at the start is (50, 10), but Windows really keeps the window 45 px left of
        // the cursor.
        let mut r = Rig::new();
        r.nudge(10, 0); // cursor 160: Windows puts the window at 115
        assert_eq!(r.d.observe(Rect::new(115, 400, 215, 500)).grip, None); // one report could be stale
        let seen = r.d.observe(Rect::new(115, 400, 215, 500));
        assert_eq!(seen.grip, Some((pt(50, 10), pt(45, 10))));
        assert_eq!(seen.cursor, None); // a free axis moves nothing
                                       // Pulled in to the left screen edge, the cursor goes where Windows puts the window exactly on it.
        assert_eq!(r.nudge(-105, 0), pt(45, 410));
        assert!(r.d.attraction().held_x());
    }

    #[test]
    fn different_reports_teach_nothing() {
        // SNAP-077
        let mut r = Rig::new();
        r.nudge(10, 0);
        assert_eq!(r.d.observe(Rect::new(115, 400, 215, 500)).grip, None);
        r.nudge(10, 0);
        assert_eq!(r.d.observe(Rect::new(115, 400, 215, 500)).grip, None); // the cursor moved on: 170 - 115 differs
        assert_eq!(r.d.grip(), pt(50, 10));
    }

    #[test]
    fn the_grip_step_is_half_the_breakaway() {
        // SNAP-080
        assert_eq!(Rig::new().d.grip_step(), 12);
        let cfg = AttractionConfig { pull_in: 0, breakaway: 0, ..AttractionConfig::default() };
        let d = PointerDrag::new(Attraction::from_frames(cfg, &[], WORK, SideTargets::default()), FRAME, GRAB);
        assert_eq!(d.grip_step(), MIN_GRIP_STEP);
    }

    #[test]
    fn a_lagging_window_does_not_teach_its_lag_while_the_cursor_moves() {
        // SNAP-080
        let mut r = Rig::new();
        // The cursor goes to 250, where the window belongs at 200.
        r.nudge(100, 0);
        // A slow app trails the cursor by a steady 30 px while both move, so two reports in a row agree.
        r.d.observe(Rect::new(170, 400, 270, 500));
        r.nudge(10, 0); // cursor 260
        assert_eq!(r.d.observe(Rect::new(180, 400, 280, 500)).grip, None);
        assert!(!r.d.lagging());
        assert_eq!(r.d.grip(), pt(50, 10));
        // Pulled in to the left screen edge with the grip from the start, not the lag.
        assert_eq!(r.nudge(-205, 0), pt(50, 410));
        assert!(r.d.attraction().held_x());
    }

    #[test]
    fn a_large_grip_change_counts_once_the_cursor_stood_still() {
        // SNAP-080
        let mut r = Rig::new();
        r.nudge(100, 0);
        // The cursor is at 250. The window really is 30 px further left of the cursor than at the start: the reports agree while the
        // cursor stands still.
        r.d.observe(Rect::new(170, 400, 270, 500));
        r.d.observe(Rect::new(170, 400, 270, 500));
        assert_eq!(r.d.observe(Rect::new(170, 400, 270, 500)).grip, None); // learned on the second report already
        assert_eq!(r.d.grip(), pt(80, 10));
    }

    #[test]
    fn a_small_grip_change_counts_while_the_cursor_moves() {
        // SNAP-077, SNAP-080
        let mut r = Rig::new();
        r.nudge(10, 0); // cursor 160
        r.d.observe(Rect::new(115, 400, 215, 500));
        r.nudge(0, 0);
        let seen = r.d.observe(Rect::new(115, 400, 215, 500));
        assert_eq!(seen.grip.map(|g| g.1), Some(pt(45, 10)));
    }

    #[test]
    fn a_resized_window_teaches_its_grip_at_once() {
        // SNAP-080: Windows rescales a window that moves to a monitor with another DPI, so the grip really changes.
        let mut r = Rig::new();
        r.nudge(100, 0); // cursor 250
        r.d.observe(Rect::new(130, 400, 255, 525));
        r.nudge(0, 0);
        let seen = r.d.observe(Rect::new(130, 400, 255, 525));
        assert_eq!(seen.grip.map(|g| g.1), Some(pt(120, 10)));
    }

    #[test]
    fn a_held_axis_far_off_its_target_is_not_corrected() {
        // SNAP-080
        let mut r = Rig::new();
        // Held at x = 0 with the cursor at x = 50.
        r.nudge(-90, 0);
        // A slow app still shows the window 60 px to the right; the cursor stays where it holds the window.
        r.d.observe(Rect::new(60, 400, 160, 500));
        let seen = r.d.observe(Rect::new(60, 400, 160, 500));
        assert_eq!(seen, Observation::default());
        assert_eq!(r.d.cursor(), pt(50, 410));
    }

    #[test]
    fn the_lag_limit_is_twice_the_breakaway() {
        // SNAP-081
        assert_eq!(Rig::new().d.lag_limit(), 48);
        let cfg = AttractionConfig { pull_in: 0, breakaway: 0, ..AttractionConfig::default() };
        let d = PointerDrag::new(Attraction::from_frames(cfg, &[], WORK, SideTargets::default()), FRAME, GRAB);
        assert_eq!(d.lag_limit(), MIN_LAG_PX);
    }

    /// A rig whose window fell 70 px behind the cursor in two reports in a row.
    fn lagging_rig() -> Rig {
        let mut r = Rig::new();
        // The cursor goes to 250, where the window belongs at 200.
        r.nudge(100, 0);
        r.d.observe(Rect::new(130, 400, 230, 500));
        assert!(!r.d.lagging());
        // The cursor goes to 260.
        r.nudge(10, 0);
        assert_eq!(r.d.observe(Rect::new(140, 400, 240, 500)), Observation::default());
        assert!(r.d.lagging());
        r
    }

    #[test]
    fn a_window_far_behind_the_cursor_stops_the_hold() {
        // SNAP-081: from now on the cursor goes where the mouse sends it, even next to the screen edge, and nothing
        // is learned.
        let mut r = lagging_rig();
        assert_eq!(r.nudge(-205, 0), pt(55, 410));
        assert!(!r.d.attraction().held_x());
        r.d.observe(Rect::new(5, 400, 105, 500));
        assert_eq!(r.d.observe(Rect::new(5, 400, 105, 500)).grip, None);
        assert_eq!(r.d.grip(), pt(50, 10));
    }

    #[test]
    fn a_lagging_drag_puts_the_dropped_window_on_a_line() {
        // SNAP-082: nothing held and not lagging, so the window is under the cursor.
        assert_eq!(Rig::new().d.drop_at(Rect::new(5, 400, 105, 500), 1000), None);
        let r = lagging_rig();
        // Dropped 5 px from the left screen edge: put on it. Dropped far from every line: left where it is.
        assert_eq!(r.d.drop_at(Rect::new(5, 400, 105, 500), 1000), Some(Rect::new(0, 400, 100, 500)));
        assert_eq!(r.d.drop_at(Rect::new(300, 400, 400, 500), 1000), None);
    }

    #[test]
    fn a_held_window_dropped_off_its_line_is_put_on_it() {
        // SNAP-082: held at x = 0
        let mut r = Rig::new();
        r.nudge(-90, 0);
        assert_eq!(r.d.drop_at(Rect::new(7, 400, 107, 500), 1000), Some(Rect::new(0, 400, 100, 500)));
        assert_eq!(r.d.drop_at(Rect::new(0, 400, 100, 500), 1000), None); // already on the line
    }

    #[test]
    fn a_late_report_during_a_fast_move_is_not_lag() {
        // SNAP-081: each report shows the window where the cursor was 60 px earlier.
        let mut r = Rig::new();
        r.d.observe(FRAME);
        r.nudge(60, 0);
        r.d.observe(FRAME);
        r.nudge(60, 0);
        r.d.observe(Rect::new(160, 400, 260, 500));
        assert!(!r.d.lagging());
    }

    #[test]
    fn one_report_far_off_is_not_lag() {
        // SNAP-081
        let mut r = Rig::new();
        r.nudge(100, 0);
        r.d.observe(Rect::new(130, 400, 230, 500));
        r.d.observe(Rect::new(200, 400, 300, 500)); // the window caught up
        r.d.observe(Rect::new(130, 400, 230, 500));
        assert!(!r.d.lagging());
    }

    #[test]
    fn a_rescaled_window_is_not_lag() {
        // SNAP-080, SNAP-081
        let mut r = Rig::new();
        r.nudge(100, 0);
        r.d.observe(Rect::new(130, 400, 255, 525));
        r.d.observe(Rect::new(130, 400, 255, 525));
        assert!(!r.d.lagging());
    }

    #[test]
    fn a_held_axis_on_its_target_changes_nothing() {
        // SNAP-078
        let mut r = Rig::new();
        r.nudge(-90, 0); // held at x = 0, cursor x 50
        assert_eq!(r.d.observe(Rect::new(0, 400, 100, 500)).cursor, None);
        assert_eq!(r.d.observe(Rect::new(0, 400, 100, 500)), Observation::default());
    }

    #[test]
    fn a_held_axis_off_its_target_moves_the_cursor_onto_it() {
        // SNAP-078: Windows really keeps the window 45 px left of the cursor, so it landed at 5.
        let mut r = Rig::new();
        r.nudge(-90, 0); // held at x = 0, cursor x 50
        assert_eq!(r.d.observe(Rect::new(5, 400, 105, 500)).cursor, None); // one report could be stale
        let seen = r.d.observe(Rect::new(5, 400, 105, 500));
        assert_eq!(seen.grip, Some((pt(50, 10), pt(45, 10))));
        assert_eq!(seen.cursor, Some(pt(45, 410)));
        assert_eq!(r.d.cursor(), pt(45, 410));
        assert_eq!(r.d.window(), Rect::new(0, 400, 100, 500));
        assert!(r.d.attraction().held_x());
        // The mouse keeps pushing into the edge: the cursor stays where it now puts the window on it.
        r.cursor = r.d.cursor();
        assert_eq!(r.nudge(-3, 0), pt(45, 410));
    }

    #[test]
    fn reports_from_before_a_correction_are_ignored() {
        // SNAP-078
        let mut r = Rig::new();
        r.nudge(-90, 0);
        r.d.observe(Rect::new(5, 400, 105, 500));
        assert!(r.d.observe(Rect::new(5, 400, 105, 500)).cursor.is_some()); // cursor now 45
                                                                            // Two late reports of the old position would teach a grip of 40: they are ignored until the window lands.
        assert_eq!(r.d.observe(Rect::new(5, 400, 105, 500)).cursor, None);
        assert_eq!(r.d.observe(Rect::new(5, 400, 105, 500)).cursor, None);
        assert_eq!(r.d.grip(), pt(45, 10));
        // The window lands on the edge; a later miss is corrected again.
        r.d.observe(Rect::new(0, 400, 100, 500));
        r.d.observe(Rect::new(0, 400, 100, 500));
        r.d.observe(Rect::new(2, 400, 102, 500));
        assert_eq!(r.d.observe(Rect::new(2, 400, 102, 500)).cursor, Some(pt(43, 410)));
    }

    /// Two windows with a slot between them exactly as wide as the dragged window: A ends at x = 100 and B starts
    /// at x = 200 (the snap trap, SNAP-044).
    const SLOT: [Rect; 2] = [Rect { l: 0, t: 300, r: 100, b: 600 }, Rect { l: 200, t: 300, r: 300, b: 600 }];

    /// Pushes the mouse `steps` times by `dx` and returns the window's left edge after each push.
    fn push_x(d: &mut PointerDrag, dx: i32, steps: u64) -> Vec<i32> {
        let mut cursor = GRAB;
        (1..=steps)
            .map(|i| {
                cursor = d.move_cursor(pt(cursor.x + dx, cursor.y), i * 16);
                d.window().l
            })
            .collect()
    }

    fn slot_drag(frame: Rect) -> PointerDrag {
        PointerDrag::new(
            Attraction::from_frames(AttractionConfig::default(), &SLOT, WORK, SideTargets::default()),
            frame,
            GRAB,
        )
    }

    #[test]
    fn a_window_that_fits_a_slot_can_be_dragged_out() {
        // SNAP-044, SNAP-045: the window never moves against the mouse, and it ends well outside the slot
        for (dx, pull_in) in [(1, 16), (-1, 16), (1, 0), (-1, 0)] {
            let cfg = AttractionConfig { pull_in, ..AttractionConfig::default() };
            let mut d =
                PointerDrag::new(Attraction::from_frames(cfg, &SLOT, WORK, SideTargets::default()), FRAME, GRAB);
            let lefts = push_x(&mut d, dx, 120);
            for (i, w) in lefts.windows(2).enumerate() {
                assert!(if dx > 0 { w[1] >= w[0] } else { w[1] <= w[0] }, "dx {dx} pull-in {pull_in} step {}", i + 1);
            }
            assert!((lefts[lefts.len() - 1] - FRAME.l).abs() > 40, "dx {dx} pull-in {pull_in}");
        }
    }

    #[test]
    fn a_window_slightly_narrower_than_a_slot_can_be_dragged_out() {
        // SNAP-044: a 10 px gap to B
        let lefts = push_x(&mut slot_drag(Rect::new(100, 400, 190, 500)), 1, 120);
        for (i, w) in lefts.windows(2).enumerate() {
            assert!(w[1] >= w[0], "step {}", i + 1);
        }
        assert!(lefts[lefts.len() - 1] > 160);
    }

    #[test]
    fn a_resize_moves_only_the_grabbed_edge_and_learns_its_grip() {
        // SNAP-090, SNAP-091: only the right edge follows the cursor, which holds it 10 px left of the edge at 200
        let cfg = AttractionConfig { edges: [false, false, true, false], ..AttractionConfig::default() };
        let mut d =
            PointerDrag::new(Attraction::from_frames(cfg, &[], WORK, SideTargets::default()), FRAME, pt(190, 450));
        assert_eq!(d.grip(), pt(-10, 50));
        assert_eq!(d.move_cursor(pt(240, 470), 100), pt(240, 470));
        assert_eq!(d.window(), Rect::new(100, 400, 250, 500)); // wider, nothing else moved
                                                               // Windows really keeps the right edge 12 px right of the cursor: two reports teach that grip.
        let _ = d.observe(Rect::new(100, 400, 252, 500));
        let _ = d.observe(Rect::new(100, 400, 252, 500));
        assert_eq!(d.grip().x, -12);
        // Pulled to the screen edge at 1000: the cursor goes where Windows puts the edge on the line.
        assert_eq!(d.move_cursor(pt(980, 470), 200).x, 988);
        assert_eq!(d.window().r, 1000);
    }
}
