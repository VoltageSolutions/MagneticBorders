# Contract

The two engines and the settings app share two interfaces: the file `settings.json` and the named pipe `\\.\pipe\MagneticBorders-<user SID>-<session id>`. Both engines implement the same contract, so one settings app drives whichever engine runs. Changing either interface means changing both engines, the settings app, and this page.

## Paths

| Item | Path |
|---|---|
| Data directory | `%LOCALAPPDATA%\MagneticBorders\` |
| Settings | `<data>\settings.json` |
| Logs | `<data>\logs\<engine>.log` |

## settings.json

```json
{
  "schema": 1,
  "enabled": true,
  "coupling": { "enabled": true, "tolerance_px": 12 },
  "attraction": {
    "enabled": true,
    "distance_px": 16,
    "breakaway_px": 24,
    "max_speed": 600,
    "screen_edges": true,
    "windows": true,
    "grab_and_move": false
  },
  "ui": { "flyout_backdrop": "translucent" },
  "excluded_apps": [],
  "logging": { "verbose": false },
  "warnings": { "elevated_apps": true }
}
```

### Schema and defaults

| ID | Rule |
|---|---|
| CFG-001 | The file must be a UTF-8 JSON object with `"schema": 1`, in strict JSON: every reader treats a file with comments or trailing commas as unreadable. A file without `schema`, or with a lower value, is read as schema 1. A file with a higher `schema` comes from a newer version: readers use the keys they know, and the settings app keeps the higher value when it saves (UI-064). |
| CFG-002 | `enabled` must be a boolean, default `true`. It is the saved master switch. |
| CFG-003 | `coupling.enabled` must be a boolean, default `true`. |
| CFG-004 | `coupling.tolerance_px` must be an integer from 0 to 64, default 12. 0 means edges must touch exactly. |
| CFG-005 | `attraction.enabled` must be a boolean, default `true`. |
| CFG-006 | `attraction.distance_px` must be an integer from 0 to 64, default 16. It is the pull-in distance of Magnetic attraction. 0 means windows stop at edges instead of snapping onto them (SNAP-045). |
| CFG-007 | `excluded_apps` must be an array of executable names, default empty (no apps are excluded by default). |
| CFG-008 | Retired. |
| CFG-009 | Retired. |
| CFG-010 | A key that is missing or has the wrong type must fall back to its default. |
| CFG-011 | A number outside its range must be clamped into range. |
| CFG-012 | A blank string in `excluded_apps` must be ignored. |
| CFG-013 | A missing file must mean all defaults. |
| CFG-014 | `ui.flyout_backdrop` must be the string `translucent` or `solid`, default `translucent`. It sets the flyout background. Engines must ignore it. |
| CFG-015 | `attraction.breakaway_px` must be an integer from 0 to 128, default 24. |
| CFG-016 | `attraction.max_speed` must be an integer from 100 to 5000, default 600, in effective pixels per second. |
| CFG-017 | `attraction.screen_edges` must be a boolean, default `true`. |
| CFG-018 | `attraction.windows` must be a boolean, default `true`. |
| CFG-019 | `logging.verbose` must be a boolean, default `false`. It turns verbose logging on in the engine (see [engine](engine.md), ENG-008). The settings app's **Detailed logging** toggle writes it (UI-031). |

### Reading and writing

| ID | Rule |
|---|---|
| CFG-020 | A text that is not a JSON object must be treated as a parse error: the engine keeps its previous settings and logs a warning. |
| CFG-021 | The settings app must preserve unknown keys when it saves, including unknown keys inside `coupling`, `attraction`, `ui`, `logging`, and `warnings`. |
| CFG-022 | Every writer must write atomically: a temp file in the same directory, then a replace. |
| CFG-023 | Parsing must be a pure function with no file or OS access, so it can be unit-tested. |
| CFG-024 | A fractional number for an integer key must be rounded to the nearest integer, halves away from zero (12.5 becomes 13), before CFG-011 clamps it. Every reader and the settings app round the same way. |
| CFG-025 | `attraction.custom` is an object with `distance_px`, `breakaway_px`, and `max_speed`, the custom Fine-tune values the settings app remembers (UI-068). Only the settings app reads it; the engines must ignore it. An object without all three numbers counts as missing. |
| CFG-026 | `attraction.grab_and_move` must be a boolean, default `false`. When true, Magnetic attraction also puts windows dropped by PowerToys Grab And Move on a line (SNAP-100 to SNAP-104). The settings app's **Work with Grab And Move** toggle writes it (UI-037). |
| CFG-027 | `warnings.elevated_apps` must be a boolean, default `true`. When true, the engine shows a notice the first time in a run that it cannot move a window of an app running as administrator (ENG-110 to ENG-116). The settings app's **Warn about apps running as administrator** toggle writes it (UI-071). |

### Watching and applying

| ID | Rule |
|---|---|
| CFG-030 | Each engine must watch the data directory for changes on a background thread that only posts a message to the UI thread. When the folder cannot be watched, the engine logs one warning and tries again every 5 seconds; once watching, it reloads settings once for changes it missed. |
| CFG-031 | Changes must be debounced by 100 ms before the file is re-read. |
| CFG-032 | `enabled`, `coupling.enabled`, `coupling.tolerance_px`, and `excluded_apps` must apply on the next drag without a restart. |
| CFG-033 | Magnetic coupling must act only when `enabled` and `coupling.enabled` are both true. |
| CFG-034 | Retired. |

## Named pipe

The engine is the server and the settings app is the client. The pipe name is `\\.\pipe\MagneticBorders-<user SID>-<session id>`, for example `\\.\pipe\MagneticBorders-S-1-5-21-1111111111-2222222222-3333333333-1001-1`: one pipe per user and session, like the engine's single-instance lock. The installer's helper and the benchmark use the same name.

| ID | Rule |
|---|---|
| PIPE-001 | The protocol must be UTF-8, one JSON object per line, one response line per request line. The server must answer every line on a connection until the client closes it. |
| PIPE-002 | The pipe must be owned by the current user and open to the current user only: an explicit owner and a DACL that allows only the user's SID. The owner is set explicitly so it stays the user when the engine runs elevated. When the engine cannot build that descriptor, it warns once and creates no pipe. The settings app must talk only to a pipe whose owner is its own user's SID, checked after it connects, so it reaches the engine when either side runs elevated. |
| PIPE-003 | The server must run on a background thread. Anything that touches engine state must be posted to the UI thread, and the reply must wait up to 500 ms for it. When the UI thread does not answer in time, the reply is `{"ok":false,"error":"timeout"}`; Rust also answers `busy` or `engine busy` when it cannot post or handle the request. A client must treat any `ok:false` as a failure. |
| PIPE-004 | Request handling must be a pure function from a request line and state to a response line and an action, so tests need no Win32. |
| PIPE-005 | Every response must be a JSON object with an `ok` boolean. |

### Commands

| ID | Request | Response and effect |
|---|---|---|
| PIPE-010 | `{"cmd":"status"}` | `{"ok":true,"engine":"cpp","version":"<version>","pid":1234,"enabled":true,"coupling":{"enabled":true,"tolerance_px":12},"drags":17,"coupled_drags":9,"uptime_s":360}`. `engine` is `cpp` or `rust`, and `version` is the engine's version. The status reports coupling only; attraction is not part of it. |
| PIPE-011 | Retired | There is no pause command. |
| PIPE-012 | Retired | There is no resume command. |
| PIPE-013 | `{"cmd":"reload"}` | `{"ok":true}`. The engine re-reads `settings.json` now. |
| PIPE-014 | `{"cmd":"quit"}` | `{"ok":true}`. The engine exits cleanly as soon as the reply is written and flushed, without a fixed wait. |
| PIPE-015 | Any other command, including the retired `pause` and `resume`, or a line that is not valid JSON | `{"ok":false,"error":"unknown command"}`. |

`enabled` is the saved master switch. There is no runtime override.
