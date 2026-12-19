//! Host (`mb-host`, binary `magnetic-borders-rs`): the composition root, the only place that knows concrete
//! types. Wires `mb-win32` adapters into `mb-app::DragController`, loads settings, runs the message loop.
//! On non-Windows targets it only prints a message.
#![cfg_attr(windows, windows_subsystem = "windows")]

#[cfg(windows)]
mod app {
    use mb_app::{
        apply_reload, handle_request, with_enabled, Action, DragController, ElevatedNotice, EngineState, Live,
        Settings, VERSION,
    };
    use mb_win32::*;
    use std::path::PathBuf;
    use std::rc::Rc;
    use std::time::Instant;

    const TITLE: &str = "Magnetic Borders";

    /// Host state behind the tray and the pipe: implements `AppHandler`. Owned by the `Tray` thread-local
    /// slot after `Tray::create`; UI thread only.
    struct App {
        live: Rc<Live>,
        settings: Settings,
        shared: Shared,
        path: PathBuf,
        log: AppLog,
        started: Instant,
        /// `--verbose` was given: verbose logging stays on for this run (ENG-003).
        cli_verbose: bool,
        /// Verbose logging is on now (ENG-008).
        verbose: bool,
    }

    impl App {
        fn read_settings(&self) -> Result<Option<String>, String> {
            match std::fs::read_to_string(&self.path) {
                Ok(t) => Ok(Some(t)),
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
                Err(e) => Err(e.to_string()),
            }
        }

        /// Pushes current settings into the live knobs.
        fn apply(&mut self) {
            let s = &self.settings;
            self.live.tolerance_px.set(s.coupling_tolerance_px);
            self.live.active.set(s.coupling_active());
            self.live.attraction_active.set(s.attraction_active());
            self.live.attraction.set(s.attraction_options());
            self.live.warn_elevated_apps.set(s.warn_elevated_apps);
            self.shared.set_excluded(&s.excluded_apps);
            self.set_verbose(self.cli_verbose || self.settings.logging_verbose);
        }

        /// Turns verbose logging on or off; the inventory and the mover follow the log (ENG-008, ENG-009). Turning
        /// it on writes the system report (ENG-080).
        fn set_verbose(&mut self, on: bool) {
            use mb_app::Log;
            if on == self.verbose {
                return;
            }
            self.verbose = on;
            self.log.set_debug(on);
            let source = if on && self.cli_verbose { "--verbose" } else { "logging.verbose" };
            self.log.info(&format!("verbose logging {} ({source})", if on { "on" } else { "off" }));
            if on {
                log_system_diagnostics(&self.log);
            }
        }

        fn state(&self) -> EngineState {
            EngineState {
                engine: "rust".into(),
                version: VERSION.into(),
                pid: std::process::id(),
                enabled: self.settings.enabled,
                coupling_enabled: self.settings.coupling_enabled,
                coupling_tolerance_px: self.settings.coupling_tolerance_px,
                drags: self.live.drags.get(),
                coupled_drags: self.live.coupled_drags.get(),
                uptime_s: self.started.elapsed().as_secs(),
            }
        }

        fn reload(&mut self) {
            let (new, warn) = apply_reload(&self.settings, self.read_settings());
            if let Some(w) = warn {
                self.log.warn(&w);
            }
            if new != self.settings {
                use mb_app::Log;
                self.log.info(&new.log_line());
                self.settings = new;
                self.apply();
            }
        }
    }

    impl AppHandler for App {
        fn on_settings_changed(&mut self) {
            self.reload();
        }

        fn on_pipe(&mut self, line: &str) -> (String, bool) {
            let r = handle_request(line, &self.state());
            match r.action {
                Action::Reload => self.reload(),
                Action::Quit | Action::None => {}
            }
            (r.line, r.action == Action::Quit)
        }

        fn is_enabled(&self) -> bool {
            self.settings.enabled
        }

        fn on_warning(&mut self, message: &str) {
            self.log.warn(message);
        }

        fn toggle_enabled(&mut self) {
            use mb_app::Log;
            let text = match self.read_settings() {
                Ok(t) => t.unwrap_or_default(),
                Err(e) => {
                    self.log.warn(&format!("could not read settings.json; the Enabled switch was not changed: {e}"));
                    return;
                }
            };
            let current = Settings::parse(&text).map_or(true, |s| s.enabled);
            let result = with_enabled(&text, !current).and_then(|out| write_atomic(&self.path, &out));
            match result {
                Ok(()) => self
                    .log
                    .info(&format!("Enabled switched {} from the tray menu", if current { "off" } else { "on" })),
                Err(e) => {
                    self.log.warn(&format!("could not update settings.json; the Enabled switch was not changed: {e}"));
                }
            }
        }
    }

    /// Writes `text` to a temp file next to `path`, then replaces `path` with it.
    fn write_atomic(path: &std::path::Path, text: &str) -> Result<(), String> {
        let mut tmp = path.as_os_str().to_owned();
        tmp.push(".tmp");
        let tmp = PathBuf::from(tmp);
        let r = std::fs::write(&tmp, text).and_then(|()| std::fs::rename(&tmp, path));
        if r.is_err() {
            let _ = std::fs::remove_file(&tmp);
        }
        r.map_err(|e| e.to_string())
    }

    /// Starts the engine: single-instance check, settings, controller, hooks, tray, then blocks in the
    /// message loop until quit.
    /// Runs the engine. Returns the exit code: 0, or 1 when another instance is running.
    pub fn run() -> anyhow::Result<u8> {
        use mb_app::Log;
        let args: Vec<String> = std::env::args().collect();
        let console = args.iter().any(|a| a == "--console");
        let verbose = args.iter().any(|a| a == "--verbose" || a == "-v");
        if console {
            alloc_console();
        }
        set_dpi_awareness();
        let Some(_instance) = SingleInstance::acquire() else {
            message_box("Magnetic Borders", "Magnetic Borders is already running.");
            return Ok(1);
        };
        let data = std::env::var_os("LOCALAPPDATA").map_or_default(PathBuf::from).join("MagneticBorders");
        let _ = std::fs::create_dir_all(&data);
        let path = data.join("settings.json");
        let log = AppLog::open(&data.join("logs").join("rust.log"), console, false);
        log.info(&format!("Magnetic Borders (Rust) {VERSION} starting, pid {}", std::process::id()));

        let (s, warn) = apply_reload(
            &Settings::default(),
            match std::fs::read_to_string(&path) {
                Ok(t) => Ok(Some(t)),
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
                Err(e) => Err(e.to_string()),
            },
        );
        if let Some(w) = warn {
            log.warn(&w);
        }
        log.info(&s.log_line());
        if !drag_full_windows_enabled() {
            log.warn("'Show window contents while dragging' is off; live magnetic coupling will not work.");
        }

        let shared = Shared::default();
        let live = Rc::new(Live::new(s.coupling_active(), s.coupling_tolerance_px));
        let controller = DragController::new(
            Win32Inventory::new(shared.clone(), &s.excluded_apps).with_diagnostics(log.clone()),
            Win32Mover::with_diagnostics(shared.clone(), log.clone()),
            MonotonicClock::new(),
            Win32Timer,
            log.clone(),
            "rust",
            s.coupling_tolerance_px,
        )
        .with_live(live.clone())
        .with_pointer_hook(Box::new(Win32PointerHook::new()))
        .with_elevated_notice(ElevatedNotice::new(Box::new(Win32Elevation::default())));
        let mut app = App {
            live,
            settings: s,
            shared,
            path,
            log: log.clone(),
            started: Instant::now(),
            cli_verbose: verbose,
            verbose: false,
        };
        app.apply();
        let _events = EventSource::install(Box::new(controller))?;
        let _tray =
            Tray::create(AppInfo { title: TITLE.into(), version: VERSION.into(), data_dir: data }, Box::new(app))?;
        log.info("running");
        run_message_loop();
        log.info("exiting");
        Ok(0)
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn write_atomic_replaces_the_file_and_leaves_no_temp_file() {
            let dir = std::env::temp_dir().join(format!("mb-host-{}", std::process::id()));
            std::fs::create_dir_all(&dir).unwrap();
            let path = dir.join("settings.json");
            write_atomic(&path, "one").unwrap();
            write_atomic(&path, "two").unwrap();
            assert_eq!(std::fs::read_to_string(&path).unwrap(), "two");
            assert!(!dir.join("settings.json.tmp").exists());
            std::fs::remove_dir_all(&dir).unwrap();
        }

        #[test]
        fn write_atomic_reports_an_unwritable_path() {
            let missing =
                std::env::temp_dir().join(format!("mb-host-missing-{}", std::process::id())).join("settings.json");
            assert!(write_atomic(&missing, "x").is_err());
        }
    }
}

/// A start-up failure shows an error box and exits with code 2, like the C++ engine (ENG-098).
#[cfg(windows)]
fn main() -> std::process::ExitCode {
    match app::run() {
        Ok(code) => std::process::ExitCode::from(code),
        Err(e) => {
            mb_win32::error_box("Magnetic Borders - fatal error", &format!("{e:#}"));
            std::process::ExitCode::from(2)
        }
    }
}

#[cfg(not(windows))]
fn main() {
    eprintln!("magnetic-borders-rs only runs on Windows");
}
