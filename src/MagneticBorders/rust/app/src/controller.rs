//! `DragController`: the drag state machine (Idle, Classifying, Resizing, Moving, Ignoring) plus the post-drag
//! verify step.

use crate::diagnostics::{pointer_grip_line, pointer_hold_line, pointer_release_line, pointer_settle_line};
use crate::ports::*;
use mb_core::{
    build_seam, make_target, propagate, screen_side_targets, Attraction, AttractionConfig, AttractionEvent, Config,
    Edge, Point, PointerDrag, Rect, ReleaseReason, Seam, TargetKind,
};
use std::collections::HashMap;
use std::fmt::Write;
use std::rc::Rc;

const THROTTLE_MS: u64 = 8;
const SETTLE_MS: u64 = 150;
/// SNAP-078: how long a pointer-held move may go without a location report before the window position is read again.
const POINTER_QUIET_MS: u64 = 50;
const VERIFY_MS: u64 = 60;
/// SNAP-102: how long the window of a Grab And Move drag must stand still after the overlay is hidden.
const TOOL_END_MS: u64 = 50;

/// Drag seen at start, not yet classified as a resize or a move. `coupling_on` and `attraction_on` are the switches as they
/// were at drag start.
struct Drag {
    id: u64,
    start: Rect,
    snap: Snapshot,
    t0: u64,
    coupling_on: bool,
    attraction_on: bool,
    /// The window's frame and the cursor at the start of the drag, for the grip (SNAP-079).
    grip: Option<(Rect, Point)>,
}

/// How a move drag holds the window: by moving it back after Windows moves it, or by holding the cursor (SNAP-070).
enum Mode {
    Frame(Box<Attraction>),
    Pointer(Box<PointerDrag>),
}

/// An active move drag handled by magnetic attraction.
struct Moving {
    id: u64,
    start: Rect,
    mode: Mode,
    /// Last free position fed to the attraction (frame mode).
    last_free: Rect,
    /// Frame the window reported after our last held move (frame mode).
    last_held: Option<Rect>,
    /// Edges held during this drag.
    snaps: u64,
    t0: u64,
}

/// An active resize: the seams, throttle bookkeeping, and the frames last requested per member.
struct Resize {
    id: u64,
    seams: Vec<Seam>,
    last_apply: Option<u64>,
    latest: Rect,
    pending: Option<Rect>,
    requested: HashMap<u64, Rect>,
    t0: u64,
    /// The cursor hold of the attracted edges without a seam (SNAP-090), when there are any.
    pointer: Option<Box<PointerDrag>>,
    /// Edges held during this resize.
    snaps: u64,
}

/// Data kept after drag end so the Verify timer can check and repair the final frames.
struct Verify {
    id: u64,
    seams: Vec<Seam>,
    requested: HashMap<u64, Rect>,
    snapped: Rect,
    t0: u64,
}

/// A Grab And Move drag (SNAP-100): the window, its frame and the targets at the start, and whether the overlay is
/// gone and the controller waits for the window to stop moving (SNAP-102).
struct ToolDrag {
    id: u64,
    start: Rect,
    snap: Snapshot,
    t0: u64,
    ending: bool,
}

/// Controller state; `Ignoring` covers ineligible windows, drags with nothing to do, and resizes with no seam.
enum State {
    Idle,
    Classifying(Drag),
    Resizing(Resize),
    Moving(Box<Moving>),
    Ignoring,
}

/// Turns drag events into coupled member moves and held positions of moved windows. Generic over its ports: `I` inventory, `M` mover, `C` clock,
/// `T` timer, `L` log. Not `Send`; it lives on the UI thread, owned by the event source's thread-local slot
/// as a `Box<dyn DragEvents>` once installed.
pub struct DragController<I, M, C, T, L> {
    inventory: I,
    mover: M,
    clock: C,
    timer: T,
    log: L,
    name: String,
    live: Rc<crate::Live>,
    learned: HashMap<u64, (i32, i32)>,
    state: State,
    verify: Option<Verify>,
    hook: Option<Box<dyn PointerHook>>,
    /// The hook runs: the cursor is still held (it stops at the button release).
    hook_live: bool,
    /// The Grab And Move drag, when there is one (SNAP-100).
    tool: Option<ToolDrag>,
    /// The notice for apps running as administrator, checked at the start of each drag it handles (ENG-110).
    notice: Option<crate::ElevatedNotice>,
}

fn ename(e: Edge) -> String {
    format!("{e:?}").to_lowercase()
}

fn kind_name(k: TargetKind) -> &'static str {
    match k {
        TargetKind::Screen => "screen",
        TargetKind::EdgeToEdge => "edge-to-edge",
        TargetKind::Aligned => "aligned",
    }
}

impl<I: WindowInventory, M: WindowMover, C: Clock, T: Timer, L: Log> DragController<I, M, C, T, L> {
    /// Creates an idle controller. `build_name` prefixes log lines; the tolerance is in 96-dpi pixels.
    pub fn new(
        inventory: I,
        mover: M,
        clock: C,
        timer: T,
        log: L,
        build_name: &str,
        coupling_tolerance_px: i32,
    ) -> Self {
        Self {
            inventory,
            mover,
            clock,
            timer,
            log,
            name: build_name.to_string(),
            live: Rc::new(crate::Live::new(true, coupling_tolerance_px)),
            learned: HashMap::new(),
            state: State::Idle,
            verify: None,
            hook: None,
            hook_live: false,
            tool: None,
            notice: None,
        }
    }

    /// Uses `hook` to hold the cursor during moves (SNAP-070). Without a hook, or when it cannot start, a move
    /// moves the window back to the held position after Windows moves it (SNAP-076).
    #[must_use]
    pub fn with_pointer_hook(mut self, hook: Box<dyn PointerHook>) -> Self {
        self.hook = Some(hook);
        self
    }

    /// Checks `notice` at the start of each drag it handles (ENG-110). Without it there is no notice.
    #[must_use]
    pub fn with_elevated_notice(mut self, notice: crate::ElevatedNotice) -> Self {
        self.notice = Some(notice);
        self
    }

    /// Shows the notice for apps running as administrator when one of `ids` belongs to one (ENG-110).
    fn check_notice(&mut self, ids: &[u64]) {
        let enabled = self.live.warn_elevated_apps.get();
        if let Some(n) = self.notice.as_mut() {
            n.check(ids, enabled, &self.log);
        }
    }

    /// Shares runtime knobs/counters with the host.
    #[must_use]
    pub fn with_live(mut self, live: Rc<crate::Live>) -> Self {
        self.live = live;
        self
    }

    fn info_at(&self, t0: u64, msg: &str) {
        let ms = self.clock.now_ms().saturating_sub(t0);
        self.log.info(&format!("[{} +{}ms] {}", self.name, ms, msg));
    }

    fn debug_at(&self, t0: u64, msg: &str) {
        let ms = self.clock.now_ms().saturating_sub(t0);
        self.log.debug(&format!("[{} +{}ms] {}", self.name, ms, msg));
    }

    /// Plans for all seams at the dragged frame: merged moves + clamped positions.
    fn plan_all(seams: &[Seam], frame: Rect) -> (Vec<(u64, Rect)>, Vec<i32>) {
        let mut moves: Vec<(u64, Rect)> = Vec::new();
        let mut clamps = Vec::new();
        for s in seams {
            let plan = propagate(s, frame.get(s.edge));
            clamps.push(plan.clamped_pos);
            for (id, r) in plan.moves {
                let m = s.members.iter().find(|m| m.id == id).unwrap();
                let e = s.moved_edge(m);
                match moves.iter_mut().find(|(i, _)| *i == id) {
                    Some((_, ex)) => *ex = ex.with(e, r.get(e)),
                    None => moves.push((id, r)),
                }
            }
        }
        (moves, clamps)
    }

    /// Learns a member's minimum when Windows made it wider or taller than requested (RESIZE-037). Both axes are
    /// learned, and every seam the member belongs to uses the new minimum.
    fn learn(&mut self, seams: &mut [Seam], id: u64, want: Rect, got: Rect) {
        let wider = got.width() > want.width();
        let taller = got.height() > want.height();
        if !wider && !taller {
            return;
        }
        let entry = self.learned.entry(id).or_insert((1, 1));
        if wider {
            entry.0 = entry.0.max(got.width());
        }
        if taller {
            entry.1 = entry.1.max(got.height());
        }
        let (min_w, min_h) = *entry;
        for m in seams.iter_mut().flat_map(|s| s.members.iter_mut()).filter(|m| m.id == id) {
            m.min_w = m.min_w.max(min_w);
            m.min_h = m.min_h.max(min_h);
        }
    }

    /// Plans for `frame`, records the requests, and applies the plan in one batch, with the dragged window's frame
    /// added when `dragged` is set. `live` marks an update during the drag, where a slow window keeps only the newest
    /// request (RESIZE-049). Learns minimums from the result. Returns the clamps.
    fn apply_plan(
        &mut self,
        seams: &mut [Seam],
        requested: &mut HashMap<u64, Rect>,
        frame: Rect,
        dragged: Option<(u64, Rect)>,
        live: bool,
    ) -> Vec<i32> {
        let (mut moves, clamps) = Self::plan_all(seams, frame);
        for (id, r) in &moves {
            requested.insert(*id, *r);
        }
        moves.extend(dragged);
        if moves.is_empty() {
            return clamps;
        }
        let applied = if live { self.mover.apply_live(&moves) } else { self.mover.apply(&moves) };
        for (id, got) in applied {
            if let Some((_, want)) = moves.iter().find(|(i, _)| *i == id) {
                self.learn(seams, id, *want, got);
            }
        }
        clamps
    }

    /// Members whose current size differs from what was last requested, sorted by id.
    fn mismatches(&mut self, requested: &HashMap<u64, Rect>) -> Vec<(u64, Rect, Rect)> {
        let mut ids: Vec<u64> = requested.keys().copied().collect();
        ids.sort_unstable();
        let mut out: Vec<(u64, Rect, Rect)> = Vec::new();
        for id in ids {
            if self.mover.busy(id) {
                continue; // RESIZE-049: its size is not known yet
            }
            let want = requested[&id];
            let Some(got) = self.inventory.frame_of(id) else { continue };
            if got.width() != want.width() || got.height() != want.height() {
                out.push((id, want, got));
            }
        }
        out
    }

    /// Whether a requested member has a move it has not applied yet (RESIZE-049).
    fn any_busy(&mut self, requested: &HashMap<u64, Rect>) -> bool {
        requested.keys().any(|&id| self.mover.busy(id))
    }

    /// The ` id<id> req=WxH got=WxH` details of the mismatches (ENG-094, ENG-096).
    fn mismatch_details(mm: &[(u64, Rect, Rect)]) -> String {
        let mut out = String::new();
        for (id, want, got) in mm {
            let _ =
                write!(out, " id{} req={}x{} got={}x{}", id, want.width(), want.height(), got.width(), got.height());
        }
        out
    }

    /// The frame with every seam's edge moved to its clamp.
    fn clamped_frame(seams: &[Seam], clamps: &[i32], frame: Rect) -> Rect {
        seams.iter().zip(clamps).fold(frame, |f, (s, &c)| f.with(s.edge, c))
    }

    /// Applies a throttled batch. `now` is read before the batch, so the throttle window starts when the batch starts
    /// (RESIZE-040).
    fn do_apply(&mut self, r: &mut Resize, frame: Rect, now: u64) {
        r.last_apply = Some(now);
        r.pending = None;
        let clamps = self.apply_plan(&mut r.seams, &mut r.requested, frame, None, true);
        let msg = r
            .seams
            .iter()
            .zip(&clamps)
            .map(|(s, c)| format!("{}={} clamp={} members={}", ename(s.edge), frame.get(s.edge), c, s.members.len()))
            .collect::<Vec<_>>()
            .join(" ");
        self.debug_at(r.t0, &format!("apply {msg}"));
    }

    fn take_resizing(&mut self) -> Option<Resize> {
        if matches!(self.state, State::Resizing(_)) {
            if let State::Resizing(r) = std::mem::replace(&mut self.state, State::Idle) {
                return Some(r);
            }
        }
        None
    }

    fn classify(&mut self, d: &Drag, frame: Rect) -> State {
        if frame.width() == d.start.width() && frame.height() == d.start.height() {
            // a move (SNAP-002)
            return if d.attraction_on { self.begin_move(d) } else { State::Ignoring };
        }
        if d.coupling_on {
            self.live.drags.set(self.live.drags.get() + 1); // drags counts resizes seen by Magnetic coupling
        }
        let tol = (f64::from(self.live.tolerance_px.get()) * d.snap.dpi_scale).round() as i32;
        let cfg = Config { coupling_tolerance: tol };
        let mut windows = d.snap.windows.clone();
        for w in &mut windows {
            if let Some(&(mw, mh)) = self.learned.get(&w.id) {
                w.min_w = w.min_w.max(mw);
                w.min_h = w.min_h.max(mh);
            }
        }
        // RESIZE-017: at most one grabbed edge per axis. RESIZE-027: an edge without a seam is left to Windows, or to
        // Magnetic attraction (SNAP-090).
        let changed = |pair: [Edge; 2]| pair.into_iter().find(|&e| frame.get(e) != d.start.get(e));
        let mut seams = Vec::new();
        let mut free = Vec::new();
        for e in [changed([Edge::Left, Edge::Right]), changed([Edge::Top, Edge::Bottom])].into_iter().flatten() {
            match d.coupling_on.then(|| build_seam(&windows, d.id, e, d.snap.work_area, cfg)).flatten() {
                Some(seam) => seams.push(seam),
                None => free.push(e),
            }
        }
        if !seams.is_empty() {
            // ENG-110: a window coupling would move.
            let members: Vec<u64> = seams.iter().flat_map(mb_core::Seam::ids).collect();
            self.check_notice(&members);
        }
        let pointer = if d.attraction_on && !free.is_empty() {
            let min = windows.iter().find(|w| w.id == d.id).map_or((0, 0), |w| (w.min_w, w.min_h));
            self.begin_resize_attraction(d, &free, min)
        } else {
            None
        };
        if seams.is_empty() && pointer.is_none() {
            return State::Ignoring;
        }
        if !seams.is_empty() {
            self.live.coupled_drags.set(self.live.coupled_drags.get() + 1);
        }
        let mut line = format!("resize start id={}", d.id);
        for s in &seams {
            let ids: Vec<String> = s.ids().iter().map(u64::to_string).collect();
            let _ = write!(line, " {}=[{}]", ename(s.edge), ids.join(","));
        }
        if pointer.is_some() {
            let names: Vec<String> = free.iter().map(|&e| ename(e)).collect();
            let _ = write!(line, " attract={}", names.join(","));
        }
        self.info_at(d.t0, &line);
        State::Resizing(Resize {
            id: d.id,
            seams,
            last_apply: None,
            latest: frame,
            pending: None,
            requested: HashMap::new(),
            t0: d.t0,
            pointer,
            snaps: 0,
        })
    }

    /// The attraction tunables of this drag, scaled to physical pixels.
    fn attraction_config(&self, d: &Drag) -> AttractionConfig {
        self.config_for(&d.snap)
    }

    /// The attraction tunables of a drag with snapshot `snap`, scaled to physical pixels.
    fn config_for(&self, snap: &Snapshot) -> AttractionConfig {
        let scale = snap.dpi_scale;
        let o = self.live.attraction.get();
        AttractionConfig {
            pull_in: (f64::from(o.distance_px) * scale).round() as i32,
            breakaway: (f64::from(o.breakaway_px) * scale).round() as i32,
            max_speed: f64::from(o.max_speed) * scale,
            screen_edges: o.screen_edges,
            windows: o.windows,
            ..AttractionConfig::default()
        }
    }

    /// The attraction of the drag: the other windows as targets and the work area (SNAP-030 to SNAP-038).
    fn attraction(d: &Drag, cfg: AttractionConfig) -> Attraction {
        Self::attraction_for(&d.snap, d.id, cfg)
    }

    /// The attraction of a drag of window `id` with snapshot `snap`: the other windows as targets and the work area
    /// (SNAP-030 to SNAP-038).
    fn attraction_for(snap: &Snapshot, id: u64, cfg: AttractionConfig) -> Attraction {
        let others = snap
            .windows
            .iter()
            .filter(|w| w.id != id)
            .map(|w| {
                // SNAP-038: only the parts of w that the windows above it leave visible attract. The dragged window
                // moves, so it never counts as covering anything.
                let above: Vec<Rect> = snap
                    .stack
                    .iter()
                    .take_while(|(other, _)| *other != w.id)
                    .filter(|(other, _)| *other != id)
                    .map(|&(_, f)| f)
                    .collect();
                make_target(&w.frame, &above)
            })
            .collect();
        let sides = screen_side_targets(&snap.work_area, &snap.work_areas);
        Attraction::new(cfg, others, snap.work_area, sides)
    }

    /// Puts the window of the ending Grab And Move drag on a line within the pull-in distance (SNAP-102).
    fn finish_tool_drag(&mut self) {
        if !self.tool.as_ref().is_some_and(|t| t.ending) {
            return;
        }
        let Some(drag) = self.tool.take() else { return };
        let Some(frame) = self.inventory.frame_of(drag.id) else { return };
        // SNAP-102: a window of the same size was moved, so all four edges follow; otherwise only the edges that
        // moved, at most one per axis, as Grab And Move resizes from one edge or corner.
        let mut cfg = self.config_for(&drag.snap);
        if frame.width() != drag.start.width() || frame.height() != drag.start.height() {
            let changed = |pair: [Edge; 2]| pair.into_iter().find(|&e| frame.get(e) != drag.start.get(e));
            cfg.edges = [false; 4];
            for e in [changed([Edge::Left, Edge::Right]), changed([Edge::Top, Edge::Bottom])].into_iter().flatten() {
                cfg.edges[e as usize] = true;
            }
            // SNAP-093: never leave the window below its minimum size.
            if let Some(w) = drag.snap.windows.iter().find(|w| w.id == drag.id) {
                (cfg.min_w, cfg.min_h) = (w.min_w, w.min_h);
            }
        }
        let mut fresh = Self::attraction_for(&drag.snap, drag.id, cfg);
        // No speed and no history, so a line within the pull-in distance takes the edge (SNAP-082).
        let held = fresh.update(&frame, self.clock.now_ms());
        let mut snaps = 0;
        let events: Vec<AttractionEvent> = fresh.take_events().into_iter().filter(|ev| ev.engaged).collect();
        self.log_snap_events(&mut snaps, drag.t0, &events);
        let dropped = held != frame;
        if dropped {
            self.mover.apply(&[(drag.id, held)]);
        }
        let tail = if dropped { " dropped" } else { "" };
        self.info_at(drag.t0, &format!("grab and move end id={} snaps={snaps}{tail}", drag.id));
    }

    /// Starts the attraction of a resize on the grabbed `edges` without a seam and holds the cursor (SNAP-090,
    /// SNAP-091). `min` is the window's minimum size (SNAP-093). `None` without the pointer hook (SNAP-094).
    fn begin_resize_attraction(&mut self, d: &Drag, edges: &[Edge], min: (i32, i32)) -> Option<Box<PointerDrag>> {
        let mut cfg = self.attraction_config(d);
        cfg.edges = [false; 4];
        for &e in edges {
            cfg.edges[e as usize] = true;
        }
        (cfg.min_w, cfg.min_h) = min;
        let mut attraction = Self::attraction(d, cfg);
        attraction.block_start(&d.start); // SNAP-092
        let (frame, cursor) = self.start_hook(d.id, d.grip)?;
        Some(Box::new(PointerDrag::new(attraction, frame, cursor)))
    }

    /// Builds the attraction of a move drag and starts holding the cursor when a hook is available.
    fn begin_move(&mut self, d: &Drag) -> State {
        self.live.move_drags.set(self.live.move_drags.get() + 1);
        let attraction = Self::attraction(d, self.attraction_config(d));
        let mode = self.start_pointer(attraction, d.id, d.grip);
        let pointer = if matches!(mode, Mode::Pointer(_)) { " pointer" } else { "" };
        self.info_at(d.t0, &format!("move start id={}{pointer}", d.id));
        State::Moving(Box::new(Moving {
            id: d.id,
            start: d.start,
            mode,
            last_free: d.start,
            last_held: None,
            snaps: 0,
            t0: d.t0,
        }))
    }

    /// Starts the pointer hook and hands the attraction to a `PointerDrag`. Falls back to frame mode when there is
    /// no hook, it cannot start, or the cursor cannot be read (SNAP-076).
    fn start_pointer(&mut self, attraction: Attraction, id: u64, grip: Option<(Rect, Point)>) -> Mode {
        match self.start_hook(id, grip) {
            Some((frame, cursor)) => Mode::Pointer(Box::new(PointerDrag::new(attraction, frame, cursor))),
            None => Mode::Frame(Box::new(attraction)),
        }
    }

    /// Starts the pointer hook and returns the window's frame and the cursor for the grip: `grip`, read at the start
    /// of the drag, when there is one (SNAP-079), else both read now. `None` when there is no hook, it cannot start,
    /// or the cursor cannot be read.
    fn start_hook(&mut self, id: u64, grip: Option<(Rect, Point)>) -> Option<(Rect, Point)> {
        let frame = match grip {
            Some((frame, _)) => frame,
            None => self.inventory.frame_of(id)?,
        };
        let hook = self.hook.as_mut()?;
        if !hook.start() {
            return None;
        }
        let cursor = match grip {
            Some((_, cursor)) => Some(cursor),
            None => hook.cursor(),
        };
        let Some(cursor) = cursor else {
            hook.stop();
            return None;
        };
        self.hook_live = true;
        Some((frame, cursor))
    }

    /// Stops the pointer hook when the current move or resize holds the cursor (SNAP-075).
    fn stop_pointer(&mut self) {
        let holds = match &self.state {
            State::Moving(m) => matches!(m.mode, Mode::Pointer(_)),
            State::Resizing(r) => r.pointer.is_some(),
            _ => false,
        };
        if holds {
            if let Some(hook) = self.hook.as_mut() {
                hook.stop();
            }
        }
        self.hook_live = false;
    }

    /// Learns the grip from where Windows put the window (SNAP-077) and, when a held axis landed off its target, moves
    /// the cursor so Windows moves the window onto it (SNAP-078). Does nothing after the button release.
    fn observe_pointer(&mut self, p: &mut PointerDrag, frame: Rect) {
        if !self.hook_live {
            return;
        }
        let seen = p.observe(frame);
        if let Some((before, after)) = seen.grip {
            self.log.debug(&pointer_grip_line(before, after));
        }
        if let Some(to) = seen.cursor {
            if let Some(hook) = self.hook.as_mut() {
                hook.set_cursor(to);
            }
            self.log.debug(&pointer_settle_line(to, p.window()));
        }
    }

    fn take_moving(&mut self) -> Option<Moving> {
        if matches!(self.state, State::Moving(_)) {
            if let State::Moving(m) = std::mem::replace(&mut self.state, State::Idle) {
                return Some(*m);
            }
        }
        None
    }

    /// Counts and logs the engage and release events of the attraction (SNAP-060).
    fn log_snap_events(&self, snaps: &mut u64, t0: u64, events: &[AttractionEvent]) {
        for ev in events {
            let edge = ename(ev.edge);
            if ev.engaged {
                self.live.snaps.set(self.live.snaps.get() + 1);
                *snaps += 1;
                let speed = ev.speed.round() as i64;
                self.info_at(t0, &format!("snap hold {edge}={} target={} speed={speed}", ev.line, kind_name(ev.kind)));
            } else {
                let reason = if ev.reason == Some(ReleaseReason::Breakaway) { "breakaway" } else { "target-gone" };
                self.info_at(t0, &format!("snap release {edge}={} reason={reason}", ev.line));
            }
        }
    }

    /// Frame mode: feeds the free position to the attraction and puts the window on the held position (SNAP-023).
    fn on_move(&mut self, m: &mut Moving, frame: Rect) {
        let now = self.clock.now_ms();
        let Mode::Frame(attraction) = &mut m.mode else { return };
        if m.last_held == Some(frame) && frame != m.last_free {
            return; // SNAP-024: our own move
        }
        m.last_free = frame;
        let held = attraction.update(&frame, now);
        let events = attraction.take_events();
        self.log_snap_events(&mut m.snaps, m.t0, &events);
        if held == frame {
            m.last_held = None;
            return;
        }
        let applied = self.mover.apply(&[(m.id, held)]); // SNAP-025: never throttled
        m.last_held = Some(applied.first().map_or(held, |&(_, f)| f));
    }

    /// Puts a window that did not follow the cursor, or that was dropped off the line it was held on, on a line when it
    /// is dropped (SNAP-082); returns where it went.
    fn drop_snap(&mut self, p: &PointerDrag, id: u64) -> Option<Rect> {
        let frame = self.inventory.frame_of(id)?;
        let held = p.drop_at(frame, self.clock.now_ms())?;
        self.mover.apply(&[(id, held)]);
        Some(held)
    }

    /// Ends a move drag (SNAP-050 to SNAP-052, SNAP-075, SNAP-082).
    fn finish_move(&mut self, m: &mut Moving) {
        let id = m.id;
        let held = match &mut m.mode {
            Mode::Pointer(p) => {
                let a = p.attraction();
                a.held().then(|| a.current())
            }
            Mode::Frame(a) => a.held().then(|| a.current()),
        };
        let mut applied = false;
        let mut pointer_tail = String::new();
        let mut dropped = None;
        match &m.mode {
            Mode::Pointer(p) => {
                // SNAP-075: Windows already put the window where the cursor is, so nothing is applied, unless the
                // window did not follow the cursor or landed off its held line (SNAP-082).
                dropped = self.drop_snap(p, id);
                pointer_tail = format!(
                    " pointer{}{}",
                    if p.lagging() { " lag" } else { "" },
                    if dropped.is_some() { " dropped" } else { "" }
                );
                if let Some(hook) = self.hook.as_mut() {
                    hook.stop();
                }
            }
            Mode::Frame(a) => {
                let frame = self.inventory.frame_of(id);
                if let Some(f) = frame {
                    if a.held()
                        && f == m.last_free
                        && f.width() == m.start.width()
                        && f.height() == m.start.height()
                        && a.current() != f
                    {
                        // SNAP-050, SNAP-051
                        self.mover.apply(&[(id, a.current())]);
                        applied = true;
                    }
                }
            }
        }
        let tail = match (&m.mode, applied) {
            (Mode::Pointer(_), _) => pointer_tail.as_str(),
            (Mode::Frame(_), true) => " applied",
            (Mode::Frame(_), false) => "",
        };
        self.info_at(m.t0, &format!("move end id={id} snaps={}{tail}", m.snaps));
        self.inventory.report_move_result(id, dropped.or(held));
    }

    fn on_settle(&mut self) {
        if matches!(&self.state, State::Moving(m) if matches!(m.mode, Mode::Pointer(_))) {
            if let Some(mut m) = self.take_moving() {
                if let (Some(frame), Mode::Pointer(p)) = (self.inventory.frame_of(m.id), &mut m.mode) {
                    self.observe_pointer(p, frame);
                }
                self.state = State::Moving(Box::new(m));
            }
            return;
        }
        let Some(mut r) = self.take_resizing() else { return };
        if let Some(mut p) = r.pointer.take() {
            if let Some(frame) = self.inventory.frame_of(r.id) {
                self.observe_pointer(&mut p, frame); // SNAP-078
            }
            r.pointer = Some(p);
        }
        if r.seams.is_empty() {
            self.state = State::Resizing(r);
            return;
        }
        let mm = self.mismatches(&r.requested);
        for &(id, want, got) in &mm {
            self.learn(&mut r.seams, id, want, got);
        }
        let frame = self.inventory.frame_of(r.id).unwrap_or(r.latest);
        r.latest = frame;
        let clamps = if mm.is_empty() && !self.any_busy(&r.requested) {
            Self::plan_all(&r.seams, frame).1
        } else {
            self.apply_plan(&mut r.seams, &mut r.requested, frame, None, false)
        };
        let ms = self.clock.now_ms().saturating_sub(r.t0);
        let mut msg = format!("settled +{ms}");
        for (s, c) in r.seams.iter().zip(&clamps) {
            let pos = frame.get(s.edge);
            let _ = write!(msg, " {}={} clamp={} gap={}", ename(s.edge), pos, c, pos - c);
        }
        msg.push_str(&Self::mismatch_details(&mm));
        self.info_at(r.t0, &msg);
        self.state = State::Resizing(r);
    }

    fn on_verify(&mut self) {
        let Some(mut v) = self.verify.take() else { return };
        let mm = self.mismatches(&v.requested);
        for &(id, want, got) in &mm {
            self.learn(&mut v.seams, id, want, got);
        }
        let mut details = Self::mismatch_details(&mm);
        if let Some(f) = self.inventory.frame_of(v.id) {
            for s in &v.seams {
                if f.get(s.edge) != v.snapped.get(s.edge) {
                    let _ =
                        write!(details, " dragged {}={} want={}", ename(s.edge), f.get(s.edge), v.snapped.get(s.edge));
                }
            }
        }
        let ms = self.clock.now_ms().saturating_sub(v.t0);
        if details.is_empty() {
            self.info_at(v.t0, &format!("end +{ms} ok"));
            return;
        }
        // RESIZE-047: one batch puts the members and the dragged edge back.
        let clamps = Self::plan_all(&v.seams, v.snapped).1;
        let target = Self::clamped_frame(&v.seams, &clamps, v.snapped);
        self.apply_plan(&mut v.seams, &mut v.requested, target, Some((v.id, target)), false);
        self.info_at(v.t0, &format!("end +{ms} fixed{details}"));
    }
}

impl<I: WindowInventory, M: WindowMover, C: Clock, T: Timer, L: Log> DragEvents for DragController<I, M, C, T, L> {
    fn on_move_size_start(&mut self, id: u64) {
        self.timer.cancel_all();
        self.tool = None; // SNAP-103: a drag run by Windows ends a Grab And Move drag
        self.verify = None;
        self.stop_pointer(); // SNAP-075: a hook left running by the previous drag
        let coupling_on = self.live.active.get();
        let attraction_on = self.live.attraction_active.get();
        if !coupling_on && !attraction_on {
            self.state = State::Ignoring;
            return;
        }
        self.check_notice(&[id]); // ENG-110: the dragged window
                                  // SNAP-079: the grip comes from the window and the cursor at the start, before a slow window can fall behind.
        let grip = if attraction_on {
            let frame = self.inventory.frame_of(id);
            let cursor = self.hook.as_mut().and_then(|h| h.cursor());
            frame.zip(cursor)
        } else {
            None
        };
        let snap = self.inventory.snapshot(id);
        let t0 = self.clock.now_ms();
        self.state = match snap.windows.iter().find(|w| w.id == id) {
            Some(w) => {
                let start = w.frame;
                State::Classifying(Drag { id, start, snap, t0, coupling_on, attraction_on, grip })
            }
            None => State::Ignoring,
        };
    }

    fn on_location_change(&mut self, id: u64) {
        // SNAP-102: wait until the window of an ending Grab And Move drag stops moving.
        if self.tool.as_ref().is_some_and(|t| t.ending && t.id == id) {
            self.timer.arm(TimerKind::ToolEnd, TOOL_END_MS);
        }
        let Some(frame) = self.inventory.frame_of(id) else { return };
        let classifying = matches!(&self.state, State::Classifying(d) if d.id == id);
        if classifying {
            if let State::Classifying(d) = std::mem::replace(&mut self.state, State::Ignoring) {
                self.state = self.classify(&d, frame);
            }
        }
        if matches!(&self.state, State::Moving(m) if m.id == id) {
            if let Some(mut m) = self.take_moving() {
                // The report that classified the drag as a move is not observed: the cursor hold starts from the
                // grip read at the start of the drag (SNAP-079), and lag counts from the next report (SNAP-081).
                if let (Mode::Pointer(p), false) = (&mut m.mode, classifying) {
                    self.observe_pointer(p, frame);
                    // SNAP-078: when the reports stop, read the window position once more, so a window that landed
                    // off its target and then stood still is still seen twice.
                    self.timer.arm(TimerKind::Settle, POINTER_QUIET_MS);
                }
                self.on_move(&mut m, frame);
                self.state = State::Moving(Box::new(m));
            }
            return;
        }
        if !matches!(&self.state, State::Resizing(r) if r.id == id) {
            return;
        }
        let Some(mut r) = self.take_resizing() else { return };
        r.latest = frame;
        if let Some(mut p) = r.pointer.take() {
            self.observe_pointer(&mut p, frame); // SNAP-077, SNAP-078
            r.pointer = Some(p);
        }
        if r.seams.is_empty() {
            self.timer.arm(TimerKind::Settle, POINTER_QUIET_MS); // only attraction runs
            self.state = State::Resizing(r);
            return;
        }
        let now = self.clock.now_ms();
        match r.last_apply {
            Some(t) if now.saturating_sub(t) < THROTTLE_MS => {
                r.pending = Some(frame);
                self.timer.arm(TimerKind::Flush, THROTTLE_MS - now.saturating_sub(t));
            }
            _ => self.do_apply(&mut r, frame, now),
        }
        self.timer.arm(TimerKind::Settle, SETTLE_MS);
        self.state = State::Resizing(r);
    }

    fn on_timer(&mut self, kind: TimerKind) {
        match kind {
            TimerKind::Flush => {
                if let Some(mut r) = self.take_resizing() {
                    if let Some(f) = r.pending {
                        let now = self.clock.now_ms();
                        self.do_apply(&mut r, f, now);
                    }
                    self.state = State::Resizing(r);
                }
            }
            TimerKind::Settle => self.on_settle(),
            TimerKind::Verify => self.on_verify(),
            TimerKind::ToolEnd => self.finish_tool_drag(),
        }
    }

    fn on_tool_drag_start(&mut self, id: u64) {
        if let Some(t) = self.tool.as_mut().filter(|t| t.id == id) {
            t.ending = false; // SNAP-102: the overlay showed again, so the drag goes on
            return;
        }
        self.tool = None;
        // SNAP-100: only with Magnetic attraction and its Grab And Move setting on, and never during a drag run by
        // Windows.
        if !self.live.attraction_active.get() || !self.live.attraction.get().grab_and_move {
            return;
        }
        if matches!(self.state, State::Classifying(_) | State::Moving(_) | State::Resizing(_)) {
            return;
        }
        let mut snap = self.inventory.snapshot(id);
        let learned = self.learned.get(&id).copied();
        let Some(w) = snap.windows.iter_mut().find(|w| w.id == id) else { return }; // SNAP-003: not eligible
        if let Some((mw, mh)) = learned {
            w.min_w = w.min_w.max(mw);
            w.min_h = w.min_h.max(mh);
        }
        let start = w.frame;
        let t0 = self.clock.now_ms();
        self.tool = Some(ToolDrag { id, start, snap, t0, ending: false });
        self.info_at(t0, &format!("grab and move start id={id}"));
    }

    fn on_tool_drag_end(&mut self, id: u64) {
        let Some(t) = self.tool.as_mut().filter(|t| t.id == id) else { return };
        t.ending = true;
        self.timer.arm(TimerKind::ToolEnd, TOOL_END_MS); // SNAP-102
    }

    fn on_move_size_end(&mut self, id: u64) {
        self.timer.cancel_all();
        if matches!(&self.state, State::Moving(m) if m.id == id) {
            if let Some(mut m) = self.take_moving() {
                self.finish_move(&mut m);
            }
            return;
        }
        let state = std::mem::replace(&mut self.state, State::Idle);
        let State::Resizing(mut r) = state else { return };
        if r.id != id {
            return;
        }
        // SNAP-075: Windows already sized the window to where the cursor is, so the attraction applies nothing, unless
        // the window did not follow the cursor or landed off its held line (SNAP-082).
        let mut dropped = None;
        let snaps = if let Some(p) = r.pointer.take() {
            dropped = self.drop_snap(&p, id);
            if let Some(hook) = self.hook.as_mut() {
                hook.stop();
            }
            self.hook_live = false;
            format!(
                " snaps={}{}{}",
                r.snaps,
                if p.lagging() { " lag" } else { "" },
                if dropped.is_some() { " dropped" } else { "" }
            )
        } else {
            String::new()
        };
        if r.seams.is_empty() {
            self.info_at(r.t0, &format!("resize end id={id} ok{snaps}"));
            return;
        }
        let frame = dropped.unwrap_or_else(|| self.inventory.frame_of(id).unwrap_or(r.latest));
        // RESIZE-045: one batch moves the members and puts the dragged edge on the clamp.
        let mut clamps = Self::plan_all(&r.seams, frame).1;
        let mut snapped = Self::clamped_frame(&r.seams, &clamps, frame);
        let dragged = (snapped != frame).then_some((id, snapped));
        self.apply_plan(&mut r.seams, &mut r.requested, frame, dragged, false);
        // Minimums learned from that batch may tighten the clamp (RESIZE-037).
        let tightened = Self::plan_all(&r.seams, frame).1;
        if tightened != clamps {
            clamps = tightened;
            snapped = Self::clamped_frame(&r.seams, &clamps, frame);
            let dragged = (snapped != frame).then_some((id, snapped));
            self.apply_plan(&mut r.seams, &mut r.requested, frame, dragged, false);
        }
        let result = if snapped == frame { "ok" } else { "snapped-back" };
        self.info_at(r.t0, &format!("resize end id={id} {result}{snaps}"));
        self.verify = Some(Verify { id, seams: r.seams, requested: r.requested, snapped, t0: r.t0 });
        self.timer.arm(TimerKind::Verify, VERIFY_MS);
    }
}

impl<I: WindowInventory, M: WindowMover, C: Clock, T: Timer, L: Log> PointerEvents for DragController<I, M, C, T, L> {
    /// During a move or a resize with the pointer hook, returns where the cursor must go so the window lands on its
    /// held position (SNAP-070 to SNAP-074, SNAP-090). Otherwise lets the movement through.
    fn on_pointer_move(&mut self, proposed: Point) -> Option<Point> {
        if matches!(&self.state, State::Resizing(r) if r.pointer.is_some()) {
            let mut r = self.take_resizing()?;
            let mut p = r.pointer.take()?;
            let to = p.move_cursor(proposed, self.clock.now_ms());
            let events = p.attraction().take_events();
            self.log_snap_events(&mut r.snaps, r.t0, &events);
            let out = (to != proposed).then_some(to);
            if let Some(to) = out {
                self.log.debug(&pointer_hold_line(proposed, to, p.window()));
            }
            r.pointer = Some(p);
            self.state = State::Resizing(r);
            return out;
        }
        if !matches!(&self.state, State::Moving(m) if matches!(m.mode, Mode::Pointer(_))) {
            return None;
        }
        let mut m = self.take_moving()?;
        let now = self.clock.now_ms();
        let mut out = None;
        if let Mode::Pointer(p) = &mut m.mode {
            let to = p.move_cursor(proposed, now);
            let events = p.attraction().take_events();
            out = (to != proposed).then_some(to);
            let window = p.window();
            self.log_snap_events(&mut m.snaps, m.t0, &events);
            if let Some(to) = out {
                self.log.debug(&pointer_hold_line(proposed, to, window));
            }
        }
        self.state = State::Moving(Box::new(m));
        out
    }

    /// Stops the pointer hook as soon as the mouse button is released at `cursor`, so the cursor can never stay held
    /// after a move (SNAP-075).
    fn on_pointer_release(&mut self, cursor: Point) {
        let held = match &self.state {
            State::Moving(m) => match &m.mode {
                Mode::Pointer(p) => Some(p.cursor()),
                Mode::Frame(_) => None,
            },
            State::Resizing(r) => r.pointer.as_deref().map(PointerDrag::cursor),
            _ => None,
        };
        if let Some(expected) = held {
            self.log.debug(&pointer_release_line(cursor, expected));
        }
        self.stop_pointer();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::AttractionOptions;
    use mb_core::WinInfo;
    use std::cell::{Cell, RefCell};
    use std::rc::Rc;

    type Batches = Rc<RefCell<Vec<Vec<(u64, Rect)>>>>;
    type Frames = Rc<RefCell<HashMap<u64, Rect>>>;
    type Armed = Rc<RefCell<Vec<(TimerKind, u64)>>>;

    type Snap = Rc<RefCell<Snapshot>>;

    type Results = Rc<RefCell<Vec<(u64, Option<Rect>)>>>;

    struct Inv {
        snap: Snap,
        frames: Frames,
        results: Results,
    }
    impl WindowInventory for Inv {
        fn snapshot(&mut self, _d: u64) -> Snapshot {
            self.snap.borrow().clone()
        }
        fn frame_of(&mut self, id: u64) -> Option<Rect> {
            self.frames.borrow().get(&id).copied()
        }
        fn report_move_result(&mut self, id: u64, held: Option<Rect>) {
            self.results.borrow_mut().push((id, held));
        }
    }
    struct Mov {
        batches: Batches,
        floor_w: Option<(u64, i32)>,
        /// Frames the system reports back instead of the requested one.
        force: Frames,
        /// The test clock, advanced by `cost` milliseconds per batch.
        clock: Rc<Cell<u64>>,
        cost: Rc<Cell<u64>>,
        /// Parallel to `batches`: whether the batch came through `apply_live`.
        live: Rc<RefCell<Vec<bool>>>,
        /// Windows reported busy (RESIZE-049).
        busy: Rc<RefCell<std::collections::HashSet<u64>>>,
    }
    impl WindowMover for Mov {
        fn apply_live(&mut self, moves: &[(u64, Rect)]) -> Vec<(u64, Rect)> {
            let out = self.apply(moves);
            if let Some(last) = self.live.borrow_mut().last_mut() {
                *last = true;
            }
            out
        }
        fn busy(&mut self, id: u64) -> bool {
            self.busy.borrow().contains(&id)
        }
        fn apply(&mut self, moves: &[(u64, Rect)]) -> Vec<(u64, Rect)> {
            self.live.borrow_mut().push(false);
            self.batches.borrow_mut().push(moves.to_vec());
            self.clock.set(self.clock.get() + self.cost.get());
            moves
                .iter()
                .map(|&(id, r)| match self.floor_w {
                    _ if self.force.borrow().contains_key(&id) => (id, self.force.borrow()[&id]),
                    Some((fid, w)) if fid == id && r.width() < w => (id, r.with(Edge::Left, r.r - w)),
                    _ => (id, r),
                })
                .collect()
        }
    }
    struct Clk(Rc<Cell<u64>>);
    impl Clock for Clk {
        fn now_ms(&self) -> u64 {
            self.0.get()
        }
    }
    struct Tmr(Armed);
    impl Timer for Tmr {
        fn arm(&mut self, kind: TimerKind, ms: u64) {
            self.0.borrow_mut().push((kind, ms));
        }
        fn cancel_all(&mut self) {}
    }
    type Lines = Rc<RefCell<Vec<String>>>;

    struct Rec(Lines);
    impl Log for Rec {
        fn info(&self, msg: &str) {
            self.0.borrow_mut().push(msg.to_string());
        }
        fn debug(&self, msg: &str) {
            self.0.borrow_mut().push(msg.to_string());
        }
    }

    /// Pointer hook that records start and stop and reports a settable cursor.
    #[derive(Default)]
    struct HookState {
        fail: bool,
        running: bool,
        starts: u32,
        stops: u32,
        at: Option<Point>,
        moved: Option<Point>,
    }
    type Hook = Rc<RefCell<HookState>>;

    struct Fake(Hook);
    impl PointerHook for Fake {
        fn start(&mut self) -> bool {
            let mut h = self.0.borrow_mut();
            if h.fail {
                return false;
            }
            h.running = true;
            h.starts += 1;
            true
        }
        fn stop(&mut self) {
            let mut h = self.0.borrow_mut();
            if h.running {
                h.stops += 1;
            }
            h.running = false;
        }
        fn cursor(&mut self) -> Option<Point> {
            self.0.borrow().at
        }
        fn set_cursor(&mut self, to: Point) {
            self.0.borrow_mut().moved = Some(to);
        }
    }

    struct Rig {
        c: DragController<Inv, Mov, Clk, Tmr, Rec>,
        snap: Snap,
        frames: Frames,
        batches: Batches,
        time: Rc<Cell<u64>>,
        armed: Armed,
        force: Frames,
        lines: Lines,
        hook: Hook,
        results: Results,
        cost: Rc<Cell<u64>>,
        live: Rc<RefCell<Vec<bool>>>,
        busy: Rc<RefCell<std::collections::HashSet<u64>>>,
    }

    impl Rig {
        fn set(&self, id: u64, r: Rect) {
            self.frames.borrow_mut().insert(id, r);
        }

        fn logged(&self, needle: &str) -> bool {
            self.lines.borrow().iter().any(|l| l.contains(needle))
        }
    }

    fn rig(wins: Vec<WinInfo>, floor: Option<(u64, i32)>) -> Rig {
        rig_with(wins, floor, false)
    }

    fn rig_with(wins: Vec<WinInfo>, floor: Option<(u64, i32)>, with_hook: bool) -> Rig {
        let frames: Frames = Rc::new(RefCell::new(wins.iter().map(|w| (w.id, w.frame)).collect()));
        let batches: Batches = Rc::default();
        let armed: Armed = Rc::default();
        let time = Rc::new(Cell::new(1000));
        let work_area = Rect::new(0, 0, 3440, 1440);
        let snap: Snap = Rc::new(RefCell::new(Snapshot {
            windows: wins,
            work_area,
            work_areas: vec![work_area],
            stack: Vec::new(),
            dpi_scale: 1.0,
        }));
        let force: Frames = Rc::default();
        let lines: Lines = Rc::default();
        let hook: Hook =
            Rc::new(RefCell::new(HookState { at: Some(Point { x: 300, y: 260 }), ..HookState::default() }));
        let results: Results = Rc::default();
        let cost: Rc<Cell<u64>> = Rc::default();
        let live: Rc<RefCell<Vec<bool>>> = Rc::default();
        let busy: Rc<RefCell<std::collections::HashSet<u64>>> = Rc::default();
        let mut c = DragController::new(
            Inv { snap: snap.clone(), frames: frames.clone(), results: results.clone() },
            Mov {
                batches: batches.clone(),
                floor_w: floor,
                force: force.clone(),
                clock: time.clone(),
                cost: cost.clone(),
                live: live.clone(),
                busy: busy.clone(),
            },
            Clk(time.clone()),
            Tmr(armed.clone()),
            Rec(lines.clone()),
            "test",
            12,
        );
        if with_hook {
            c = c.with_pointer_hook(Box::new(Fake(hook.clone())));
        }
        Rig { c, snap, frames, batches, time, armed, force, lines, hook, results, cost, live, busy }
    }

    fn win(id: u64, x: i32, w: i32, min_w: i32) -> WinInfo {
        WinInfo { id, frame: Rect::from_xywh(x, 0, w, 1440), min_w, min_h: 1 }
    }
    fn two() -> Vec<WinInfo> {
        vec![win(1, 0, 1720, 1), win(2, 1720, 1720, 1)]
    }

    #[test]
    fn resize_moves_neighbour_in_one_batch() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        assert_eq!(r.batches.borrow().len(), 1);
        assert_eq!(r.batches.borrow()[0], vec![(2, Rect::from_xywh(1820, 0, 1620, 1440))]);
    }

    #[test]
    fn a_move_is_ignored_with_attraction_off() {
        // SNAP-001
        let mut r = rig(two(), None);
        r.c.live.attraction_active.set(false);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(50, 0, 1720, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert!(r.batches.borrow().is_empty());
        assert_eq!(r.c.live.move_drags.get(), 0);
    }

    #[test]
    fn trailing_flush_applies_last_frame() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1800, 1440));
        r.c.on_location_change(1);
        r.time.set(1003);
        r.set(1, Rect::from_xywh(0, 0, 1810, 1440));
        r.c.on_location_change(1);
        assert_eq!(r.batches.borrow().len(), 1, "second frame is only pending");
        assert!(r.armed.borrow().contains(&(TimerKind::Flush, 5)));
        r.time.set(1008);
        r.c.on_timer(TimerKind::Flush); // mouse is still: no drag end
        assert_eq!(r.batches.borrow().len(), 2);
        assert_eq!(r.batches.borrow()[1], vec![(2, Rect::from_xywh(1810, 0, 1630, 1440))]);
    }

    #[test]
    fn the_throttle_window_starts_when_the_batch_starts() {
        // RESIZE-040: a slow batch does not delay the next one
        let mut r = rig(two(), None);
        r.cost.set(6);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1800, 1440));
        r.c.on_location_change(1);
        assert_eq!(r.time.get(), 1006);
        r.time.set(1009);
        r.set(1, Rect::from_xywh(0, 0, 1810, 1440));
        r.c.on_location_change(1);
        assert_eq!(r.batches.borrow().len(), 2, "9 ms after the first batch started");
    }

    #[test]
    fn a_corner_drag_keeps_the_edge_that_has_a_seam() {
        // RESIZE-027, RESIZE-028: the bottom edge has no neighbour, the right edge does
        let mut r =
            rig(vec![win(1, 0, 1720, 1), WinInfo { frame: Rect::new(1720, 0, 3440, 1000), ..win(2, 0, 0, 1) }], None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::new(0, 0, 1820, 1340));
        r.c.on_location_change(1);
        assert!(r.logged("resize start id=1 right=[2]"), "{:?}", r.lines.borrow());
        assert_eq!(r.batches.borrow()[0], vec![(2, Rect::new(1820, 0, 3440, 1000))]);
    }

    #[test]
    fn a_corner_drag_builds_one_seam_per_edge() {
        // RESIZE-028: quadrants; dragging the top-left window's bottom-right corner
        let q = |id, l, t| WinInfo { id, frame: Rect::from_xywh(l, t, 1720, 720), min_w: 1, min_h: 1 };
        let mut r = rig(vec![q(1, 0, 0), q(2, 1720, 0), q(3, 0, 720), q(4, 1720, 720)], None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::new(0, 0, 1820, 770));
        r.c.on_location_change(1);
        assert!(r.logged("resize start id=1 right=[2,3,4] bottom=[2,3,4]"), "{:?}", r.lines.borrow());
        let b = r.batches.borrow();
        let got = |id| b[0].iter().find(|m| m.0 == id).map(|m| m.1);
        assert_eq!(got(2), Some(Rect::new(1820, 0, 3440, 770)));
        assert_eq!(got(3), Some(Rect::new(0, 770, 1820, 1440)));
        assert_eq!(got(4), Some(Rect::new(1820, 770, 3440, 1440)));
    }

    #[test]
    fn only_one_edge_per_axis_is_grabbed() {
        // RESIZE-017: left wins over right; the left edge is on the screen border, so the drag is ignored
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::new(10, 0, 1800, 1440));
        r.c.on_location_change(1);
        assert!(r.batches.borrow().is_empty());
        assert_eq!(r.c.live.coupled_drags.get(), 0);
    }

    #[test]
    fn a_member_learns_both_axes() {
        // RESIZE-037
        let mut r = rig(two(), None);
        r.force.borrow_mut().insert(2, Rect::new(1820, 0, 3520, 1500));
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        assert_eq!(r.c.learned.get(&2), Some(&(1700, 1500)));
    }

    #[test]
    fn the_resize_lines_name_the_result() {
        // ENG-092 to ENG-096
        let mut wins = two();
        wins[1].min_w = 1600;
        let mut r = rig(wins, None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2020, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert!(r.logged("[test +0ms] resize start id=1 right=[2]"));
        assert!(r.logged("resize end id=1 snapped-back"));
        r.set(1, Rect::from_xywh(0, 0, 2020, 1440));
        r.set(2, Rect::from_xywh(1840, 0, 1600, 1440));
        r.c.on_timer(TimerKind::Verify);
        assert!(r.logged("end +0 fixed dragged right=2020 want=1840"), "{:?}", r.lines.borrow());
    }

    #[test]
    fn settle_learns_async_minimum() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        assert!(r.armed.borrow().iter().any(|a| a.0 == TimerKind::Settle));
        // the app enforces a 1500 minimum asynchronously
        r.set(2, Rect::new(1940, 0, 3440, 1440));
        r.time.set(1200);
        r.c.on_timer(TimerKind::Settle);
        let b = r.batches.borrow();
        assert_eq!(b.len(), 2);
        assert_eq!(b[1], vec![(2, Rect::new(1940, 0, 3440, 1440))]);
    }

    #[test]
    fn verify_reapplies_overwritten_snap_back() {
        let mut wins = two();
        wins[1].min_w = 1600;
        let mut r = rig(wins, None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2020, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        let snap = Rect::from_xywh(0, 0, 1840, 1440);
        assert_eq!(r.batches.borrow().last().unwrap().last(), Some(&(1, snap)));
        assert!(r.armed.borrow().contains(&(TimerKind::Verify, 60)));
        // the system's end-of-drag handling overwrote the snap-back
        r.set(1, Rect::from_xywh(0, 0, 2020, 1440));
        r.set(2, Rect::from_xywh(1840, 0, 1600, 1440));
        let n = r.batches.borrow().len();
        r.c.on_timer(TimerKind::Verify);
        assert!(r.batches.borrow().len() > n);
        assert_eq!(r.batches.borrow().last().unwrap().last(), Some(&(1, snap)));
        // once only
        let n = r.batches.borrow().len();
        r.c.on_timer(TimerKind::Verify);
        assert_eq!(r.batches.borrow().len(), n);
    }

    #[test]
    fn snap_back_on_min_width() {
        let mut wins = two();
        wins[1].min_w = 1600;
        let mut r = rig(wins, None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2020, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(r.batches.borrow().last().unwrap().last(), Some(&(1, Rect::from_xywh(0, 0, 1840, 1440))));
    }

    #[test]
    fn learns_minimum_from_applied_frame() {
        let mut r = rig(two(), Some((2, 1500)));
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(r.batches.borrow().last().unwrap().last(), Some(&(1, Rect::from_xywh(0, 0, 1940, 1440))));
    }

    #[test]
    fn ineligible_dragged_window_ignored() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(9);
        r.set(9, Rect::from_xywh(0, 0, 1800, 1440));
        r.c.on_location_change(9);
        assert!(r.batches.borrow().is_empty());
    }

    fn stacked() -> Vec<WinInfo> {
        vec![
            WinInfo { id: 1, frame: Rect::from_xywh(0, 0, 1000, 700), min_w: 1, min_h: 1 },
            WinInfo { id: 2, frame: Rect::from_xywh(0, 700, 1000, 740), min_w: 1, min_h: 1 },
        ]
    }

    #[test]
    fn horizontal_seam_moves_the_window_below() {
        let mut r = rig(stacked(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1000, 800));
        r.c.on_location_change(1);
        assert_eq!(r.batches.borrow()[0], vec![(2, Rect::new(0, 800, 1000, 1440))]);
    }

    #[test]
    fn inactive_engine_ignores_drags() {
        let mut r = rig(two(), None);
        r.c.live.active.set(false);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert!(r.batches.borrow().is_empty());
        assert_eq!(r.c.live.drags.get(), 0);
    }

    #[test]
    fn counters_track_resizes_and_seams() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        assert_eq!((r.c.live.drags.get(), r.c.live.coupled_drags.get()), (1, 1));
        // a resize on a screen border finds no seam
        r.c.on_move_size_start(2);
        r.set(2, Rect::new(1720, 0, 3500, 1440));
        r.c.on_location_change(2);
        assert_eq!((r.c.live.drags.get(), r.c.live.coupled_drags.get()), (2, 1));
    }

    #[test]
    fn location_change_of_an_unknown_window_is_ignored() {
        let mut r = rig(two(), None);
        r.c.on_location_change(77);
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn flush_without_pending_frame_applies_nothing() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.c.on_timer(TimerKind::Flush);
        assert_eq!(r.batches.borrow().len(), 1);
        // outside a resize the timers are no-ops
        let mut idle = rig(two(), None);
        idle.c.on_timer(TimerKind::Flush);
        idle.c.on_timer(TimerKind::Settle);
        idle.c.on_timer(TimerKind::Verify);
        assert!(idle.batches.borrow().is_empty());
    }

    #[test]
    fn settle_with_matching_sizes_changes_nothing() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.set(2, Rect::new(1820, 0, 3440, 1440));
        r.c.on_timer(TimerKind::Settle);
        assert_eq!(r.batches.borrow().len(), 1);
    }

    #[test]
    fn move_size_end_of_another_window_is_ignored() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(2);
        assert!(!r.armed.borrow().iter().any(|a| a.0 == TimerKind::Verify));
    }

    #[test]
    fn live_updates_are_live_and_the_end_is_not() {
        // RESIZE-049
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(*r.live.borrow(), vec![true, false]);
    }

    #[test]
    fn settle_applies_for_a_busy_member_without_learning_from_it() {
        // RESIZE-044, RESIZE-049
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        r.set(2, Rect::new(1900, 0, 3440, 1440)); // still where an earlier move put it
        r.busy.borrow_mut().insert(2);
        r.time.set(1200);
        r.c.on_timer(TimerKind::Settle);
        let b = r.batches.borrow();
        assert_eq!(b.len(), 2);
        assert!(!r.live.borrow()[1]);
        assert_eq!(b[1], vec![(2, Rect::new(2000, 0, 3440, 1440))]); // no minimum learned from the lag
    }

    #[test]
    fn verify_skips_a_busy_member() {
        // RESIZE-047, RESIZE-049
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        r.set(2, Rect::new(2100, 0, 3440, 1440));
        r.busy.borrow_mut().insert(2);
        let n = r.batches.borrow().len();
        r.c.on_timer(TimerKind::Verify);
        assert_eq!(r.batches.borrow().len(), n);
    }

    #[test]
    fn verify_after_a_clean_drag_applies_nothing() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        r.set(2, Rect::new(1820, 0, 3440, 1440));
        let n = r.batches.borrow().len();
        r.c.on_timer(TimerKind::Verify);
        assert_eq!(r.batches.borrow().len(), n);
    }

    #[test]
    fn learned_minimum_applies_to_the_next_drag() {
        let mut r = rig(two(), Some((2, 1500)));
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2000, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(r.c.learned.get(&2), Some(&(1500, 1)));
        r.set(1, Rect::from_xywh(0, 0, 1720, 1440));
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 2100, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(r.batches.borrow().last().unwrap().last(), Some(&(1, Rect::from_xywh(0, 0, 1940, 1440))));
    }

    // ---- magnetic attraction (moves) ----

    const NEAR: Rect = Rect { l: 295, t: 250, r: 495, b: 450 };
    const HELD: Rect = Rect { l: 300, t: 250, r: 500, b: 450 };

    /// Work area 1000x800, the dragged window 1 at 200..400 and window 2 at 500..700.
    fn move_rig(with_hook: bool) -> Rig {
        let wins = vec![
            WinInfo { id: 1, frame: Rect::new(200, 250, 400, 450), min_w: 1, min_h: 1 },
            WinInfo { id: 2, frame: Rect::new(500, 200, 700, 400), min_w: 1, min_h: 1 },
        ];
        let r = rig_with(wins, None, with_hook);
        {
            let mut s = r.snap.borrow_mut();
            s.work_area = Rect::new(0, 0, 1000, 800);
            s.work_areas = vec![s.work_area];
        }
        r
    }

    impl Rig {
        /// Reports the dragged window at `frame` and delivers a location change.
        fn move_to(&mut self, frame: Rect) {
            self.set(1, frame);
            self.time.set(self.time.get() + 100);
            self.c.on_location_change(1);
        }

        /// Sends a mouse movement to the controller as the hook would, one step of the clock later.
        fn pointer(&mut self, x: i32, y: i32) -> Option<Point> {
            self.time.set(self.time.get() + 100);
            self.c.on_pointer_move(Point { x, y })
        }

        fn batch_count(&self) -> usize {
            self.batches.borrow().len()
        }
    }

    #[test]
    fn a_move_with_attraction_applies_the_held_position() {
        // SNAP-020, SNAP-023, SNAP-040
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR); // the first location change classifies the move and is handled too
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
        assert_eq!((r.c.live.move_drags.get(), r.c.live.snaps.get(), r.c.live.drags.get()), (1, 1, 0));
        assert!(r.logged("snap hold right=500 target=edge-to-edge"));
    }

    #[test]
    fn a_move_end_reports_the_held_position_to_the_inventory() {
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.c.on_move_size_end(1);
        assert_eq!(*r.results.borrow(), vec![(1, Some(HELD))]);
    }

    #[test]
    fn a_move_end_without_a_held_axis_reports_none() {
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(400, 500, 600, 700));
        r.c.on_move_size_end(1);
        assert_eq!(*r.results.borrow(), vec![(1, None)]);
    }

    #[test]
    fn a_resize_end_does_not_report_a_move_result() {
        let mut r = rig(two(), None);
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1820, 1440));
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert!(r.results.borrow().is_empty());
    }

    #[test]
    fn a_free_position_is_not_moved() {
        // SNAP-023
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(100, 250, 300, 450));
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn the_own_move_echo_is_ignored_and_the_next_free_position_is_handled() {
        // SNAP-024, SNAP-025
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(r.batch_count(), 1);
        r.move_to(HELD); // Windows reports the position we just set
        assert_eq!(r.batch_count(), 1);
        r.move_to(Rect::new(296, 250, 496, 450)); // no throttling of the dragged window
        assert_eq!(r.batch_count(), 2);
        assert_eq!(r.batches.borrow()[1][0].1, HELD);
    }

    #[test]
    fn the_echo_as_read_back_from_the_mover_is_ignored_too() {
        // SNAP-024
        let mut r = move_rig(false);
        let forced = Rect::new(301, 250, 501, 450);
        r.force.borrow_mut().insert(1, forced);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(r.batch_count(), 1);
        r.move_to(forced);
        assert_eq!(r.batch_count(), 1);
    }

    #[test]
    fn sliding_and_breakaway() {
        // SNAP-022, SNAP-041
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.move_to(Rect::new(292, 300, 492, 500)); // the window slides down while held
        assert_eq!(r.batch_count(), 2);
        assert_eq!(r.batches.borrow()[1][0].1, Rect::new(300, 300, 500, 500));
        // 30 px from the line: released, the window is already at the free position
        r.move_to(Rect::new(270, 300, 470, 500));
        assert_eq!(r.batch_count(), 2);
        assert!(r.logged("snap release right=500 reason=breakaway"));
    }

    #[test]
    fn a_fast_move_does_not_snap() {
        // SNAP-012
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(100, 250, 300, 450));
        r.time.set(r.time.get() + 5);
        r.set(1, NEAR);
        r.c.on_location_change(1); // 195 px in 5 ms
        assert!(r.batches.borrow().is_empty());
        assert_eq!(r.c.live.snaps.get(), 0);
    }

    #[test]
    fn the_end_applies_the_held_position_once_when_windows_put_the_window_back_at_the_free_position() {
        // SNAP-050, SNAP-052
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(r.batch_count(), 1);
        r.set(1, NEAR);
        r.c.on_move_size_end(1);
        assert_eq!(r.batch_count(), 2);
        assert_eq!(r.batches.borrow()[1][0].1, HELD);
        assert!(!r.armed.borrow().iter().any(|a| a.0 == TimerKind::Verify));
        assert!(r.logged("move end id=1 snaps=1 applied"));
        r.c.on_timer(TimerKind::Verify);
        r.c.on_timer(TimerKind::Settle);
        r.c.on_timer(TimerKind::Flush);
        assert_eq!(r.batch_count(), 2);
    }

    #[test]
    fn the_end_does_nothing_when_the_window_is_already_held() {
        // SNAP-050
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.set(1, HELD);
        r.c.on_move_size_end(1);
        assert_eq!(r.batch_count(), 1);
    }

    #[test]
    fn the_end_does_nothing_when_another_tool_placed_the_window() {
        // SNAP-051: FancyZones or Windows Snap
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.set(1, Rect::new(0, 0, 500, 800));
        r.c.on_move_size_end(1);
        assert_eq!(r.batch_count(), 1);
    }

    #[test]
    fn the_end_does_nothing_when_the_size_changed() {
        // SNAP-051
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.move_to(Rect::new(296, 250, 496, 500)); // another tool resized the window during the drag
        let before = r.batch_count();
        r.c.on_move_size_end(1);
        assert_eq!(r.batch_count(), before);
    }

    #[test]
    fn the_end_does_nothing_when_nothing_is_held_or_the_frame_is_unreadable() {
        // SNAP-050
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(100, 250, 300, 450));
        r.c.on_move_size_end(1);
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("move end id=1 snaps=0"));
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.frames.borrow_mut().remove(&1);
        r.c.on_move_size_end(1);
        assert_eq!(r.batch_count(), 1);
    }

    #[test]
    fn attraction_still_handles_moves_when_coupling_is_off() {
        let mut r = move_rig(false);
        r.c.live.active.set(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
        r.c.on_move_size_end(1);
        let before = r.batch_count();
        r.c.on_move_size_start(1);
        r.set(1, Rect::new(200, 250, 450, 450)); // a resize is ignored without coupling
        r.c.on_location_change(1);
        r.c.on_move_size_end(1);
        assert_eq!(r.c.live.drags.get(), 0);
        assert_eq!(r.batch_count(), before);
    }

    #[test]
    fn resizes_stay_coupled_when_attraction_is_off() {
        let mut r = move_rig(false);
        r.c.live.attraction_active.set(false);
        r.snap.borrow_mut().windows = vec![
            WinInfo { id: 1, frame: Rect::new(0, 0, 500, 800), min_w: 1, min_h: 1 },
            WinInfo { id: 2, frame: Rect::new(500, 0, 1000, 800), min_w: 1, min_h: 1 },
        ];
        r.set(1, Rect::new(0, 0, 500, 800));
        r.c.on_move_size_start(1);
        r.set(1, Rect::new(0, 0, 600, 800));
        r.c.on_location_change(1);
        assert_eq!(*r.batches.borrow(), vec![vec![(2, Rect::new(600, 0, 1000, 800))]]);
    }

    #[test]
    fn an_ineligible_dragged_window_is_ignored_when_moved() {
        let mut r = move_rig(false);
        r.snap.borrow_mut().windows.remove(0);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn distances_are_scaled_by_the_dpi() {
        // SNAP-010
        let free = Rect::new(280, 250, 480, 450); // 20 px from window 2
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(free);
        assert!(r.batches.borrow().is_empty());
        r.snap.borrow_mut().dpi_scale = 2.0; // 16 px become 32 px
        r.c.on_move_size_end(1);
        r.c.on_move_size_start(1);
        r.move_to(free);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    #[test]
    fn options_apply_on_the_next_drag() {
        // SNAP-032, SNAP-043
        let mut r = move_rig(false);
        let o = AttractionOptions { windows: false, ..AttractionOptions::default() };
        r.c.live.attraction.set(o);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert!(r.batches.borrow().is_empty());
        r.c.on_move_size_end(1);
        r.c.live.attraction.set(AttractionOptions { windows: true, distance_px: 0, ..o });
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert!(r.batches.borrow().is_empty()); // 5 px is out of a 0 px pull-in
    }

    #[test]
    fn a_side_on_another_monitor_is_not_a_target() {
        // SNAP-031
        let mut r = move_rig(false);
        {
            let mut s = r.snap.borrow_mut();
            s.windows = vec![WinInfo { id: 1, frame: Rect::new(700, 250, 900, 450), min_w: 1, min_h: 1 }];
            s.work_areas = vec![s.work_area, Rect::new(1000, 0, 2000, 800)];
        }
        r.set(1, Rect::new(700, 250, 900, 450));
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(795, 250, 995, 450));
        assert!(r.batches.borrow().is_empty());
        r.move_to(Rect::new(600, 250, 800, 450)); // nothing near
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn a_move_on_a_screen_edge_is_logged() {
        // SNAP-060
        let mut r = move_rig(false);
        r.snap.borrow_mut().windows.truncate(1);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(10, 250, 210, 450));
        assert_eq!(*r.batches.borrow(), vec![vec![(1, Rect::new(0, 250, 200, 450))]]);
        assert!(r.logged("snap hold left=0 target=screen"));
        assert!(r.logged("move start id=1"));
        r.move_to(Rect::new(-30, 250, 170, 450));
        assert!(r.logged("snap release left=0 reason=breakaway"));
        r.c.on_move_size_end(1);
        assert!(r.logged("move end id=1 snaps=1"));
    }

    #[test]
    fn a_slide_off_a_window_is_logged_as_target_gone() {
        // SNAP-035, SNAP-060
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        r.move_to(Rect::new(295, 600, 495, 800)); // far below window 2: it is no longer a target
        assert!(r.logged("reason=target-gone"));
    }

    #[test]
    fn an_aligned_hold_is_logged() {
        // SNAP-034, SNAP-060
        let mut r = move_rig(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(505, 410, 705, 610)); // below window 2, left edge 5 px from its left edge
        assert!(r.logged("target=aligned"));
    }

    #[test]
    fn a_window_hidden_behind_another_does_not_attract() {
        // SNAP-038: window 3 sits above window 2 and covers it completely.
        let mut r = move_rig(false);
        {
            let mut s = r.snap.borrow_mut();
            let (f1, f2) = (s.windows[0].frame, s.windows[1].frame);
            s.stack = vec![(1, f1), (3, Rect::new(450, 150, 750, 450)), (2, f2)];
        }
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn the_dragged_window_never_covers_a_target() {
        // SNAP-038: the dragged window is on top and overlaps window 2's left edge at drag start.
        let mut r = move_rig(false);
        {
            let mut s = r.snap.borrow_mut();
            let f2 = s.windows[1].frame;
            s.stack = vec![(1, Rect::new(450, 200, 650, 400)), (2, f2)];
        }
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    // ---- magnetic attraction with the pointer hook ----

    /// Starts a move: the first location change leaves the window where it was.
    fn begin(r: &mut Rig) {
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 400, 450));
    }

    #[test]
    fn a_move_starts_the_hook_and_holds_the_cursor_instead_of_moving_the_window() {
        // SNAP-070, SNAP-072: the cursor at (300, 260) grabs window 1 100 px right of its left edge.
        let mut r = move_rig(true);
        begin(&mut r);
        assert_eq!(r.hook.borrow().starts, 1);
        assert!(r.logged("move start id=1 pointer"));
        // Window 1's right edge would be 5 px short of window 2 (at 500): the cursor goes 5 px further instead.
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("snap hold right=500 target=edge-to-edge"));
    }

    #[test]
    fn a_free_movement_goes_through_unchanged() {
        // SNAP-072
        let mut r = move_rig(true);
        begin(&mut r);
        assert_eq!(r.pointer(310, 270), None);
    }

    #[test]
    fn location_changes_never_move_the_window_with_the_hook() {
        // SNAP-072
        let mut r = move_rig(true);
        begin(&mut r);
        r.move_to(NEAR);
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn the_end_stops_the_hook_and_applies_nothing() {
        // SNAP-075
        let mut r = move_rig(true);
        begin(&mut r);
        r.pointer(395, 260);
        r.set(1, HELD);
        r.c.on_move_size_end(1);
        assert_eq!(r.hook.borrow().stops, 1);
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("move end id=1 snaps=1 pointer"));
        assert_eq!(r.pointer(390, 260), None);
    }

    #[test]
    fn the_pointer_lines_describe_the_hold_and_the_release() {
        // ENG-088, ENG-089
        let mut r = move_rig(true);
        begin(&mut r);
        assert_eq!(r.pointer(310, 270), None);
        assert!(!r.logged("diag: pointer hold"));
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        assert!(r.logged("diag: pointer hold proposed=395,260 cursor=400,260 window=300,250,500,450"));
        r.c.on_pointer_release(Point { x: 398, y: 260 });
        assert!(r.logged("diag: pointer release cursor=398,260 expected=400,260"));
    }

    #[test]
    fn location_changes_teach_the_grip_without_moving_anything() {
        // SNAP-077: the grip measured at the hook start is (100, 10); Windows really keeps the window 105 px left of
        // the cursor.
        let mut r = move_rig(true);
        begin(&mut r);
        assert_eq!(r.pointer(310, 270), None);
        r.move_to(Rect::new(205, 260, 405, 460));
        r.move_to(Rect::new(205, 260, 405, 460));
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("diag: pointer grip before=100,10 after=105,10"));
        // Window 1's right edge would be 5 px short of window 2 (at 500). With the learned grip the cursor goes to
        // 405, where Windows puts the window's right edge on 500.
        assert_eq!(r.pointer(400, 260), Some(Point { x: 405, y: 260 }));
    }

    #[test]
    fn a_held_window_off_its_target_is_put_on_it_before_the_release() {
        // SNAP-078: Windows really keeps the window 105 px left of the cursor, so it lands 5 px short of window 2.
        let mut r = move_rig(true);
        begin(&mut r);
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        r.move_to(Rect::new(295, 250, 495, 450));
        assert_eq!(r.hook.borrow().moved, None); // one report could be stale
        r.move_to(Rect::new(295, 250, 495, 450));
        assert_eq!(r.hook.borrow().moved, Some(Point { x: 405, y: 260 })); // the right edge lands on 500
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("diag: pointer settle cursor=405,260 window=300,250,500,450"));
    }

    #[test]
    fn a_held_window_that_stops_reporting_is_read_again() {
        // SNAP-078
        let mut r = move_rig(true);
        begin(&mut r);
        r.pointer(395, 260);
        r.move_to(Rect::new(295, 250, 495, 450)); // one report, then the window stands still
        assert!(r.armed.borrow().iter().any(|a| a.0 == TimerKind::Settle));
        r.c.on_timer(TimerKind::Settle);
        assert_eq!(r.hook.borrow().moved, Some(Point { x: 405, y: 260 }));
    }

    #[test]
    fn nothing_is_corrected_after_the_release() {
        // SNAP-078
        let mut r = move_rig(true);
        begin(&mut r);
        r.pointer(395, 260);
        r.c.on_pointer_release(Point { x: 400, y: 260 });
        r.move_to(Rect::new(295, 250, 495, 450));
        r.move_to(Rect::new(295, 250, 495, 450));
        assert_eq!(r.hook.borrow().moved, None);
    }

    #[test]
    fn a_button_release_stops_the_hook_before_the_end_event() {
        // SNAP-075
        let mut r = move_rig(true);
        begin(&mut r);
        r.c.on_pointer_release(Point { x: 300, y: 260 });
        assert_eq!(r.hook.borrow().stops, 1);
        r.c.on_move_size_end(1);
        assert_eq!(r.hook.borrow().stops, 1);
    }

    #[test]
    fn a_new_drag_stops_a_hook_left_running() {
        // SNAP-075
        let mut r = move_rig(true);
        begin(&mut r);
        r.c.on_move_size_start(1);
        assert_eq!(r.hook.borrow().stops, 1);
    }

    #[test]
    fn without_the_hook_the_window_is_moved_back() {
        // SNAP-076
        let mut r = move_rig(true);
        r.hook.borrow_mut().fail = true;
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    #[test]
    fn an_unreadable_cursor_stops_the_hook_and_falls_back() {
        // SNAP-076
        let mut r = move_rig(true);
        r.hook.borrow_mut().at = None;
        r.c.on_move_size_start(1);
        r.move_to(NEAR);
        assert_eq!((r.hook.borrow().starts, r.hook.borrow().stops), (1, 1));
        assert_eq!(r.batch_count(), 1);
    }

    #[test]
    fn a_resize_holds_a_free_edge_at_the_next_window() {
        // SNAP-090, SNAP-091: the right edge was grabbed and has no seam
        let mut r = move_rig(true);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 420, 450));
        assert_eq!(r.hook.borrow().starts, 1);
        assert!(r.logged("resize start id=1 attract=right"), "{:?}", r.lines.borrow());
        // At the start the cursor at (300, 260) held the right edge at 400 (SNAP-079). Moving it to 395 puts the edge
        // 5 px short of window 2 (at 500): the cursor goes 5 px further, so Windows sizes the window up to the line.
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        assert!(r.logged("snap hold right=500 target=edge-to-edge"));
        // Sideways movement goes through: the top and bottom edges do not follow this drag.
        assert_eq!(r.pointer(390, 300), Some(Point { x: 400, y: 300 }));
        assert!(r.batches.borrow().is_empty());
        r.c.on_move_size_end(1);
        assert_eq!(r.hook.borrow().stops, 1);
        assert!(r.logged("resize end id=1 ok snaps=1"));
    }

    #[test]
    fn a_resize_attracts_with_coupling_off() {
        // SNAP-090
        let mut r = move_rig(true);
        r.c.live.active.set(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 420, 450));
        assert_eq!(r.hook.borrow().starts, 1);
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
    }

    #[test]
    fn the_grip_comes_from_the_start_of_the_drag() {
        // SNAP-079: the cursor at (300, 260) grabs window 1 (200..400) 100 px right of its left
        let mut r = move_rig(true);
        r.c.on_move_size_start(1);
        // A slow app: the cursor is 60 px further on when the window first reports, still 10 px from where it started.
        r.hook.borrow_mut().at = Some(Point { x: 360, y: 260 });
        r.move_to(Rect::new(210, 250, 410, 450));
        // With the grip from the start, the cursor at 395 puts the right edge 5 px short of window 2 (at 500), so it is
        // pulled in. A grip taken from the late report would put the edge at 445, out of reach.
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        assert!(r.logged("snap hold right=500 target=edge-to-edge"));
    }

    #[test]
    fn the_report_that_classifies_a_move_is_not_observed() {
        // SNAP-081: the window reports 60 px off the grip with the cursor still at the start. Lag counts from the
        // report after the one that classified the move, as in the C++ build, so one more such report is not lag yet.
        let mut r = move_rig(true);
        r.c.on_move_size_start(1);
        // The first report classifies the move; the second is the first one observed.
        r.move_to(Rect::new(260, 250, 460, 450));
        r.move_to(Rect::new(260, 250, 460, 450));

        // Not lagging: the cursor is still held, so the right edge stops 5 px short of window 2 and is pulled in.
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
    }

    #[test]
    fn a_move_lags_after_two_observed_reports_off_the_grip() {
        // SNAP-081: the same drag with one more report off the grip before the cursor moves
        let mut r = move_rig(true);
        r.c.on_move_size_start(1);
        for _ in 0..3 {
            r.move_to(Rect::new(260, 250, 460, 450));
        }
        assert_eq!(r.pointer(395, 260), None);
    }

    /// The window falls 60 px behind the cursor and then further, report after report (SNAP-081).
    fn lag(r: &mut Rig) {
        assert_eq!(r.pointer(360, 260), None);
        r.move_to(Rect::new(200, 250, 400, 450));
        assert_eq!(r.pointer(370, 260), None);
        r.move_to(Rect::new(205, 250, 405, 450));
        assert_eq!(r.pointer(380, 260), None);
        r.move_to(Rect::new(210, 250, 410, 450));
    }

    #[test]
    fn a_window_that_does_not_follow_the_cursor_is_snapped_when_dropped() {
        // SNAP-081, SNAP-082
        let mut r = move_rig(true);
        begin(&mut r); // grip (100, 10)
        lag(&mut r);
        // Nothing is held any more: the cursor goes where the mouse sends it, even 5 px short of window 2.
        assert_eq!(r.pointer(395, 260), None);
        assert_eq!(r.hook.borrow().moved, None);
        // The window lands 5 px short of window 2 and is put on the line when it is dropped.
        r.set(1, NEAR);
        r.c.on_move_size_end(1);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
        assert!(r.logged("move end id=1 snaps=0 pointer lag dropped"), "{:?}", r.lines.borrow());
    }

    #[test]
    fn a_lagging_window_dropped_away_from_a_line_is_left_where_it_is() {
        // SNAP-082
        let mut r = move_rig(true);
        begin(&mut r);
        lag(&mut r);
        r.set(1, Rect::new(240, 250, 440, 450));
        r.c.on_move_size_end(1);
        assert!(r.batches.borrow().is_empty());
        assert!(r.logged("move end id=1 snaps=0 pointer lag"));
        assert!(!r.logged("dropped"));
    }

    #[test]
    fn a_held_window_that_lands_off_the_line_is_put_on_it_when_dropped() {
        // SNAP-082
        let mut r = move_rig(true);
        begin(&mut r);
        // Held on window 2's edge at 500.
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
        // A slow app shows its window only after the release, 7 px past the line.
        r.set(1, Rect::new(307, 250, 507, 450));
        r.c.on_move_size_end(1);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
        assert!(r.logged("move end id=1 snaps=1 pointer dropped"), "{:?}", r.lines.borrow());
    }

    #[test]
    fn a_following_window_is_not_snapped_when_dropped() {
        // SNAP-075, SNAP-082
        let mut r = move_rig(true);
        begin(&mut r);
        r.set(1, NEAR);
        r.c.on_move_size_end(1);
        assert!(r.batches.borrow().is_empty());
    }

    #[test]
    fn a_resize_that_does_not_follow_the_cursor_is_snapped_when_dropped() {
        // SNAP-082: the right edge was grabbed at 400 by the cursor at 300
        let mut r = move_rig(true);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 420, 450));
        // The edge stays at 400 while the cursor goes on: 60 px behind and then further, report after report.
        assert_eq!(r.pointer(360, 260), None);
        r.move_to(Rect::new(200, 250, 400, 450));
        assert_eq!(r.pointer(370, 260), None);
        r.move_to(Rect::new(200, 250, 400, 450));
        assert_eq!(r.pointer(380, 260), None);
        r.move_to(Rect::new(200, 250, 400, 450));
        r.set(1, Rect::new(200, 250, 494, 450)); // 6 px short of window 2
        r.c.on_move_size_end(1);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, Rect::new(200, 250, 500, 450))]]);
        assert!(r.logged("resize end id=1 ok snaps=0 lag dropped"), "{:?}", r.lines.borrow());
    }

    #[test]
    fn without_a_cursor_at_the_start_the_grip_comes_from_the_first_report() {
        // SNAP-079
        let mut r = move_rig(true);
        r.hook.borrow_mut().at = None;
        r.c.on_move_size_start(1);
        r.hook.borrow_mut().at = Some(Point { x: 300, y: 260 });
        r.move_to(Rect::new(200, 250, 400, 450));
        assert_eq!(r.hook.borrow().starts, 1);
        assert_eq!(r.pointer(395, 260), Some(Point { x: 400, y: 260 }));
    }

    #[test]
    fn a_resize_is_not_attracted_with_attraction_off() {
        // SNAP-001
        let mut r = move_rig(true);
        r.c.live.attraction_active.set(false);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 420, 450));
        assert_eq!(r.hook.borrow().starts, 0);
        assert_eq!(r.c.on_pointer_move(Point { x: 1, y: 1 }), None);
    }

    #[test]
    fn an_edge_with_a_seam_is_left_to_coupling() {
        // SNAP-090, RESIZE-027: window 2 touches window 1's right edge; a corner drag grabs right and bottom
        let mut r = move_rig(true);
        r.snap.borrow_mut().windows[1].frame = Rect::new(400, 200, 600, 400);
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 420, 470));
        assert!(r.logged("resize start id=1 right=[2] attract=bottom"), "{:?}", r.lines.borrow());
        assert!(!r.batches.borrow().is_empty()); // coupling moved window 2
    }

    #[test]
    fn an_edge_leaves_the_line_it_starts_on() {
        // SNAP-092: the bottom edge sits on the screen edge and moves up
        let mut r = move_rig(true);
        r.snap.borrow_mut().windows[0].frame = Rect::new(200, 250, 400, 800);
        r.set(1, Rect::new(200, 250, 400, 800));
        r.c.on_move_size_start(1);
        r.move_to(Rect::new(200, 250, 400, 795));
        assert_eq!(r.hook.borrow().starts, 1);
        assert_eq!(r.pointer(300, 250), None); // 15 px up: free, no pull back to the screen edge
        assert!(!r.logged("snap hold"));
    }

    #[test]
    fn a_resize_is_not_held_below_the_minimum_size() {
        // SNAP-093: window 3 sits just below window 1 and ends at x = 380, so window 1's right edge may align with it
        let mut r = move_rig(true);
        r.snap.borrow_mut().windows.push(WinInfo { id: 3, frame: Rect::new(0, 460, 380, 700), min_w: 1, min_h: 1 });
        for min_w in [170, 190] {
            r.snap.borrow_mut().windows[0].min_w = min_w;
            r.lines.borrow_mut().clear();
            r.c.on_move_size_start(1);
            r.move_to(Rect::new(200, 250, 398, 450)); // the right edge was grabbed and moves left
            let _ = r.pointer(286, 260); // the free right edge reaches 384, 4 px from the line
                                         // Holding at 380 leaves window 1 180 px wide: allowed above a 170 px minimum, refused below 190.
            assert_eq!(r.logged("snap hold right=380"), min_w == 170, "min {min_w}");
            r.c.on_move_size_end(1);
        }
    }

    #[test]
    fn a_pointer_release_outside_a_move_does_nothing() {
        let mut r = move_rig(true);
        r.c.on_pointer_release(Point { x: 300, y: 260 });
        assert_eq!(r.hook.borrow().stops, 0);
    }

    // ---- Grab And Move (SNAP-100 to SNAP-104) ----

    /// The move rig with the Grab And Move setting on.
    fn tool_rig() -> Rig {
        let r = move_rig(false);
        r.c.live.attraction.set(AttractionOptions { grab_and_move: true, ..AttractionOptions::default() });
        r
    }

    impl Rig {
        /// Grab And Move puts the window at `frame`, as it does every 16 ms during its drag.
        fn tool_to(&mut self, frame: Rect) {
            self.set(1, frame);
            self.time.set(self.time.get() + 16);
            self.c.on_location_change(1);
        }

        fn tool_end_armed(&self) -> bool {
            self.armed.borrow().iter().any(|&(k, _)| k == TimerKind::ToolEnd)
        }

        /// The overlay is hidden and the window stands still long enough.
        fn release(&mut self) {
            self.armed.borrow_mut().clear();
            self.c.on_tool_drag_end(1);
            assert_eq!(*self.armed.borrow(), vec![(TimerKind::ToolEnd, 50)]);
            self.armed.borrow_mut().clear();
            self.time.set(self.time.get() + 50);
            self.c.on_timer(TimerKind::ToolEnd);
        }
    }

    #[test]
    fn a_dropped_window_is_put_on_a_line_within_the_pull_in_distance() {
        // SNAP-100, SNAP-102
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(250, 250, 450, 450));
        r.tool_to(NEAR);
        assert_eq!(r.batch_count(), 0); // SNAP-101: nothing is held during the drag
        r.release();
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
        assert_eq!((r.c.live.snaps.get(), r.c.live.move_drags.get()), (1, 0));
        assert!(r.logged("grab and move start id=1"));
        assert!(r.logged("snap hold right=500 target=edge-to-edge speed=0"));
        assert!(r.logged("grab and move end id=1 snaps=1 dropped"));
    }

    #[test]
    fn a_fast_drop_still_snaps() {
        // SNAP-102: no speed and no history
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(0, 250, 200, 450));
        r.set(1, NEAR); // a jump of 295 px in one report
        r.time.set(r.time.get() + 1);
        r.c.on_location_change(1);
        r.release();
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    #[test]
    fn a_drop_far_from_every_line_is_left_alone() {
        // SNAP-102
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(250, 300, 450, 500));
        r.release();
        assert_eq!(r.batch_count(), 0);
        assert!(r.logged("grab and move end id=1 snaps=0"));
        assert!(!r.logged("dropped"));
    }

    #[test]
    fn a_held_pause_does_not_end_the_drag() {
        // SNAP-101
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.time.set(r.time.get() + 1400); // the button is held still: Grab And Move reports nothing
        assert!(!r.tool_end_armed());
        r.c.on_timer(TimerKind::ToolEnd); // a stray expiry before the overlay is hidden does nothing
        assert_eq!(r.batch_count(), 0);
        r.tool_to(Rect::new(310, 250, 510, 450));
        r.release();
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    #[test]
    fn the_end_waits_until_the_window_stops_moving() {
        // SNAP-102
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(250, 250, 450, 450));
        r.c.on_tool_drag_end(1);
        r.armed.borrow_mut().clear();
        r.tool_to(NEAR); // the last move of Grab And Move lands after the overlay is hidden
        assert!(r.tool_end_armed());
        r.c.on_timer(TimerKind::ToolEnd);
        assert_eq!(*r.batches.borrow(), vec![vec![(1, HELD)]]);
    }

    #[test]
    fn the_overlay_showing_again_continues_the_drag() {
        // SNAP-102
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.c.on_tool_drag_end(1);
        r.c.on_tool_drag_start(1);
        r.c.on_timer(TimerKind::ToolEnd);
        assert_eq!(r.batch_count(), 0);
        r.release();
        assert_eq!(r.batch_count(), 1);
        assert_eq!(r.lines.borrow().iter().filter(|l| l.contains("grab and move start")).count(), 1);
    }

    #[test]
    fn a_resize_moves_only_the_grabbed_edge() {
        // SNAP-102, SNAP-090
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(200, 250, 450, 450));
        r.tool_to(Rect::new(200, 250, 495, 450));
        r.release();
        assert_eq!(*r.batches.borrow(), vec![vec![(1, Rect::new(200, 250, 500, 450))]]);
    }

    #[test]
    fn a_resize_is_not_held_below_the_minimum_width() {
        // SNAP-093: window 1 is 300 wide; its left edge is dragged to 255, 5 px from window 2's right edge at 250.
        // Holding it there leaves the window 350 wide.
        let mut r = tool_rig();
        r.snap.borrow_mut().windows = vec![
            WinInfo { id: 1, frame: Rect::new(300, 250, 600, 450), min_w: 348, min_h: 1 },
            WinInfo { id: 2, frame: Rect::new(50, 200, 250, 400), min_w: 1, min_h: 1 },
        ];
        r.set(1, Rect::new(300, 250, 600, 450));
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(255, 250, 600, 450));
        r.release();
        assert_eq!(*r.batches.borrow(), vec![vec![(1, Rect::new(250, 250, 600, 450))]]);

        r.batches.borrow_mut().clear();
        r.snap.borrow_mut().windows[0].min_w = 352;
        r.set(1, Rect::new(300, 250, 600, 450));
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(255, 250, 600, 450));
        r.release();
        assert_eq!(r.batch_count(), 0);
    }

    #[test]
    fn nothing_happens_with_the_setting_off() {
        // SNAP-100
        let mut r = move_rig(false);
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.c.on_tool_drag_end(1);
        assert!(!r.tool_end_armed());
        r.c.on_timer(TimerKind::ToolEnd);
        assert_eq!(r.batch_count(), 0);
        assert!(r.lines.borrow().is_empty());
    }

    #[test]
    fn nothing_happens_with_attraction_off() {
        // SNAP-001, SNAP-100
        let mut r = tool_rig();
        r.c.live.attraction_active.set(false);
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.c.on_tool_drag_end(1);
        assert!(!r.tool_end_armed());
        assert_eq!(r.batch_count(), 0);
    }

    #[test]
    fn an_ineligible_window_is_ignored_by_grab_and_move() {
        // SNAP-003, SNAP-100
        let mut r = tool_rig();
        r.c.on_tool_drag_start(7);
        r.c.on_tool_drag_end(7);
        assert!(!r.tool_end_armed());
        assert!(r.lines.borrow().is_empty());
    }

    #[test]
    fn the_grab_and_move_end_of_another_window_is_ignored() {
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.c.on_tool_drag_end(2);
        assert!(!r.tool_end_armed());
    }

    #[test]
    fn an_unreadable_window_at_the_end_is_left_alone() {
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.frames.borrow_mut().remove(&1);
        r.release();
        assert_eq!(r.batch_count(), 0);
        assert!(!r.logged("grab and move end"));
    }

    #[test]
    fn a_drag_run_by_windows_ends_a_grab_and_move_drag() {
        // SNAP-103
        let mut r = tool_rig();
        r.c.on_tool_drag_start(1);
        r.tool_to(NEAR);
        r.c.on_tool_drag_end(1);
        r.c.on_move_size_start(2);
        r.c.on_move_size_end(2);
        r.c.on_timer(TimerKind::ToolEnd);
        assert_eq!(r.batch_count(), 0);
        assert!(!r.logged("grab and move end"));
    }

    #[test]
    fn no_grab_and_move_drag_starts_during_a_drag_run_by_windows() {
        // SNAP-103
        let mut r = tool_rig();
        r.c.on_move_size_start(1);
        r.c.on_tool_drag_start(1);
        assert!(!r.logged("grab and move start"));
    }

    #[test]
    fn a_learned_minimum_limits_a_grab_and_move_resize() {
        // SNAP-093, RESIZE-037: window 1 learns a minimum width of 290 in a coupled resize, then a Grab And Move
        // resize may not hold it narrower.
        let mut r = tool_rig();
        r.snap.borrow_mut().windows = vec![
            WinInfo { id: 1, frame: Rect::new(0, 0, 300, 800), min_w: 1, min_h: 1 },
            WinInfo { id: 2, frame: Rect::new(300, 0, 1000, 800), min_w: 1, min_h: 1 },
        ];
        r.set(1, Rect::new(0, 0, 300, 800));
        r.set(2, Rect::new(300, 0, 1000, 800));
        r.force.borrow_mut().insert(1, Rect::new(0, 0, 290, 800));
        r.c.on_move_size_start(2);
        r.set(2, Rect::new(280, 0, 1000, 800));
        r.c.on_location_change(2);
        r.c.on_move_size_end(2);
        r.batches.borrow_mut().clear();
        r.force.borrow_mut().clear();
        r.snap.borrow_mut().windows = vec![
            WinInfo { id: 1, frame: Rect::new(0, 0, 300, 800), min_w: 1, min_h: 1 },
            WinInfo { id: 3, frame: Rect::new(250, 0, 1000, 100), min_w: 1, min_h: 1 },
        ];
        r.set(1, Rect::new(0, 0, 300, 800));
        r.c.on_tool_drag_start(1);
        r.tool_to(Rect::new(0, 0, 255, 800)); // the right edge 5 px from window 3's left edge, at 250
        r.release();
        assert_eq!(r.batch_count(), 0);
    }

    // ---- The notice for apps running as administrator (ENG-110) ----

    /// Window 2 belongs to an app running as administrator; counts the notices shown.
    struct ElevatedTwo(Rc<Cell<u32>>);

    impl crate::Elevation for ElevatedTwo {
        fn self_elevated(&self) -> bool {
            false
        }
        fn is_elevated(&self, id: u64) -> bool {
            id == 2
        }
        fn notice_dismissed_at(&self) -> Option<i64> {
            None
        }
        fn now_seconds(&self) -> i64 {
            0
        }
        fn show_notice(&self) -> bool {
            self.0.set(self.0.get() + 1);
            true
        }
    }

    fn with_notice(mut r: Rig) -> (Rig, Rc<Cell<u32>>) {
        let shows = Rc::new(Cell::new(0));
        r.c.notice = Some(crate::ElevatedNotice::new(Box::new(ElevatedTwo(shows.clone()))));
        (r, shows)
    }

    #[test]
    fn dragging_a_window_of_an_app_running_as_administrator_shows_the_notice() {
        // ENG-110
        let (mut r, shows) = with_notice(move_rig(false));
        r.c.on_move_size_start(1);
        assert_eq!(shows.get(), 0);
        r.c.on_move_size_end(1);
        r.c.on_move_size_start(2);
        assert_eq!(shows.get(), 1);
        assert!(r.logged("elevated window id=2 notice shown"));
    }

    #[test]
    fn an_ignored_drag_shows_no_notice() {
        // ENG-110
        let (mut r, shows) = with_notice(move_rig(false));
        r.c.live.active.set(false);
        r.c.live.attraction_active.set(false);
        r.c.on_move_size_start(2);
        assert_eq!(shows.get(), 0);
    }

    #[test]
    fn resizing_next_to_a_window_of_an_app_running_as_administrator_shows_the_notice() {
        // ENG-110
        let (mut r, shows) = with_notice(rig(two(), None));
        r.c.on_move_size_start(1);
        r.set(1, Rect::from_xywh(0, 0, 1800, 1440));
        r.c.on_location_change(1);
        assert_eq!(shows.get(), 1);
    }
}
