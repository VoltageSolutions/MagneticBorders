# Background app

Each build is a background Windows app with a notification area icon, a context menu, a single-instance guard, and a log file. Both behave the same. `--console` adds a console that mirrors the log.

## Process

| ID | Rule |
|---|---|
| ENG-001 | The engine must use the Windows subsystem, so no console window opens by default. |
| ENG-002 | `--console` must allocate a console and mirror the log to it. |
| ENG-003 | `--verbose` must turn verbose logging on for that run, whatever `logging.verbose` says. It must not change `settings.json`. |
| ENG-004 | The engine must always write the log file, with or without `--console`. |
| ENG-005 | At startup the engine must check `SPI_GETDRAGFULLWINDOWS` and log a warning if it is off. |
| ENG-006 | The engine must log its build name, version, and pid at startup. |
| ENG-007 | An unhandled startup error must show an error message box titled `Magnetic Borders - fatal error` and exit with code 2. |
| ENG-008 | Verbose logging is on while `--verbose` was given or `logging.verbose` is `true` ([contract](contract.md)). A change to `logging.verbose` must take effect when the engine applies the new settings, without a restart. |
| ENG-009 | When verbose logging turns on or off, the engine must write `verbose logging on (--verbose)`, `verbose logging on (logging.verbose)`, or `verbose logging off (logging.verbose)`. Starting with verbose logging off writes no line. |

## Single instance

| ID | Rule |
|---|---|
| ENG-010 | The engine must hold the named mutex `Local\MagneticBorders.Instance`. Both engines use the same name. |
| ENG-011 | A second launch of any build must show a message box "Magnetic Borders is already running." and exit with code 1. The text must not name the build. |

## Notification area icon

| ID | Rule |
|---|---|
| ENG-020 | The engine must show a notification area icon with `Shell_NotifyIcon` and `NOTIFYICON_VERSION_4`, using the embedded icon. The icon must set `NIF_SHOWTIP`, because version 4 icons show no tooltip without it. |
| ENG-021 | The tooltip must be `Magnetic Borders`, followed by ` – disabled` (with an en dash) while `enabled` is false. |
| ENG-022 | The engine must re-add the icon when `TaskbarCreated` arrives. |
| ENG-023 | A left click must launch the settings app with `--flyout`. If the settings app is not found, it must open the context menu. |
| ENG-024 | A right click must open the context menu. |
| ENG-025 | The notification area icon and the posted messages must belong to a hidden message window on the UI thread. |

## Context menu

| ID | Rule |
|---|---|
| ENG-030 | The first item must be a disabled header `Magnetic Borders <version>`. |
| ENG-031 | The second item must be a checkbox named `Enabled`. It must be checked while `enabled` is true, and choosing it must flip the saved `enabled` key. |
| ENG-032 | The third item must be `Settings…` (with a single ellipsis character) and must launch the settings app with no arguments. |
| ENG-033 | A separator must come before `Exit`, the last item, which ends the engine cleanly. |

## Finding the settings app

| ID | Rule |
|---|---|
| ENG-040 | The engine must look first for `MagneticBorders.Settings.exe` next to its own exe. |
| ENG-041 | The engine must look next in `settings\` (the release and tester layout), then in `..\settings\` and `..\..\settings\<arch>\` (the local build layouts), relative to its folder. |
| ENG-042 | If both fail, the engine must give up without an error dialog. |

## Logs and counters

| ID | Rule |
|---|---|
| ENG-050 | The log file must be `%LOCALAPPDATA%\MagneticBorders\logs\<engine>.log`, where `<engine>` is `cpp` or `rust`. |
| ENG-051 | The engine must truncate the log file at startup if it is larger than 1 MB. |
| ENG-052 | The engine must count `drags` (resize drags seen) and `coupled_drags` (drags that built a seam). |
| ENG-053 | The version must come from one source per build system (see [CONTRIBUTING.md](https://github.com/VoltageSolutions/MagneticBorders/blob/main/CONTRIBUTING.md#versioning)). |
| ENG-054 | While running, a log file that grows past 8 MB must be renamed to `<engine>.log.1`, replacing an older one, and a new `<engine>.log` started. |

## Start at login

| ID | Rule |
|---|---|
| ENG-060 | Retired. |
| ENG-061 | Retired. |
| ENG-062 | Retired. |

## Enabled switch

| ID | Rule |
|---|---|
| ENG-070 | There must be no pause state. The saved `enabled` key is the only on/off switch. |
| ENG-071 | The notification area menu checkbox, the flyout toggle, and the settings window toggle must all write `enabled` to `settings.json`. |

## Apps running as administrator

Windows does not let a program without administrator rights move the windows of an app that runs as administrator (elevated). Like FancyZones, the engine tells the user once per run when that gets in the way.

| ID | Rule |
|---|---|
| ENG-110 | At the start of a drag the engine handles (not one it ignores), the engine must check the dragged window and, for a resize, every window on its seams. When one of them belongs to an elevated process and the engine itself is not elevated, it shows the notice (ENG-114). |
| ENG-111 | The engine must check at most once per run: after the first elevated window it finds, it checks no more, whether or not the notice showed. |
| ENG-112 | The engine must not check while `warnings.elevated_apps` is false (CFG-027). |
| ENG-113 | The engine must not show the notice within 30 days of the time in the default `REG_QWORD` value of `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\{69557e3a-943d-47b2-862f-fd9a57010d88}`, in seconds since 1970. The settings app writes it when the user chooses **Don't show again** (UI-072). |
| ENG-114 | To show the notice, the engine must start the settings app, found as in ENG-040 to ENG-042, with `--elevated-notice`. |
| ENG-115 | The engine must log `elevated window id=<n> notice shown`, `elevated window id=<n> notice dismissed` (ENG-113), or `elevated window id=<n> notice not shown: settings app not found`. |
| ENG-116 | A process is elevated when its token's `TokenElevation` says so. A window whose process or token cannot be read counts as not elevated. |

## Diagnostics

Verbose logging records how each move batch is applied and what the system looks like, so a report of flicker or a refused size can be traced to a cause. While verbose logging is off (ENG-008), the engine writes none of these lines and makes none of the extra reads they need.

| ID | Rule |
|---|---|
| ENG-080 | When verbose logging turns on, the engine must write one `diag: system` line and one `diag: monitor` line per monitor. At startup these come after the startup line and before the first drag. |
| ENG-081 | With verbose logging on, every move batch must write one `move: batch` line, then one `move: hwnd` line per window in the batch. |
| ENG-082 | With verbose logging on, a window left out of a batch must write a `move: skipped` line. |
| ENG-083 | With verbose logging on, a failed deferred batch must write a `move: deferred batch failed` line with the Win32 error number, and every `SetWindowPos` failure in the fallback or for a slow window must write a `move: SetWindowPos failed` line. |
| ENG-084 | While verbose logging is off, the mover must not build any of these lines. It reads window rectangles and measures batch time only to find slow windows (RESIZE-048, RESIZE-049). |
| ENG-085 | Both engines must write the same text after the log prefix. The prefix (time stamp and level) may differ. |
| ENG-086 | With verbose logging on, taking the snapshot at the start of a drag must write one `diag: window` line per candidate window, the dragged window included when it is eligible. |
| ENG-087 | With verbose logging on, the end of a move (not a resize) must write one `diag: move result` line after the `move end` line. |
| ENG-088 | With verbose logging on, each mouse movement that the pointer hook changes must write `diag: pointer hold proposed=x,y cursor=x,y window=l,t,r,b`: the position Windows proposed, the cursor position the engine set, and the window frame that position gives. Movements let through unchanged write nothing. |
| ENG-089 | With verbose logging on, a mouse button release seen by the pointer hook during a move must write `diag: pointer release cursor=x,y expected=x,y`: the position of the release event and the last cursor position the engine set or let through. |
| ENG-090 | With verbose logging on, a grip learned from a location change (SNAP-077) must write `diag: pointer grip before=x,y after=x,y`: the cursor's offset from the window's top-left corner before and after. A grip that stays the same writes nothing. |
| ENG-091 | With verbose logging on, a held axis that landed off its target (SNAP-078) must write `diag: pointer settle cursor=x,y window=l,t,r,b`: the cursor position MB sets and the window position it puts the window at. |
| ENG-092 | Every resize line must start with `[<build> +<ms>ms] `, where `<build>` is the engine id, `cpp` or `rust` (the `engine` field of PIPE-010), and `<ms>` counts from the start of the drag. |
| ENG-093 | A resize that builds a seam or attracts an edge must write `resize start id=<id>`, then ` <edge>=[<ids>]` per seam with the member ids separated by commas, then ` attract=<edges>` with the attracted edges separated by commas when there are any (SNAP-090). |
| ENG-094 | With verbose logging on, every throttled batch of a resize must write `apply`, then ` <edge>=<pos> clamp=<pos> members=<count>` per seam. |
| ENG-095 | When Settle fires during a resize, the engine must write `settled +<ms>`, then ` <edge>=<pos> clamp=<pos> gap=<px>` per seam, then ` id<id> req=<w>x<h> got=<w>x<h>` per member whose size differs from the request, in id order. |
| ENG-096 | The end of a resize must write `resize end id=<id> ok`, or `resize end id=<id> snapped-back` when the dragged edge was moved to the clamp. A resize that held the cursor adds `snaps=<n>`, then `lag` when the window did not follow the cursor (SNAP-081) and `dropped` when it was put on a line at the end (SNAP-082). When Verify fires, the engine must write `end +<ms> ok`, or `end +<ms> fixed` followed by the ENG-095 member details and ` dragged <edge>=<pos> want=<pos>` per seam whose dragged edge is off the clamp. When the resize attracted an edge, ` snaps=<n>` follows `ok` or `snapped-back`. A resize without a seam writes only the `resize end` line. |
| ENG-097 | Loading settings at startup, and every change on reload, must write `settings: enabled=<true or false> magnetic_coupling=<on or off> tolerance_px=<n> magnetic_attraction=<on or off> attraction_distance_px=<n> attraction_breakaway_px=<n> attraction_max_speed=<n> attraction_screen_edges=<on or off> attraction_windows=<on or off> attraction_grab_and_move=<on or off> excluded_apps=<count> warn_elevated_apps=<on or off> verbose_logging=<on or off>`. |
| ENG-098 | With verbose logging on, a slow window moved on its own must write a `move: posted` line, and a slow window that keeps a request while its last move is in flight must write a `move: waiting` line. |
| ENG-099 | The Verify pass after a resize (RESIZE-046, RESIZE-047) must write `end +<ms> ok`, or `end +<ms> fixed` with the members it moved back when a member or the dragged edge had moved. |

### Capture a log

1. Open `%LOCALAPPDATA%\MagneticBorders\settings.json` in a text editor and add `"logging": { "verbose": true }` to the top-level object. Save the file. The running engine turns verbose logging on within a moment and writes `verbose logging on (logging.verbose)`.
1. Reproduce the problem with a short drag.
1. Attach `%LOCALAPPDATA%\MagneticBorders\logs\<engine>.log`, and `<engine>.log.1` when it exists. The settings app writes `settings.log` in the same folder (see [settings app](settings-app.md#diagnostics)).
1. Set `"verbose"` back to `false`, or remove the `logging` key.

To capture one run instead, exit Magnetic Borders from its notification area menu and start the engine from a terminal with `--verbose`. Add `--console` to watch the lines live. The flag does not change `settings.json`.

| Engine | Command |
|---|---|
| C++ | `MagneticBorders.Cpp.exe --verbose` (`-v` also works) |
| Rust | `magnetic-borders-rs.exe --verbose` (`-v` also works) |

A drag writes many lines. The engine trims the file at startup when it is over 1 MB and rolls it over to `<engine>.log.1` while running when it passes 8 MB (ENG-051, ENG-054). Capture one problem at a time.

### Start-up lines

```text
diag: system os_build=22631.3880 dpi_awareness=per-monitor-v2 dwm_composition=on monitors=2
diag: monitor 0 rect=0,0,1920,1200 work=0,0,1920,1160 dpi=144x144 primary=yes
```

| Field | Meaning |
|---|---|
| `os_build` | `CurrentBuildNumber` and `UBR` from the registry, or `unknown`. |
| `dpi_awareness` | DPI awareness of the engine thread: `unaware`, `system`, `per-monitor`, `per-monitor-v2` or `unknown`. Anything but `per-monitor-v2` means Windows scales or virtualizes coordinates, which breaks pixel-exact seams. |
| `dwm_composition` | `on` when desktop composition is enabled. |
| `rect`, `work` | Monitor and work area in virtual-screen pixels, as `left,top,right,bottom`. |
| `dpi` | Effective DPI of the monitor, as `x` by `y`. 96 is 100 percent. |

### Move lines

```text
move: batch windows=2 mode=deferred flags=0x0214 elapsed_us=812 mismatches=1
move: hwnd=0x1a2b requested=0,0,960,1000 actual=0,0,960,1000
move: hwnd=0x3c4d requested=960,0,1920,1000 actual=960,0,1940,1000 delta=0,0,20,0 window_delta=0,0,20,0
```

| Line | Meaning |
|---|---|
| `move: batch` | One applied batch. `mode` is `deferred` (one `BeginDeferWindowPos` and `EndDeferWindowPos` batch) or `individual` (the deferred batch failed and each window got its own `SetWindowPos`). `flags` are the `SetWindowPos` flags (`0x0214` is `SWP_NOACTIVATE`, `SWP_NOZORDER` and `SWP_NOOWNERZORDER`). `elapsed_us` is the time to apply the batch in microseconds, without the read back. `mismatches` counts windows whose read back frame differs from the request. |
| `move: hwnd` | One window after the batch. `requested` is the visual frame the engine asked for and `actual` is the visual frame read back right after (`DWMWA_EXTENDED_FRAME_BOUNDS`), or `unavailable`. `delta` (actual minus requested) appears only when they differ, and `window_delta` (`GetWindowRect` minus the requested window rectangle) only when that differs. A `delta` means the app refused or corrected the size, for example at its minimum size or by snapping to a size step. |
| `move: skipped` | A window left out of the batch. `reason` is `no-offsets` (never inventoried, so the window rectangle is unknown), `banned` (an earlier move failed, for example an elevated window) or `hung`. |
| `move: deferred batch failed` | A call of the deferred batch failed. `step` is `begin`, `defer` (with the `hwnd` that failed) or `end`, and `error` is the Win32 error number. The engine then moves each window with `SetWindowPos`. |
| `move: SetWindowPos failed` | A fallback move or a move of a slow window failed. The window is excluded until the engine restarts. Error 5 is access denied. |
| `move: posted` | A slow window moved on its own with `SWP_ASYNCWINDOWPOS` (RESIZE-048). `requested` is the visual frame the engine asked for. It is not read back. |
| `move: waiting` | A slow window whose last move is still in flight. `requested` is the newest request, which it keeps until the move lands or a final apply sends it (RESIZE-049). |

### Snap lines

```text
diag: window id=1052040 frame=1000,100,1900,890 rect=1000,100,1900,890 border=0,0,0,0 dpi=120 class=CASCADIA_HOSTING_WINDOW_CLASS exe=WindowsTerminal.exe dragged=no
diag: window id=395786 frame=100,100,990,890 rect=90,100,1000,900 border=-10,0,10,10 dpi=120 class=Notepad exe=notepad.exe dragged=yes
diag: move result id=395786 frame=1000,100,1890,890 rect=990,100,1900,900 held=1000,100,1890,890
```

| Line | Meaning |
|---|---|
| `diag: window` | One candidate window when a drag starts: every eligible window on the monitor of the dragged window, with `dragged=yes` for the dragged window. Windows that only appear in the covering stack are not written. |
| `diag: move result` | The dragged window when a move ends, after the `move end` line. `held` is the position Magnetic attraction held at the end, or `none` when no axis was held. A resize writes no such line. |

| Field | Meaning |
|---|---|
| `id` | Window handle as a decimal number, the same value as `id=` in the `move start` and `move end` lines. |
| `frame` | Visual frame (`DWMWA_EXTENDED_FRAME_BOUNDS`) as `left,top,right,bottom`, or `unavailable`. The engine aligns edges on this rectangle. |
| `rect` | `GetWindowRect` as `left,top,right,bottom`, or `unavailable`. |
| `border` | `rect` minus `frame` per side. A normal window has an invisible resize border, so the left and top values are negative and the right and bottom values are positive (about 10 px each at 120 DPI). `0,0,0,0` on a window that has such a border means the frame bounds include the border, so aligned edges leave a visible gap of that size. |
| `dpi` | `GetDpiForWindow` of the window. |
| `class` | Window class name, or `unknown`. |
| `exe` | File name of the process executable, or `unknown`. |
| `dragged` | `yes` for the dragged window, otherwise `no`. |

`diag: move result` compares `frame` with `held`. A `frame` that differs from `held` after a `move end` line shows that the window did not end where attraction held it.

### Resize lines

```text
[cpp +0ms] resize start id=395786 right=[1052040,264412]
[cpp +4ms] apply right=1210 clamp=1210 members=2
[cpp +612ms] settled +612 right=1402 clamp=1372 gap=30 id264412 req=490x1000 got=520x1000
[cpp +655ms] resize end id=395786 snapped-back
[cpp +716ms] end +716 ok
```

| Line | Meaning |
|---|---|
| `resize start` | The seams of the drag (ENG-093). A corner drag has one seam per grabbed edge. A grabbed edge without a seam is not listed. |
| `apply` | One batch while dragging (ENG-094). `clamp` differs from the edge position when a member's minimum stops the seam. |
| `settled` | The mouse stood still for 150 ms (ENG-095). `gap` is how far the dragged edge is past the clamp. The `id` details name members whose app refused the requested size. |
| `resize end` | `snapped-back` means the dragged edge was put on the clamp (ENG-096). |
| `end` | The Verify pass. `fixed` means a member or the dragged edge had moved and one more batch put them back. |

### Reading the lines

- Flicker while dragging often shows as `mismatches` above 0 in consecutive batches for the same window: the window corrects its own size after each move, and the neighbor repaints twice.
- `mode=individual` means the windows repaint one by one instead of together.
- A large `elapsed_us` (several milliseconds) means a window is slow to process the move. Windows blocks the engine in `SetWindowPos` until the window handles its size messages.
- A `dpi_awareness` other than `per-monitor-v2`, or monitors with different `dpi` values, can explain offsets of a pixel or more between `requested` and `actual`.
- A `border` of `0,0,0,0` next to a gap in the layout points at a window whose frame bounds are its outer window rectangle. Look at its `class` and `exe`.
