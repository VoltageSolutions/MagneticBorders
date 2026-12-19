//! Test tooling (`mb-fixtures`): parses `.layout` fixtures and runs them over the pure domain (`mb-core`).
//! Used by the `fixture-runner` binary and the integration test over `tests/fixtures`.
use mb_core::{
    build_seam, make_target, propagate, screen_side_targets, Attraction, AttractionConfig, Config, Edge, Rect, WinInfo,
};
use std::fmt::Write;
use std::path::Path;

#[derive(Debug, thiserror::Error)]
/// Failure while loading or checking a fixture.
pub enum FixtureError {
    /// The fixture text is malformed.
    #[error("parse error: {0}")]
    Parse(String),
    /// The file could not be read.
    #[error("io: {0}")]
    Io(#[from] std::io::Error),
    /// A computed frame or clamp differs from an `expect` line.
    #[error("{0}")]
    Mismatch(String),
}

type Result<T> = std::result::Result<T, FixtureError>;

fn perr<T>(m: impl Into<String>) -> Result<T> {
    Err(FixtureError::Parse(m.into()))
}

/// One step of an attraction fixture: the time, where Windows puts the window, and where the attraction holds it.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Step {
    /// Milliseconds since the drag started.
    pub t: u64,
    /// The free frame: where Windows puts the window.
    pub free: Rect,
    /// The expected held frame.
    pub held: Rect,
}

/// The move or resize of an attraction fixture.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Attract {
    /// Index of the moved or resized window.
    pub window: usize,
    /// The grabbed edges of a resize, indexed by `Edge`; `None` for a move.
    pub resize: Option<[bool; 4]>,
}

/// One parsed `.layout` test case: windows, then either a coupling drag or an attraction move or resize, and the
/// expected result.
pub struct Fixture {
    /// Coupling tolerance (default 12).
    pub tolerance: i32,
    /// Work area (default: effectively unbounded).
    pub work_area: Rect,
    /// Window names, parallel to `windows`.
    pub names: Vec<String>,
    /// Windows; the id is the index.
    pub windows: Vec<WinInfo>,
    /// The drag: window index, edge, and signed delta. Required.
    pub drag: Option<(usize, Edge, i32)>,
    /// Expected final frames by window index; unlisted windows must stay put.
    pub expects: Vec<(usize, Rect)>,
    /// Expected final position of the dragged edge.
    pub expect_clamp: Option<i32>,
    /// Attraction tunables from the `attraction` line (defaults otherwise).
    pub attraction: AttractionConfig,
    /// The move or resize of an attraction fixture.
    pub attract: Option<Attract>,
    /// The steps of an attraction fixture, in order.
    pub steps: Vec<Step>,
    /// The expected frame of the release snap.
    pub drop: Option<Rect>,
}

/// The result of an attraction fixture: the held frame after each step, and the release snap.
#[derive(Debug, PartialEq, Eq)]
pub struct AttractOutcome {
    /// The held frame after each step.
    pub held: Vec<Rect>,
    /// Where the release snap puts the window, when the fixture has a `drop` line.
    pub dropped: Option<Rect>,
}

fn edge(e: &str) -> Result<Edge> {
    match e {
        "left" => Ok(Edge::Left),
        "right" => Ok(Edge::Right),
        "top" => Ok(Edge::Top),
        "bottom" => Ok(Edge::Bottom),
        _ => perr(format!("bad edge {e}")),
    }
}

fn switch(v: &str) -> Result<bool> {
    match v {
        "on" => Ok(true),
        "off" => Ok(false),
        _ => perr(format!("expected 'on' or 'off', got {v}")),
    }
}

fn number<T: std::str::FromStr>(v: &str) -> Result<T> {
    v.parse().map_err(|_| FixtureError::Parse(format!("bad number '{v}'")))
}

fn pair(s: &str, sep: char) -> Result<(i32, i32)> {
    let (a, b) = s.split_once(sep).ok_or_else(|| FixtureError::Parse(format!("bad pair '{s}'")))?;
    let p = |x: &str| x.parse::<i32>().map_err(|_| FixtureError::Parse(format!("bad number '{x}'")));
    Ok((p(a)?, p(b)?))
}

fn rect(pos: &str, size: &str) -> Result<Rect> {
    let (x, y) = pair(pos, ',')?;
    let (w, h) = pair(size, 'x')?;
    Ok(Rect::from_xywh(x, y, w, h))
}

impl Fixture {
    fn idx(&self, n: &str) -> Result<usize> {
        self.names.iter().position(|x| x == n).ok_or_else(|| FixtureError::Parse(format!("unknown window {n}")))
    }

    /// Parses fixture text; `#` starts a comment.
    #[allow(clippy::many_single_char_names)] // the parser binds one short name per token of the line grammar
    pub fn parse(text: &str) -> Result<Fixture> {
        let mut f = Fixture {
            tolerance: 12,
            work_area: Rect::from_xywh(-100_000, -100_000, 200_000, 200_000),
            names: vec![],
            windows: vec![],
            drag: None,
            expects: vec![],
            expect_clamp: None,
            attraction: AttractionConfig::default(),
            attract: None,
            steps: vec![],
            drop: None,
        };
        for line in text.lines() {
            let line = line.split('#').next().unwrap_or("");
            let t: Vec<&str> = line.split_whitespace().collect();
            match t.as_slice() {
                [] => {}
                ["tolerance", v] => f.tolerance = v.parse().map_err(|_| FixtureError::Parse("tolerance".into()))?,
                ["workarea", p, s] => f.work_area = rect(p, s)?,
                ["win", n, p, s, rest @ ..] => {
                    let fr = rect(p, s)?;
                    let (min_w, min_h) = match rest {
                        [] => (1, 1),
                        ["min", m] => pair(m, 'x')?,
                        _ => return perr(format!("bad win line: {line}")),
                    };
                    f.names.push(n.to_string());
                    f.windows.push(WinInfo { id: f.windows.len() as u64, frame: fr, min_w, min_h });
                }
                ["drag", n, e, d] => {
                    let edge = edge(e)?;
                    let delta = d.parse().map_err(|_| FixtureError::Parse(format!("bad delta {d}")))?;
                    f.drag = Some((f.idx(n)?, edge, delta));
                }
                ["attraction", settings @ ..] if !settings.is_empty() && settings.len() % 2 == 0 => {
                    for kv in settings.chunks(2) {
                        match kv {
                            ["distance", v] => f.attraction.pull_in = number(v)?,
                            ["breakaway", v] => f.attraction.breakaway = number(v)?,
                            ["speed", v] => f.attraction.max_speed = f64::from(number::<i32>(v)?),
                            ["screen", v] => f.attraction.screen_edges = switch(v)?,
                            ["windows", v] => f.attraction.windows = switch(v)?,
                            _ => return perr(format!("bad attraction setting in: {line}")),
                        }
                    }
                }
                ["move", n] => f.attract = Some(Attract { window: f.idx(n)?, resize: None }),
                ["resize", n, edges @ ..] if (1..=2).contains(&edges.len()) => {
                    let mut grabbed = [false; 4];
                    for e in edges {
                        grabbed[edge(e)? as usize] = true;
                    }
                    f.attract = Some(Attract { window: f.idx(n)?, resize: Some(grabbed) });
                }
                ["step", t, p, s, "->", hp, hs] => {
                    f.steps.push(Step { t: number(t)?, free: rect(p, s)?, held: rect(hp, hs)? });
                }
                ["drop", "->", p, s] => f.drop = Some(rect(p, s)?),
                ["expect", "clamp", v] => {
                    f.expect_clamp = Some(v.parse().map_err(|_| FixtureError::Parse("clamp".into()))?);
                }
                ["expect", n, p, s] => {
                    let i = f.idx(n)?;
                    f.expects.push((i, rect(p, s)?));
                }
                _ => return perr(format!("unrecognised line: {line}")),
            }
        }
        if f.drag.is_some() == f.attract.is_some() {
            return perr("a fixture needs either a drag line or a move or resize line");
        }
        if f.attract.is_some() && f.steps.is_empty() {
            return perr("an attraction fixture needs a step line");
        }
        if f.drop.is_some() && f.attract.is_some_and(|a| a.resize.is_some()) {
            return perr("a drop line goes with a move, not a resize");
        }
        if f.attract.is_none() && (!f.steps.is_empty() || f.drop.is_some()) {
            return perr("step and drop lines go with a move or resize line");
        }
        Ok(f)
    }

    /// An attraction like the drag controller builds at the start (SNAP-030 to SNAP-038, SNAP-090 to SNAP-093): the
    /// other windows as targets, each partly covered by the windows listed before it (z-order, top first), and the
    /// sides of the work area.
    fn start_attraction(&self, a: Attract) -> Attraction {
        let moved = &self.windows[a.window];
        let mut cfg = self.attraction;
        if let Some(edges) = a.resize {
            cfg.edges = edges;
            cfg.min_w = moved.min_w;
            cfg.min_h = moved.min_h;
        }
        let targets = self
            .windows
            .iter()
            .enumerate()
            .filter(|&(i, _)| i != a.window)
            .map(|(i, w)| {
                let above: Vec<Rect> = self.windows[..i]
                    .iter()
                    .enumerate()
                    .filter(|&(j, _)| j != a.window)
                    .map(|(_, o)| o.frame)
                    .collect();
                make_target(&w.frame, &above)
            })
            .collect();
        let sides = screen_side_targets(&self.work_area, &[self.work_area]);
        let mut attraction = Attraction::new(cfg, targets, self.work_area, sides);
        if a.resize.is_some() {
            attraction.block_start(&moved.frame); // SNAP-092
        }
        attraction
    }

    /// Attraction fixtures: puts every step through one attraction, and the last free frame through a new one for
    /// `drop` (SNAP-082). `None` for a coupling fixture.
    pub fn run_attraction(&self) -> Option<AttractOutcome> {
        let a = self.attract?;
        let mut attraction = self.start_attraction(a);
        let held = self.steps.iter().map(|s| attraction.update(&s.free, s.t)).collect();
        let dropped = self.drop.and_then(|_| {
            let last = self.steps.last()?;
            Some(self.start_attraction(a).update(&last.free, last.t))
        });
        Some(AttractOutcome { held, dropped })
    }

    /// Coupling fixtures: returns final frames (by window index) and the final dragged-edge position. An attraction
    /// fixture returns the start frames and 0.
    pub fn run(&self) -> (Vec<Rect>, i32) {
        let Some((di, edge, delta)) = self.drag else {
            return (self.windows.iter().map(|w| w.frame).collect(), 0);
        };
        let mut out: Vec<Rect> = self.windows.iter().map(|w| w.frame).collect();
        let x = self.windows[di].frame.get(edge);
        let cfg = Config { coupling_tolerance: self.tolerance };
        let pos = match build_seam(&self.windows, di as u64, edge, self.work_area, cfg) {
            Some(seam) => {
                let plan = propagate(&seam, x + delta);
                for (id, r) in plan.moves {
                    out[id as usize] = r;
                }
                plan.clamped_pos
            }
            None => x + delta,
        };
        out[di] = out[di].with(edge, pos);
        (out, pos)
    }

    /// Runs the fixture and compares against the `expect` lines, or the `step` and `drop` lines.
    pub fn check(&self) -> Result<()> {
        if let Some(o) = self.run_attraction() {
            for (s, got) in self.steps.iter().zip(&o.held) {
                if *got != s.held {
                    return Err(FixtureError::Mismatch(format!("step {}: got {got:?} want {:?}", s.t, s.held)));
                }
            }
            if self.drop.is_some() && o.dropped != self.drop {
                return Err(FixtureError::Mismatch(format!("drop: got {:?} want {:?}", o.dropped, self.drop)));
            }
            return Ok(());
        }
        let (out, pos) = self.run();
        for (i, w) in self.windows.iter().enumerate() {
            let want = self.expects.iter().find(|(e, _)| *e == i).map_or(w.frame, |(_, r)| *r);
            if out[i] != want {
                return Err(FixtureError::Mismatch(format!("{}: got {:?} want {:?}", self.names[i], out[i], want)));
            }
        }
        if let Some(c) = self.expect_clamp {
            if c != pos {
                return Err(FixtureError::Mismatch(format!("clamp got {pos} want {c}")));
            }
        }
        Ok(())
    }

    /// `id x,y WxH` lines sorted by id (name) for a coupling fixture; `step t x,y WxH` lines and a `drop x,y WxH`
    /// line for an attraction fixture.
    pub fn print(&self) -> String {
        let line = |r: &Rect| format!("{},{} {}x{}", r.l, r.t, r.width(), r.height());
        if let Some(o) = self.run_attraction() {
            let mut out = String::new();
            for (s, r) in self.steps.iter().zip(&o.held) {
                let _ = writeln!(out, "step {} {}", s.t, line(r));
            }
            if let Some(r) = o.dropped {
                let _ = writeln!(out, "drop {}", line(&r));
            }
            return out;
        }
        let (out, _) = self.run();
        let mut rows: Vec<(String, Rect)> = self.names.iter().cloned().zip(out).collect();
        rows.sort_by(|a, b| a.0.cmp(&b.0));
        rows.iter().fold(String::new(), |mut out, (n, r)| {
            let _ = writeln!(out, "{n} {},{} {}x{}", r.l, r.t, r.width(), r.height());
            out
        })
    }
}

/// Reads and parses a fixture file.
pub fn load(path: &Path) -> Result<Fixture> {
    Fixture::parse(&std::fs::read_to_string(path)?)
}

/// All `.layout` files under `path` (a file or directory), sorted.
pub fn collect(path: &Path) -> Result<Vec<std::path::PathBuf>> {
    if path.is_file() {
        return Ok(vec![path.to_path_buf()]);
    }
    let mut v: Vec<_> = std::fs::read_dir(path)?
        .filter_map(|e| e.ok().map(|e| e.path()))
        .filter(|p| p.extension().is_some_and(|x| x == "layout"))
        .collect();
    v.sort();
    Ok(v)
}

#[cfg(test)]
mod tests {
    use super::*;

    const BASIC: &str = "win a 0,0 1720x1440\nwin b 1720,0 1720x1440 min 1600x1\ndrag a right 200\n";

    fn temp_dir(name: &str) -> std::path::PathBuf {
        let d = std::env::temp_dir().join(format!("mb-fixtures-{name}-{}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn parse_reads_windows_minimums_and_comments() {
        let f = Fixture::parse(&format!("# header\ntolerance 20 # inline\nworkarea 0,0 3440x1440\n{BASIC}")).unwrap();
        assert_eq!(f.tolerance, 20);
        assert_eq!(f.work_area, Rect::from_xywh(0, 0, 3440, 1440));
        assert_eq!(f.names, ["a", "b"]);
        assert_eq!((f.windows[1].min_w, f.windows[1].min_h), (1600, 1));
        assert_eq!(f.drag, Some((0, Edge::Right, 200)));
    }

    #[test]
    fn run_clamps_the_dragged_edge_to_neighbour_minimum() {
        let f = Fixture::parse(BASIC).unwrap();
        let (frames, pos) = f.run();
        assert_eq!(pos, 1840);
        assert_eq!(frames[0], Rect::new(0, 0, 1840, 1440));
        assert_eq!(frames[1], Rect::new(1840, 0, 3440, 1440));
    }

    #[test]
    fn run_without_a_seam_moves_only_the_dragged_window() {
        let f = Fixture::parse("win a 0,0 100x100\ndrag a bottom 5\n").unwrap();
        let (frames, pos) = f.run();
        assert_eq!((frames[0], pos), (Rect::new(0, 0, 100, 105), 105));
    }

    #[test]
    fn check_passes_on_matching_expectations_and_fails_on_mismatch() {
        let ok =
            Fixture::parse(&format!("{BASIC}expect a 0,0 1840x1440\nexpect b 1840,0 1600x1440\nexpect clamp 1840\n"))
                .unwrap();
        assert!(ok.check().is_ok());
        let bad = Fixture::parse(&format!("{BASIC}expect a 0,0 1x1\n")).unwrap();
        assert!(matches!(bad.check(), Err(FixtureError::Mismatch(_))));
        let bad_clamp =
            Fixture::parse(&format!("{BASIC}expect a 0,0 1840x1440\nexpect b 1840,0 1600x1440\nexpect clamp 1\n"))
                .unwrap();
        assert!(bad_clamp.check().unwrap_err().to_string().contains("clamp"));
    }

    #[test]
    fn print_lists_windows_sorted_by_name() {
        let f = Fixture::parse("win b 0,0 10x10\nwin a 20,0 10x10\ndrag b bottom 0\n").unwrap();
        assert_eq!(f.print(), "a 20,0 10x10\nb 0,0 10x10\n");
    }

    #[test]
    fn parse_rejects_malformed_fixtures() {
        for text in [
            "win a 0,0 10x10\n",
            "win a 0,0 10x10\ndrag a middle 5\n",
            "win a 0,0 10x10\ndrag z left 5\n",
            "win a 0,0 10x10\ndrag a left x\n",
            "win a 0,0 10x10 junk\ndrag a left 1\n",
            "win a 0;0 10x10\ndrag a left 1\n",
            "win a 0,0 10xq\ndrag a left 1\n",
            "tolerance x\n",
            "win a 0,0 10x10\ndrag a left 1\nexpect clamp x\n",
            "win a 0,0 10x10\ndrag a left 1\nexpect z 0,0 1x1\n",
            "frobnicate\n",
        ] {
            assert!(matches!(Fixture::parse(text), Err(FixtureError::Parse(_))), "accepted: {text:?}");
        }
    }

    const ATTRACT: &str = "workarea 0,0 3440x1440\nwin a 0,0 1280x1440\nwin b 1340,200 800x600\n";

    #[test]
    fn parse_reads_attraction_directives() {
        let f = Fixture::parse(&format!(
            "attraction distance 8 breakaway 30 speed 900 screen off windows off\n{ATTRACT}resize b left top\n\
             step 0 1340,200 800x600 -> 1340,200 800x600\n"
        ))
        .unwrap();
        let c = f.attraction;
        assert_eq!((c.pull_in, c.breakaway, c.max_speed, c.screen_edges, c.windows), (8, 30, 900.0, false, false));
        let mut grabbed = [false; 4];
        grabbed[Edge::Left as usize] = true;
        grabbed[Edge::Top as usize] = true;
        assert_eq!(f.attract, Some(Attract { window: 1, resize: Some(grabbed) }));
        assert_eq!(f.steps.len(), 1);
        assert_eq!(f.drop, None);
    }

    #[test]
    fn a_move_snaps_holds_and_drops() {
        let f = Fixture::parse(&format!(
            "{ATTRACT}move b\nstep 0 1340,200 800x600 -> 1340,200 800x600\n\
             step 500 1290,200 800x600 -> 1280,200 800x600\nstep 550 1290,210 800x600 -> 1280,210 800x600\n\
             drop -> 1280,210 800x600\n"
        ))
        .unwrap();
        assert!(f.check().is_ok());
        assert_eq!(
            f.print(),
            "step 0 1340,200 800x600\nstep 500 1280,200 800x600\nstep 550 1280,210 800x600\ndrop 1280,210 800x600\n"
        );
        assert_eq!(f.run(), (vec![Rect::from_xywh(0, 0, 1280, 1440), Rect::from_xywh(1340, 200, 800, 600)], 0));
    }

    #[test]
    fn a_resize_moves_only_the_grabbed_edge() {
        let f = Fixture::parse(&format!(
            "{ATTRACT}resize b left\nstep 0 1340,200 800x600 -> 1340,200 800x600\n\
             step 500 1290,200 850x600 -> 1280,200 860x600\n"
        ))
        .unwrap();
        assert!(f.check().is_ok());
        assert!(Fixture::parse("win a 0,0 10x10\ndrag a left 1\n").unwrap().run_attraction().is_none());
    }

    #[test]
    fn check_reports_attraction_mismatches() {
        let mut f = Fixture::parse(&format!(
            "{ATTRACT}move b\nstep 50 1290,200 800x600 -> 1290,200 800x600\ndrop -> 1290,200 800x600\n"
        ))
        .unwrap();
        assert!(f.check().unwrap_err().to_string().contains("step 50"));
        f.steps[0].held = Rect::from_xywh(1280, 200, 800, 600);
        assert!(f.check().unwrap_err().to_string().contains("drop"));
    }

    #[test]
    fn parse_rejects_malformed_attraction_fixtures() {
        let step = "step 0 1340,200 800x600 -> 1340,200 800x600\n";
        for text in [
            format!("{ATTRACT}attraction distance\nmove b\n{step}"),
            format!("{ATTRACT}attraction depth 3\nmove b\n{step}"),
            format!("{ATTRACT}attraction screen maybe\nmove b\n{step}"),
            format!("{ATTRACT}attraction distance x\nmove b\n{step}"),
            format!("{ATTRACT}move b\n"),
            format!("{ATTRACT}move b\ndrag a right 1\n{step}"),
            format!("{ATTRACT}resize b left\n{step}drop -> 0,0 1x1\n"),
            format!("{ATTRACT}resize b middle\n{step}"),
            format!("{ATTRACT}drag a right 1\n{step}"),
            format!("{ATTRACT}move b\nstep 0 1340,200 800x600 => 1340,200 800x600\n"),
            format!("{ATTRACT}move z\n{step}"),
            ATTRACT.to_string(),
        ] {
            assert!(matches!(Fixture::parse(&text), Err(FixtureError::Parse(_))), "accepted: {text:?}");
        }
    }

    #[test]
    fn load_reads_a_file_and_reports_missing_files() {
        let d = temp_dir("load");
        let p = d.join("one.layout");
        std::fs::write(&p, BASIC).unwrap();
        assert!(load(&p).is_ok());
        assert!(matches!(load(&d.join("missing.layout")), Err(FixtureError::Io(_))));
        std::fs::remove_dir_all(&d).unwrap();
    }

    #[test]
    fn collect_returns_sorted_layout_files_only() {
        let d = temp_dir("collect");
        for n in ["b.layout", "a.layout", "notes.txt"] {
            std::fs::write(d.join(n), BASIC).unwrap();
        }
        let names: Vec<_> =
            collect(&d).unwrap().iter().map(|p| p.file_name().unwrap().to_string_lossy().into_owned()).collect();
        assert_eq!(names, ["a.layout", "b.layout"]);
        assert_eq!(collect(&d.join("a.layout")).unwrap().len(), 1);
        std::fs::remove_dir_all(&d).unwrap();
    }
}
