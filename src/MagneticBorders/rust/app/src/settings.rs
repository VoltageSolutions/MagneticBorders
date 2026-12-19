//! Settings model (schema 1), lenient parsing and the reload rule.

use crate::AttractionOptions;
use serde_json::Value;

/// Settings model (schema 1). Unknown keys are ignored here (the settings app preserves them).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Settings {
    /// Master switch.
    pub enabled: bool,
    /// Coupling feature switch (`coupling.enabled`).
    pub coupling_enabled: bool,
    /// Coupling tolerance in pixels, 0 to 64 (`coupling.tolerance_px`).
    pub coupling_tolerance_px: i32,
    /// Magnetic attraction switch (`attraction.enabled`).
    pub attraction_enabled: bool,
    /// Pull-in distance in pixels, 0 to 64 (`attraction.distance_px`).
    pub attraction_distance_px: i32,
    /// Breakaway distance in pixels, 0 to 128 (`attraction.breakaway_px`).
    pub attraction_breakaway_px: i32,
    /// Snapping speed limit in pixels per second, 100 to 5000 (`attraction.max_speed`).
    pub attraction_max_speed: i32,
    /// Work-area sides are targets (`attraction.screen_edges`).
    pub attraction_screen_edges: bool,
    /// Other windows are targets (`attraction.windows`).
    pub attraction_windows: bool,
    /// Windows moved or resized with `PowerToys` Grab And Move are put on a line when dropped (`attraction.grab_and_move`).
    pub attraction_grab_and_move: bool,
    /// Executable names whose windows are never coupled.
    pub excluded_apps: Vec<String>,
    /// Verbose logging (`logging.verbose`).
    pub logging_verbose: bool,
    /// The notice for apps running as administrator (`warnings.elevated_apps`, ENG-112).
    pub warn_elevated_apps: bool,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            enabled: true,
            coupling_enabled: true,
            coupling_tolerance_px: 12,
            attraction_enabled: true,
            attraction_distance_px: 16,
            attraction_breakaway_px: 24,
            attraction_max_speed: 600,
            attraction_screen_edges: true,
            attraction_windows: true,
            attraction_grab_and_move: false,
            excluded_apps: vec![],
            logging_verbose: false,
            warn_elevated_apps: true,
        }
    }
}

fn bool_of(v: Option<&Value>, d: bool) -> bool {
    v.and_then(Value::as_bool).unwrap_or(d)
}

fn int_of(v: Option<&Value>, d: i32, lo: i32, hi: i32) -> i32 {
    match v.and_then(|v| v.as_i64().or_else(|| v.as_f64().map(|f| f.round() as i64))) {
        Some(n) => n.clamp(i64::from(lo), i64::from(hi)) as i32,
        None => d,
    }
}

fn px_of(v: Option<&Value>, d: i32) -> i32 {
    int_of(v, d, 0, 64)
}

impl Settings {
    /// True when magnetic coupling should act: `enabled` and `coupling.enabled` (RESIZE-001).
    pub fn coupling_active(&self) -> bool {
        self.enabled && self.coupling_enabled
    }

    /// True when magnetic attraction should act: `enabled` and `attraction.enabled` (SNAP-001).
    pub fn attraction_active(&self) -> bool {
        self.enabled && self.attraction_enabled
    }

    /// The magnetic attraction tunables.
    pub fn attraction_options(&self) -> AttractionOptions {
        AttractionOptions {
            distance_px: self.attraction_distance_px,
            breakaway_px: self.attraction_breakaway_px,
            max_speed: self.attraction_max_speed,
            screen_edges: self.attraction_screen_edges,
            windows: self.attraction_windows,
            grab_and_move: self.attraction_grab_and_move,
        }
    }

    /// The `settings:` log line (ENG-097).
    #[must_use]
    pub fn log_line(&self) -> String {
        let on = |b: bool| if b { "on" } else { "off" };
        format!(
            "settings: enabled={} magnetic_coupling={} tolerance_px={} magnetic_attraction={} attraction_distance_px={} \
             attraction_breakaway_px={} attraction_max_speed={} attraction_screen_edges={} attraction_windows={} \
             attraction_grab_and_move={} excluded_apps={} warn_elevated_apps={} verbose_logging={}",
            self.enabled,
            on(self.coupling_enabled),
            self.coupling_tolerance_px,
            on(self.attraction_enabled),
            self.attraction_distance_px,
            self.attraction_breakaway_px,
            self.attraction_max_speed,
            on(self.attraction_screen_edges),
            on(self.attraction_windows),
            on(self.attraction_grab_and_move),
            self.excluded_apps.len(),
            on(self.warn_elevated_apps),
            on(self.logging_verbose),
        )
    }

    /// Parses settings text; missing keys take defaults. A leading byte order mark is skipped. Err on invalid JSON
    /// or a root that is not an object.
    pub fn parse(text: &str) -> Result<Settings, String> {
        let v: Value = serde_json::from_str(text.trim_start_matches('\u{feff}')).map_err(|e| e.to_string())?;
        let Some(root) = v.as_object() else { return Err("settings root is not an object".into()) };
        let d = Settings::default();
        let coupling = root.get("coupling").and_then(Value::as_object);
        let attraction = root.get("attraction").and_then(Value::as_object);
        let logging = root.get("logging").and_then(Value::as_object);
        let excluded = root
            .get("excluded_apps")
            .and_then(Value::as_array)
            .map(|a| a.iter().filter_map(Value::as_str).filter(|x| !x.is_empty()).map(str::to_string).collect()) // CFG-012
            .unwrap_or(d.excluded_apps.clone());
        Ok(Settings {
            enabled: bool_of(root.get("enabled"), d.enabled),
            coupling_enabled: bool_of(coupling.and_then(|c| c.get("enabled")), d.coupling_enabled),
            coupling_tolerance_px: px_of(coupling.and_then(|c| c.get("tolerance_px")), d.coupling_tolerance_px),
            attraction_enabled: bool_of(attraction.and_then(|a| a.get("enabled")), d.attraction_enabled),
            attraction_distance_px: px_of(attraction.and_then(|a| a.get("distance_px")), d.attraction_distance_px),
            attraction_breakaway_px: int_of(
                attraction.and_then(|a| a.get("breakaway_px")),
                d.attraction_breakaway_px,
                0,
                128,
            ),
            attraction_max_speed: int_of(
                attraction.and_then(|a| a.get("max_speed")),
                d.attraction_max_speed,
                100,
                5000,
            ),
            attraction_screen_edges: bool_of(attraction.and_then(|a| a.get("screen_edges")), d.attraction_screen_edges),
            attraction_windows: bool_of(attraction.and_then(|a| a.get("windows")), d.attraction_windows),
            attraction_grab_and_move: bool_of(
                attraction.and_then(|a| a.get("grab_and_move")),
                d.attraction_grab_and_move,
            ),
            excluded_apps: excluded,
            logging_verbose: bool_of(logging.and_then(|g| g.get("verbose")), d.logging_verbose),
            warn_elevated_apps: bool_of(
                root.get("warnings").and_then(Value::as_object).and_then(|w| w.get("elevated_apps")),
                d.warn_elevated_apps,
            ),
        })
    }
}

/// Returns the settings document with the top-level `enabled` key set, keeping every other key (known or
/// unknown). Blank text gives a fresh object. Err when the text is not a JSON object, so the caller never
/// overwrites a file it cannot understand. Pure: the host writes the file atomically.
pub fn with_enabled(text: &str, enabled: bool) -> Result<String, String> {
    let text = text.trim_start_matches('\u{feff}');
    let mut v: Value = if text.trim().is_empty() {
        Value::Object(serde_json::Map::new())
    } else {
        serde_json::from_str(text).map_err(|e| e.to_string())?
    };
    let Some(root) = v.as_object_mut() else { return Err("settings root is not an object".into()) };
    root.insert("enabled".into(), Value::Bool(enabled));
    let mut out = serde_json::to_string_pretty(&v).map_err(|e| e.to_string())?;
    out.push('\n');
    Ok(out)
}

/// Reload rule. `read`: Ok(None) = file missing (defaults), Ok(Some(text)), Err = read error.
/// Returns the new settings and an optional warning (previous settings are kept on error).
pub fn apply_reload(prev: &Settings, read: Result<Option<String>, String>) -> (Settings, Option<String>) {
    match read {
        Ok(None) => (Settings::default(), None),
        Ok(Some(text)) => match Settings::parse(&text) {
            Ok(s) => (s, None),
            Err(e) => (prev.clone(), Some(format!("settings.json parse error, keeping previous settings: {e}"))),
        },
        Err(e) => (prev.clone(), Some(format!("settings.json read error, keeping previous settings: {e}"))),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn defaults_for_empty_object() {
        assert_eq!(Settings::parse("{}").unwrap(), Settings::default());
    }

    #[test]
    fn full_file() {
        let s = Settings::parse(
            r#"{"schema":1,"enabled":false,"coupling":{"enabled":false,"tolerance_px":30},
            "attraction":{"enabled":false,"distance_px":5},"excluded_apps":["b.exe"],"x":1}"#,
        )
        .unwrap();
        assert!(!s.enabled && !s.coupling_enabled && !s.attraction_enabled);
        assert_eq!((s.coupling_tolerance_px, s.attraction_distance_px), (30, 5));
        assert_eq!(s.excluded_apps, vec!["b.exe".to_string()]);
    }

    #[test]
    fn logging_verbose() {
        // CFG-019
        assert!(!Settings::parse("{}").unwrap().logging_verbose);
        assert!(Settings::parse(r#"{"logging":{"verbose":true}}"#).unwrap().logging_verbose);
        assert!(!Settings::parse(r#"{"logging":{"verbose":"yes"}}"#).unwrap().logging_verbose);
        assert!(!Settings::parse(r#"{"logging":true}"#).unwrap().logging_verbose);
    }

    #[test]
    fn partial_file_and_clamp() {
        let s = Settings::parse(r#"{"coupling":{"tolerance_px":500},"attraction":{"distance_px":-3}}"#).unwrap();
        assert_eq!(s.coupling_tolerance_px, 64);
        assert_eq!(s.attraction_distance_px, 0);
        assert!(s.enabled && s.coupling_enabled);
    }

    #[test]
    fn attraction_keys_parse_and_clamp() {
        let s = Settings::parse(
            r#"{"attraction":{"breakaway_px":500,"max_speed":10,"screen_edges":false,"windows":false}}"#,
        )
        .unwrap();
        assert_eq!((s.attraction_breakaway_px, s.attraction_max_speed), (128, 100));
        assert!(!s.attraction_screen_edges && !s.attraction_windows);
        let s = Settings::parse(r#"{"attraction":{"breakaway_px":-1,"max_speed":9000.4}}"#).unwrap();
        assert_eq!((s.attraction_breakaway_px, s.attraction_max_speed), (0, 5000));
        let d = Settings::default();
        assert_eq!(
            (d.attraction_breakaway_px, d.attraction_max_speed, d.attraction_screen_edges, d.attraction_windows),
            (24, 600, true, true)
        );
    }

    #[test]
    fn the_elevated_apps_warning_is_on_by_default_and_parses_only_a_boolean() {
        // CFG-027, CFG-010
        assert!(Settings::default().warn_elevated_apps);
        assert!(!Settings::parse(r#"{"warnings":{"elevated_apps":false}}"#).unwrap().warn_elevated_apps);
        assert!(Settings::parse(r#"{"warnings":{"elevated_apps":"no"}}"#).unwrap().warn_elevated_apps);
        assert!(Settings::parse(r#"{"warnings":false}"#).unwrap().warn_elevated_apps);
    }

    #[test]
    fn grab_and_move_is_off_by_default_and_parses_only_a_boolean() {
        // CFG-026, CFG-010
        assert!(!Settings::default().attraction_grab_and_move);
        assert!(!Settings::parse("{}").unwrap().attraction_grab_and_move);
        assert!(Settings::parse(r#"{"attraction":{"grab_and_move":true}}"#).unwrap().attraction_grab_and_move);
        assert!(!Settings::parse(r#"{"attraction":{"grab_and_move":1}}"#).unwrap().attraction_grab_and_move);
    }

    #[test]
    fn activity_needs_the_master_switch_and_the_feature_switch() {
        let s = Settings::default();
        assert!(s.coupling_active() && s.attraction_active());
        let off = Settings { enabled: false, ..Settings::default() };
        assert!(!off.coupling_active() && !off.attraction_active());
        let attraction_off = Settings { attraction_enabled: false, ..Settings::default() };
        assert!(attraction_off.coupling_active() && !attraction_off.attraction_active());
        let coupling_off = Settings { coupling_enabled: false, ..Settings::default() };
        assert!(!coupling_off.coupling_active() && coupling_off.attraction_active());
    }

    #[test]
    fn attraction_options_mirror_the_attraction_keys() {
        let s = Settings {
            attraction_distance_px: 5,
            attraction_breakaway_px: 6,
            attraction_max_speed: 700,
            attraction_screen_edges: false,
            attraction_windows: false,
            attraction_grab_and_move: true,
            ..Settings::default()
        };
        assert_eq!(
            s.attraction_options(),
            AttractionOptions {
                distance_px: 5,
                breakaway_px: 6,
                max_speed: 700,
                screen_edges: false,
                windows: false,
                grab_and_move: true
            }
        );
        assert_eq!(Settings::default().attraction_options(), AttractionOptions::default());
    }

    #[test]
    fn wrong_types_fall_back() {
        let s = Settings::parse(r#"{"enabled":"yes","coupling":5,"excluded_apps":[1,"a.exe",""]}"#).unwrap();
        assert!(s.enabled);
        assert_eq!(s.coupling_tolerance_px, 12);
        assert_eq!(s.excluded_apps, vec!["a.exe".to_string()]);
    }

    #[test]
    fn with_enabled_preserves_unknown_keys() {
        let input = r#"{"schema":1,"enabled":true,"future":{"a":[1,2,{"b":null}]},"coupling":{"enabled":true,"tolerance_px":12,"x":"y"},"zzz":"last"}"#;
        let out = with_enabled(input, false).unwrap();
        let mut expected: Value = serde_json::from_str(input).unwrap();
        expected["enabled"] = Value::Bool(false);
        assert_eq!(serde_json::from_str::<Value>(&out).unwrap(), expected);
        let back = with_enabled(&out, true).unwrap();
        assert_eq!(serde_json::from_str::<Value>(&back).unwrap(), serde_json::from_str::<Value>(input).unwrap());
    }

    #[test]
    fn with_enabled_adds_key_and_rejects_non_objects() {
        let v: Value = serde_json::from_str(&with_enabled(r#"{"keep":1}"#, false).unwrap()).unwrap();
        assert_eq!(v, serde_json::json!({"keep":1,"enabled":false}));
        let v: Value = serde_json::from_str(&with_enabled("  ", false).unwrap()).unwrap();
        assert_eq!(v, serde_json::json!({"enabled":false}));
        assert!(with_enabled("[1]", true).is_err());
        assert!(with_enabled("{ broken", true).is_err());
    }

    #[test]
    fn bad_json_keeps_previous() {
        let prev = Settings { coupling_tolerance_px: 33, ..Settings::default() };
        let (s, w) = apply_reload(&prev, Ok(Some("{ nope".into())));
        assert_eq!(s, prev);
        assert!(w.is_some());
        let (s, w) = apply_reload(&prev, Err("locked".into()));
        assert_eq!(s, prev);
        assert!(w.is_some());
    }

    #[test]
    fn missing_file_is_defaults() {
        let prev = Settings { enabled: false, ..Settings::default() };
        let (s, w) = apply_reload(&prev, Ok(None));
        assert_eq!(s, Settings::default());
        assert!(w.is_none());
    }

    #[test]
    fn with_enabled_keeps_key_order() {
        let out = with_enabled(r#"{"zeta":1,"enabled":true,"alpha":{"y":1,"x":2},"mid":[3,1]}"#, false).unwrap();
        assert_eq!(
            out,
            "{\n  \"zeta\": 1,\n  \"enabled\": false,\n  \"alpha\": {\n    \"y\": 1,\n    \"x\": 2\n  },\n  \"mid\": [\n    3,\n    1\n  ]\n}\n"
        );
    }

    #[test]
    fn with_enabled_appends_a_missing_key_last() {
        let out = with_enabled(r#"{"b":1,"a":2}"#, true).unwrap();
        assert_eq!(out, "{\n  \"b\": 1,\n  \"a\": 2,\n  \"enabled\": true\n}\n");
    }

    #[test]
    fn with_enabled_ignores_a_byte_order_mark() {
        let out = with_enabled("\u{feff}{\"k\":1}", false).unwrap();
        assert!(out.starts_with("{\n  \"k\": 1"));
    }

    #[test]
    fn fractional_pixels_round_to_the_nearest_integer() {
        let s = Settings::parse(r#"{"coupling":{"tolerance_px":12.6},"attraction":{"distance_px":3.2}}"#).unwrap();
        assert_eq!((s.coupling_tolerance_px, s.attraction_distance_px), (13, 3));
        // CFG-024: halves round away from zero.
        let s = Settings::parse(r#"{"coupling":{"tolerance_px":12.5},"attraction":{"max_speed":99.5}}"#).unwrap();
        assert_eq!((s.coupling_tolerance_px, s.attraction_max_speed), (13, 100));
    }

    #[test]
    fn non_object_root_is_an_error() {
        assert!(Settings::parse("[1,2]").is_err());
        assert!(Settings::parse("").is_err());
    }

    #[test]
    fn valid_reload_replaces_settings_without_warning() {
        let (s, w) = apply_reload(&Settings::default(), Ok(Some(r#"{"enabled":false}"#.into())));
        assert!(!s.enabled);
        assert!(w.is_none());
    }

    #[test]
    fn read_error_warns_and_keeps_previous() {
        let prev = Settings { attraction_distance_px: 7, ..Settings::default() };
        let (s, w) = apply_reload(&prev, Err("locked".into()));
        assert_eq!(s, prev);
        assert!(w.unwrap().contains("read error"));
    }

    #[test]
    fn parse_skips_a_byte_order_mark() {
        let s = Settings::parse("\u{feff}{\"enabled\":false}").unwrap();
        assert!(!s.enabled);
    }

    #[test]
    fn the_log_line_lists_every_setting() {
        let s = Settings { excluded_apps: vec!["a.exe".into()], ..Settings::default() };
        assert_eq!(
            s.log_line(),
            "settings: enabled=true magnetic_coupling=on tolerance_px=12 magnetic_attraction=on attraction_distance_px=16 \
             attraction_breakaway_px=24 attraction_max_speed=600 attraction_screen_edges=on attraction_windows=on \
             attraction_grab_and_move=off excluded_apps=1 warn_elevated_apps=on verbose_logging=off"
        );
    }
}
