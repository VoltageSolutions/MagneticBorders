//! `Win32Mover`: applies move batches with `DeferWindowPos` and reads back the resulting frames.

use crate::diagnostics::*;
use crate::misc::AppLog;
use crate::util::*;
use mb_app::{Log, SlowWindows, WindowMover};
use mb_core::Rect;
use std::time::Instant;
use windows::Win32::Foundation::RECT;
use windows::Win32::UI::WindowsAndMessaging::*;

/// First failing call of a deferred batch.
struct BatchFailure {
    /// `begin`, `defer` or `end`.
    step: &'static str,
    /// Window of a failing `DeferWindowPos`, else 0.
    id: u64,
    /// Win32 error number.
    error: u32,
}

impl BatchFailure {
    fn new(step: &'static str, id: u64, e: &windows::core::Error) -> Self {
        Self { step, id, error: win32_code(e) }
    }
}

/// `WindowMover` over Win32. Falls back to per-window `SetWindowPos` and bans windows that refuse to move. Moves slow
/// windows with `SWP_ASYNCWINDOWPOS` outside the batch, at most one move in flight each (RESIZE-048, RESIZE-049).
/// With a diagnostics log it also writes the `move:` lines described in `docs/spec/engine.md`.
pub struct Win32Mover {
    shared: Shared,
    diagnostics: Option<AppLog>,
    slow: SlowWindows,
    started: Instant,
}

/// The window rectangle, or an empty rect when it cannot be read.
fn window_rect_now(id: u64) -> Rect {
    let mut r = RECT::default();
    if unsafe { GetWindowRect(hwnd_of(id), &raw mut r) }.is_ok() {
        from_rect(r)
    } else {
        Rect::new(0, 0, 0, 0)
    }
}

impl Win32Mover {
    /// Creates the mover sharing offsets and the ban list with the inventory.
    pub fn new(shared: Shared) -> Self {
        Self { shared, diagnostics: None, slow: SlowWindows::default(), started: Instant::now() }
    }

    /// Like `new`, and writes the verbose `move:` lines to `log`.
    pub fn with_diagnostics(shared: Shared, log: AppLog) -> Self {
        Self { shared, diagnostics: Some(log), slow: SlowWindows::default(), started: Instant::now() }
    }

    /// Milliseconds since the mover was created.
    fn now_ms(&self) -> u64 {
        self.started.elapsed().as_millis() as u64
    }

    /// Moves a slow window without waiting for it (RESIZE-048). A live update waits for the move in flight and keeps
    /// only the newest request; a final apply is sent behind it (RESIZE-049).
    fn move_slow(&mut self, id: u64, frame: Rect, rect: Rect, flags: SET_WINDOW_POS_FLAGS, live: bool) {
        let current = window_rect_now(id);
        let now = self.now_ms();
        if !self.slow.landed(id, current, now) && live {
            self.slow.wait(id, rect);
            if let Some(log) = self.diag() {
                log.debug(&waiting_line(id, frame));
            }
            return;
        }
        self.slow.take_waiting(id);
        let res = unsafe {
            SetWindowPos(hwnd_of(id), None, rect.l, rect.t, rect.width(), rect.height(), flags | SWP_ASYNCWINDOWPOS)
        };
        if let Err(e) = res {
            if let Some(log) = self.diag() {
                log.debug(&set_window_pos_failure_line(id, win32_code(&e)));
            }
            self.shared.banned.borrow_mut().insert(id);
            return;
        }
        self.slow.posted(id, rect, current, now);
        if let Some(log) = self.diag() {
            log.debug(&posted_line(id, frame));
        }
    }

    /// The log for the verbose `move:` lines while its debug output is on (ENG-008).
    fn diag(&self) -> Option<&AppLog> {
        self.diagnostics.as_ref().filter(|l| l.debug_enabled())
    }

    /// The window rectangle for a visual frame (RESIZE-012), or `None` when the window was never inventoried.
    fn window_rect(&self, id: u64, f: Rect) -> Option<Rect> {
        let o = self.shared.offsets.borrow().get(&id).copied()?;
        Some(Rect::new(f.l + o.l, f.t + o.t, f.r + o.r, f.b + o.b))
    }

    fn batch(items: &[(u64, Rect)], flags: SET_WINDOW_POS_FLAGS) -> Result<(), BatchFailure> {
        unsafe {
            let mut hdwp = BeginDeferWindowPos(items.len() as i32).map_err(|e| BatchFailure::new("begin", 0, &e))?;
            for &(id, r) in items {
                hdwp = DeferWindowPos(hdwp, hwnd_of(id), None, r.l, r.t, r.width(), r.height(), flags)
                    .map_err(|e| BatchFailure::new("defer", id, &e))?;
            }
            EndDeferWindowPos(hdwp).map_err(|e| BatchFailure::new("end", 0, &e))
        }
    }

    /// Writes the batch line and one line per window. `frames` are the requested visual frames, parallel to `items`
    /// (requested window rectangles); `actual` are the frames read back.
    fn log_batch(
        log: &AppLog,
        items: &[(u64, Rect)],
        frames: &[Rect],
        actual: &[Option<Rect>],
        summary: (bool, u32, u128),
    ) {
        let (deferred, flags, elapsed_us) = summary;
        let mut mismatches = 0;
        let mut lines = Vec::with_capacity(items.len());
        for (i, &(id, requested_window)) in items.iter().enumerate() {
            let mut now = RECT::default();
            let window_delta = if unsafe { GetWindowRect(hwnd_of(id), &raw mut now) }.is_ok() {
                delta(requested_window, from_rect(now))
            } else {
                Rect::new(0, 0, 0, 0)
            };
            if actual[i].is_some_and(|a| a != frames[i]) {
                mismatches += 1;
            }
            lines.push(window_line(id, frames[i], actual[i], window_delta));
        }
        let mode = if deferred { "deferred" } else { "individual" };
        log.debug(&batch_line(items.len(), mode, flags, elapsed_us, mismatches));
        for line in &lines {
            log.debug(line);
        }
    }
}

impl WindowMover for Win32Mover {
    fn apply(&mut self, moves: &[(u64, Rect)]) -> Vec<(u64, Rect)> {
        self.apply_batch(moves, false)
    }

    fn apply_live(&mut self, moves: &[(u64, Rect)]) -> Vec<(u64, Rect)> {
        self.apply_batch(moves, true)
    }

    fn busy(&mut self, id: u64) -> bool {
        if self.slow.waiting(id) {
            return true;
        }
        if !self.slow.in_flight(id) {
            return false;
        }
        let now = self.now_ms();
        !self.slow.landed(id, window_rect_now(id), now)
    }
}

impl Win32Mover {
    /// Applies the moves: slow windows without waiting (RESIZE-048), the others in one batch. `live` marks an update
    /// during the drag (RESIZE-049).
    fn apply_batch(&mut self, moves: &[(u64, Rect)], live: bool) -> Vec<(u64, Rect)> {
        let flags = SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOOWNERZORDER;
        let mut items: Vec<(u64, Rect)> = Vec::with_capacity(moves.len());
        let mut frames: Vec<Rect> = Vec::new();
        for &(id, f) in moves {
            let rect = self.window_rect(id, f);
            let banned = self.shared.banned.borrow().contains(&id);
            let hung = rect.is_some() && !banned && unsafe { IsHungAppWindow(hwnd_of(id)).as_bool() };
            let Some(rect) = rect.filter(|_| !banned && !hung) else {
                if let Some(log) = self.diag() {
                    let reason = if rect.is_none() {
                        "no-offsets"
                    } else if banned {
                        "banned"
                    } else {
                        "hung"
                    };
                    log.debug(&skip_line(id, reason));
                }
                continue;
            };
            if self.slow.slow(id) {
                self.move_slow(id, f, rect, flags, live); // RESIZE-048: never holds up the batch
                continue;
            }
            items.push((id, rect));
            if self.diag().is_some() {
                frames.push(f);
            }
        }
        if items.is_empty() {
            return vec![];
        }
        let started = Instant::now();
        let mut deferred = true;
        if let Err(failure) = Self::batch(&items, flags) {
            deferred = false;
            if let Some(log) = self.diag() {
                log.debug(&deferred_failure_line(failure.step, failure.id, failure.error));
            }
            for &(id, r) in &items {
                let res = unsafe { SetWindowPos(hwnd_of(id), None, r.l, r.t, r.width(), r.height(), flags) };
                if let Err(e) = res {
                    if let Some(log) = self.diag() {
                        log.debug(&set_window_pos_failure_line(id, win32_code(&e)));
                    }
                    self.shared.banned.borrow_mut().insert(id);
                }
            }
        }
        let elapsed_us = started.elapsed().as_micros();
        let ids: Vec<u64> = items.iter().map(|&(id, _)| id).collect();
        self.slow.batch_took(&ids, (elapsed_us / 1000) as u64); // RESIZE-048
        let actual: Vec<Option<Rect>> = items.iter().map(|&(id, _)| frame_bounds(hwnd_of(id))).collect();
        if let Some(log) = self.diag() {
            Self::log_batch(log, &items, &frames, &actual, (deferred, flags.0, elapsed_us));
        }
        // A window that failed in this batch is banned (RESIZE-008) and is not reported as applied.
        let banned = self.shared.banned.borrow();
        items
            .iter()
            .zip(actual)
            .filter(|((id, _), _)| !banned.contains(id))
            .filter_map(|(&(id, _), f)| f.map(|f| (id, f)))
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn diagnostics_log_failures_and_the_batch_for_an_invalid_window() {
        let dir = std::env::temp_dir().join(format!("mb-win32-mover-{}", std::process::id()));
        let path = dir.join("mover.log");
        let log = AppLog::open(&path, false, true);
        let shared = Shared::default();
        shared.offsets.borrow_mut().insert(0x3039, Rect::new(0, 0, 0, 0));
        let mut mover = Win32Mover::with_diagnostics(shared, log);
        let applied = mover.apply(&[(0x3039, Rect::new(0, 0, 100, 100))]);
        assert_eq!(applied, vec![]);
        let text = std::fs::read_to_string(&path).unwrap();
        assert!(text.contains("move: deferred batch failed step="));
        assert!(text.contains("move: SetWindowPos failed hwnd=0x3039"));
        assert!(text.contains("move: batch windows=1 mode=individual"));
        assert!(text.contains("move: hwnd=0x3039 requested=0,0,100,100 actual=unavailable"));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn a_window_without_offsets_is_skipped() {
        let dir = std::env::temp_dir().join(format!("mb-win32-mover-offsets-{}", std::process::id()));
        let path = dir.join("mover.log");
        let log = AppLog::open(&path, false, true);
        let mut mover = Win32Mover::with_diagnostics(Shared::default(), log);
        assert_eq!(mover.apply(&[(0x3039, Rect::new(0, 0, 100, 100))]), vec![]);
        let text = std::fs::read_to_string(&path).unwrap();
        assert!(text.contains("move: skipped hwnd=0x3039 reason=no-offsets"), "{text}");
        assert!(!text.contains("move: batch"));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn without_diagnostics_nothing_is_logged_and_banned_windows_are_skipped() {
        let shared = Shared::default();
        shared.banned.borrow_mut().insert(7);
        let mut mover = Win32Mover::new(shared);
        assert_eq!(mover.apply(&[(7, Rect::new(0, 0, 10, 10))]), vec![]);
    }
}
