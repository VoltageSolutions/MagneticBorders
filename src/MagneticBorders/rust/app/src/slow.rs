//! `SlowWindows`: which windows are too slow to wait for during a drag, and the move each one has in flight
//! (RESIZE-048, RESIZE-049). Rects are window rectangles. No OS types, so it is unit-testable. UI thread.

use mb_core::Rect;
use std::collections::{HashMap, HashSet};

/// A batch that takes longer than this marks its windows slow.
pub const SLOW_BATCH_MS: u64 = 16;
/// A slow window that applied its move this soon is no longer slow.
pub const QUICK_MS: u64 = 20;
/// A move in flight this long counts as applied, for a window that keeps its rect (for example at its minimum).
pub const LAND_TIMEOUT_MS: u64 = 250;

/// A move sent without waiting: the rect requested, the rect before it, and when it was sent.
#[derive(Clone, Copy)]
struct Flight {
    request: Rect,
    before: Rect,
    at: u64,
}

/// Bookkeeping for slow windows. See the module documentation.
#[derive(Default)]
pub struct SlowWindows {
    slow: HashSet<u64>,
    flights: HashMap<u64, Flight>,
    waiting: HashMap<u64, Rect>,
}

impl SlowWindows {
    /// Records that a batch of `ids` took `ms` milliseconds; a slow batch marks every window in it slow.
    pub fn batch_took(&mut self, ids: &[u64], ms: u64) {
        if ms > SLOW_BATCH_MS {
            self.slow.extend(ids.iter().copied());
        }
    }

    /// Whether the window is moved without waiting for it.
    #[must_use]
    pub fn slow(&self, id: u64) -> bool {
        self.slow.contains(&id)
    }

    /// Records a move sent without waiting: the rect requested and the rect before it.
    pub fn posted(&mut self, id: u64, request: Rect, before: Rect, now_ms: u64) {
        self.flights.insert(id, Flight { request, before, at: now_ms });
    }

    /// True when the window has no move in flight. A move lands when the window's rect is the request, when the
    /// rect changed, or after `LAND_TIMEOUT_MS`. A move that lands within `QUICK_MS` makes the window fast again.
    pub fn landed(&mut self, id: u64, current: Rect, now_ms: u64) -> bool {
        let Some(flight) = self.flights.get(&id).copied() else { return true };
        let age = now_ms.saturating_sub(flight.at);
        let moved = current == flight.request || current != flight.before;
        if !moved && age < LAND_TIMEOUT_MS {
            return false;
        }
        if moved && age <= QUICK_MS {
            self.slow.remove(&id);
        }
        self.flights.remove(&id);
        true
    }

    /// Whether a move was sent and has not been seen landing.
    #[must_use]
    pub fn in_flight(&self, id: u64) -> bool {
        self.flights.contains_key(&id)
    }

    /// Keeps `request` as the newest request of a window with a move in flight, replacing an older one.
    pub fn wait(&mut self, id: u64, request: Rect) {
        self.waiting.insert(id, request);
    }

    /// Removes and returns the waiting request of a window.
    pub fn take_waiting(&mut self, id: u64) -> Option<Rect> {
        self.waiting.remove(&id)
    }

    /// Whether a request is waiting.
    #[must_use]
    pub fn waiting(&self, id: u64) -> bool {
        self.waiting.contains_key(&id)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const BEFORE: Rect = Rect { l: 0, t: 0, r: 100, b: 100 };
    const REQUEST: Rect = Rect { l: 0, t: 0, r: 80, b: 100 };

    fn slow_one() -> SlowWindows {
        let mut s = SlowWindows::default();
        s.batch_took(&[1], 50);
        s
    }

    #[test]
    fn a_quick_batch_marks_nothing() {
        let mut s = SlowWindows::default();
        s.batch_took(&[1, 2], SLOW_BATCH_MS);
        assert!(!s.slow(1));
        assert!(!s.slow(2));
    }

    #[test]
    fn a_slow_batch_marks_every_window_in_it() {
        let mut s = SlowWindows::default();
        s.batch_took(&[1, 2], SLOW_BATCH_MS + 1);
        assert!(s.slow(1));
        assert!(s.slow(2));
        assert!(!s.slow(3));
    }

    #[test]
    fn a_window_without_a_flight_has_landed() {
        let mut s = SlowWindows::default();
        assert!(s.landed(1, BEFORE, 0));
        assert!(!s.in_flight(1));
    }

    #[test]
    fn a_move_is_in_flight_until_the_rect_is_the_request() {
        let mut s = slow_one();
        s.posted(1, REQUEST, BEFORE, 1000);
        assert!(s.in_flight(1));
        assert!(!s.landed(1, BEFORE, 1010));
        assert!(s.in_flight(1));
        assert!(s.landed(1, REQUEST, 1050));
        assert!(!s.in_flight(1));
        assert!(s.slow(1)); // it took 50 ms
    }

    #[test]
    fn any_change_of_the_rect_lands() {
        let mut s = SlowWindows::default();
        s.posted(1, REQUEST, BEFORE, 1000);
        assert!(s.landed(1, Rect::new(0, 0, 90, 100), 1030)); // corrected by the app
    }

    #[test]
    fn an_unchanged_rect_lands_after_the_timeout() {
        let mut s = SlowWindows::default();
        s.posted(1, REQUEST, BEFORE, 1000);
        assert!(!s.landed(1, BEFORE, 1000 + LAND_TIMEOUT_MS - 1));
        assert!(s.landed(1, BEFORE, 1000 + LAND_TIMEOUT_MS));
    }

    #[test]
    fn a_quick_landing_makes_the_window_fast_again() {
        let mut s = slow_one();
        s.posted(1, REQUEST, BEFORE, 1000);
        assert!(s.landed(1, REQUEST, 1000 + QUICK_MS));
        assert!(!s.slow(1));
    }

    #[test]
    fn a_timeout_keeps_the_window_slow() {
        let mut s = slow_one();
        s.posted(1, REQUEST, BEFORE, 1000);
        assert!(s.landed(1, BEFORE, 1000 + LAND_TIMEOUT_MS));
        assert!(s.slow(1));
    }

    #[test]
    fn only_the_newest_request_waits() {
        let mut s = SlowWindows::default();
        assert!(!s.waiting(1));
        assert_eq!(s.take_waiting(1), None);
        s.wait(1, BEFORE);
        s.wait(1, REQUEST);
        assert!(s.waiting(1));
        assert_eq!(s.take_waiting(1), Some(REQUEST));
        assert!(!s.waiting(1));
    }
}
