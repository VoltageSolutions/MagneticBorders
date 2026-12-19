//! The notice for apps running as administrator: when to ask the settings app to show it (ENG-110 to ENG-116).

use crate::ports::{Elevation, Log};

/// Decides when Magnetic Borders tells the user that it cannot move the windows of apps running as administrator,
/// as `FancyZones` does: at most once per run, not while dismissed (30 days), and not when turned off or when Magnetic
/// Borders itself runs elevated. UI thread only.
pub struct ElevatedNotice {
    elevation: Box<dyn Elevation>,
    shown: bool,
    // Whether this process is elevated, read once: it cannot change while the process runs.
    self_elevated: Option<bool>,
}

impl ElevatedNotice {
    /// How long Don't show again keeps the notice quiet (ENG-113).
    pub const DISMISS_SECONDS: i64 = 30 * 24 * 60 * 60;

    /// Creates the notice over its port.
    pub fn new(elevation: Box<dyn Elevation>) -> Self {
        Self { elevation, shown: false, self_elevated: None }
    }

    /// True once the notice was asked for in this run.
    pub fn shown(&self) -> bool {
        self.shown
    }

    /// Shows the notice when a window of `ids` that a drag would move belongs to an app running as administrator
    /// and the notice may show: `enabled` (`warnings.elevated_apps`, ENG-112), not yet shown in this run (ENG-111),
    /// not dismissed in the last 30 days (ENG-113), and Magnetic Borders not elevated (ENG-110). Returns true when it
    /// asked the settings app.
    pub fn check(&mut self, ids: &[u64], enabled: bool, log: &dyn Log) -> bool {
        if self.shown || !enabled || ids.is_empty() {
            return false;
        }
        let elevated_self = *self.self_elevated.get_or_insert_with(|| self.elevation.self_elevated());
        if elevated_self {
            return false; // ENG-110: an elevated Magnetic Borders can move them
        }
        let Some(&found) = ids.iter().find(|&&id| self.elevation.is_elevated(id)) else { return false };
        self.shown = true; // ENG-111: once per run, whatever happens next
        if let Some(at) = self.elevation.notice_dismissed_at() {
            if self.elevation.now_seconds() - at < Self::DISMISS_SECONDS {
                log.info(&format!("elevated window id={found} notice dismissed"));
                return false;
            }
        }
        let started = self.elevation.show_notice(); // ENG-114
        let what = if started { "notice shown" } else { "notice not shown: settings app not found" };
        log.info(&format!("elevated window id={found} {what}"));
        started
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::{Cell, RefCell};
    use std::collections::HashSet;
    use std::rc::Rc;

    #[derive(Default)]
    struct State {
        self_elevated: Cell<bool>,
        elevated: RefCell<HashSet<u64>>,
        dismissed_at: Cell<Option<i64>>,
        cannot_show: Cell<bool>,
        self_reads: Cell<u32>,
        shows: Cell<u32>,
    }

    const NOW: i64 = 1_800_000_000;

    struct Fake(Rc<State>);

    impl Elevation for Fake {
        fn self_elevated(&self) -> bool {
            self.0.self_reads.set(self.0.self_reads.get() + 1);
            self.0.self_elevated.get()
        }
        fn is_elevated(&self, id: u64) -> bool {
            self.0.elevated.borrow().contains(&id)
        }
        fn notice_dismissed_at(&self) -> Option<i64> {
            self.0.dismissed_at.get()
        }
        fn now_seconds(&self) -> i64 {
            NOW
        }
        fn show_notice(&self) -> bool {
            self.0.shows.set(self.0.shows.get() + 1);
            !self.0.cannot_show.get()
        }
    }

    #[derive(Default)]
    struct Lines(RefCell<Vec<String>>);

    impl Log for Lines {
        fn info(&self, msg: &str) {
            self.0.borrow_mut().push(msg.to_string());
        }
        fn debug(&self, msg: &str) {
            self.0.borrow_mut().push(msg.to_string());
        }
    }

    fn rig(elevated: &[u64]) -> (ElevatedNotice, Rc<State>, Lines) {
        let state = Rc::new(State::default());
        state.elevated.borrow_mut().extend(elevated);
        (ElevatedNotice::new(Box::new(Fake(state.clone()))), state, Lines::default())
    }

    #[test]
    fn shows_when_a_window_belongs_to_an_app_running_as_administrator() {
        // ENG-110, ENG-114
        let (mut n, s, log) = rig(&[2]);
        assert!(n.check(&[1, 2], true, &log));
        assert_eq!(s.shows.get(), 1);
        assert!(n.shown());
        assert_eq!(*log.0.borrow(), ["elevated window id=2 notice shown"]);
    }

    #[test]
    fn stays_quiet_when_no_window_is_elevated() {
        // ENG-110
        let (mut n, s, log) = rig(&[]);
        assert!(!n.check(&[1, 2], true, &log));
        assert!(!n.check(&[], true, &log));
        assert_eq!(s.shows.get(), 0);
        assert!(!n.shown());
        assert!(log.0.borrow().is_empty());
    }

    #[test]
    fn shows_at_most_once_per_run() {
        // ENG-111
        let (mut n, s, log) = rig(&[1]);
        assert!(n.check(&[1], true, &log));
        assert!(!n.check(&[1], true, &log));
        assert_eq!(s.shows.get(), 1);
    }

    #[test]
    fn never_shows_when_magnetic_borders_runs_as_administrator() {
        // ENG-110
        let (mut n, s, log) = rig(&[1]);
        s.self_elevated.set(true);
        assert!(!n.check(&[1], true, &log));
        assert!(!n.check(&[1], true, &log));
        assert_eq!((s.shows.get(), s.self_reads.get()), (0, 1));
    }

    #[test]
    fn never_shows_when_turned_off() {
        // ENG-112
        let (mut n, s, log) = rig(&[1]);
        assert!(!n.check(&[1], false, &log));
        assert_eq!(s.shows.get(), 0);
        assert!(n.check(&[1], true, &log));
    }

    #[test]
    fn dont_show_again_keeps_it_quiet_for_30_days() {
        // ENG-113
        let (mut n, s, log) = rig(&[1]);
        s.dismissed_at.set(Some(NOW - ElevatedNotice::DISMISS_SECONDS + 1));
        assert!(!n.check(&[1], true, &log));
        assert!(!n.check(&[1], true, &log));
        assert_eq!(s.shows.get(), 0);
        assert_eq!(*log.0.borrow(), ["elevated window id=1 notice dismissed"]);
    }

    #[test]
    fn shows_again_30_days_after_dont_show_again() {
        // ENG-113
        let (mut n, s, log) = rig(&[1]);
        s.dismissed_at.set(Some(NOW - ElevatedNotice::DISMISS_SECONDS));
        assert!(n.check(&[1], true, &log));
    }

    #[test]
    fn reports_when_the_settings_app_cannot_be_started() {
        // ENG-114, ENG-115
        let (mut n, s, log) = rig(&[1]);
        s.cannot_show.set(true);
        assert!(!n.check(&[1], true, &log));
        assert!(!n.check(&[1], true, &log));
        assert_eq!(s.shows.get(), 1);
        assert_eq!(*log.0.borrow(), ["elevated window id=1 notice not shown: settings app not found"]);
    }
}
