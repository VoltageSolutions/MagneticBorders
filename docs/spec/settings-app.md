# Settings app

`MagneticBorders.Settings.exe` is one WinUI 3 app with two surfaces: a small flyout and a full settings window. It reads and writes `settings.json` and talks to the running engine over the pipe. It holds all UI, so the engines stay headless.

## Platform

| ID | Rule |
|---|---|
| UI-001 | The app must be .NET 10 with the Windows App SDK, unpackaged (`WindowsPackageType=None`), and self-contained, built for x64 and ARM64. |
| UI-002 | The app must use MVVM with CommunityToolkit.Mvvm and the SettingsCard and SettingsExpander controls from the Windows Community Toolkit. |
| UI-003 | The app must follow the system light or dark theme. The settings window must use a Mica backdrop. The flyout must use a translucent backdrop or a solid one, as `ui.flyout_backdrop` says (CFG-014). |
| UI-004 | The settings model, JSON load and save, the pipe client, and the view models must live in a library with no WinUI references, so they can be unit-tested. |
| UI-005 | The app must be a single instance. A second launch must forward its arguments (`--flyout` or none) to the running instance and exit. |
| UI-006 | The app icon must be the shared `icon.ico`. |
| UI-007 | Every control a keyboard can reach must have an accessible name: its own visible text, the header of the settings card it sits in, or an `AutomationProperties.Name` from `Strings/en-US/Resources.resw` through `x:Uid` (L10N-002). Decorative images must be hidden from screen readers (`AutomationProperties.AccessibilityView` set to `Raw`). Controls the Application tests use must also have an `AutomationProperties.AutomationId`, which is not user-facing and is never translated. |

## Flyout (`--flyout`)

A small borderless window of about 360 by 340 effective pixels.

| ID | Rule |
|---|---|
| UI-010 | The flyout must be anchored at the bottom right of the work area of the monitor under the cursor, above the taskbar. |
| UI-011 | The flyout must have rounded corners, a thin neutral grey border for the light or dark theme that never takes the accent color, and close when it loses focus. |
| UI-012 | The header must show the icon, "Magnetic Borders", and a status line such as "Running · 9 coupled drags", or "Not running". |
| UI-013 | The **Enabled** toggle must save `enabled`. |
| UI-014 | Retired. There is no pause button. |
| UI-015 | The **Magnetic coupling** toggle must save `coupling.enabled`. A second line of smaller, secondary text under the label must read "Resizes neighboring windows that share a border." |
| UI-016 | The **Magnetic attraction** toggle must save `attraction.enabled`. A second line of smaller, secondary text under the label must read "Snaps a moving window to a nearby window." Both description lines dim with their label when Enabled is off. |
| UI-017 | The **Open settings** button must open the full window and close the flyout. |

## Full window (no arguments)

One scrolling page in the style of Windows 11 Settings, with these groups in order.

| ID | Rule |
|---|---|
| UI-020 | **General** must have an Enabled toggle and a Start at login toggle. A **Flyout** group must have a **Flyout background** choice of Translucent or Solid that saves `ui.flyout_backdrop`. |
| UI-021 | **General** must have a **Magnetic Borders** status expander showing the version and drag counts, with **Refresh** and **Quit Magnetic Borders** buttons. The Start at login description must read "Start Magnetic Borders when you sign in. Available when Magnetic Borders is installed." |
| UI-022 | **Magnetic coupling** must have a toggle and a **Detection zone** slider from 0 to 64 px with a value label. |
| UI-023 | The Magnetic coupling slider's helper text must read "How far apart two borders can be and still couple. 0 means they must touch." |
| UI-024 | **Magnetic attraction** must have a toggle, then the **Snap to screen edges** and **Snap to other windows** toggles (UI-032 and UI-033), the **Style** drop-down (UI-067), a collapsed **Fine-tune** section (UI-034 to UI-036) with a **Restore defaults** card (UI-069), and the **Work with Grab And Move** toggle (UI-037). Each setting must carry a one-line description. The other controls must be disabled while the toggle is off. |
| UI-025 | **Excluded apps** must list executable names, each with a **Remove** button, and a text box with an **Add** button. |
| UI-026 | **About** must show the icon, the version, and a link to the documentation. |
| UI-027 | Every change must save immediately, debounced by 300 ms. |
| UI-028 | While a window is open, the app must ask Magnetic Borders for its status every 2 seconds over the pipe, and re-read `settings.json` when its write time changed. The app exits when its last window closes, so nothing polls while no window is open. |
| UI-029 | **Quit Magnetic Borders** must send `quit`, then read the status every 100 ms until the engine stops answering or 2 seconds pass. |
| UI-030 | When Magnetic Borders is not running, the status area must say "Not running" and the buttons that need it must be disabled. |
| UI-031 | A **Troubleshooting** group after **Excluded apps** must have a **Detailed logging** toggle that saves `logging.verbose` (CFG-019), the **Warn about apps running as administrator** toggle (UI-071), and a **Log files** card with an **Open folder** button that opens `%LOCALAPPDATA%\MagneticBorders\logs` in File Explorer, creating the folder when it does not exist. None of them depends on Enabled. |
| UI-032 | The **Snap to screen edges** toggle must save `attraction.screen_edges`. |
| UI-033 | The **Snap to other windows** toggle must save `attraction.windows`. |
| UI-034 | **Fine-tune** must start collapsed. Its **Pull-in distance** slider runs from 0 to 64 px and saves `attraction.distance_px`, labelled Stop at the low end and Snap at the high end. |
| UI-035 | The **Breakaway distance** slider in **Fine-tune** must run from 0 to 128 px and save `attraction.breakaway_px`. |
| UI-036 | The **Snapping speed** slider in **Fine-tune** must run from 100 to 5000 px per second and save `attraction.max_speed`, labelled Slow at the low end and Fast at the high end. |
| UI-037 | The **Work with Grab And Move** toggle must save `attraction.grab_and_move` (CFG-026). It is off by default. |

## Rules for all surfaces

| ID | Rule |
|---|---|
| UI-040 | The app must never read or register a modifier key or hotkey. |
| UI-041 | The app must never write a setting the schema does not define, and must keep unknown keys. |
| UI-042 | The app must work with each of the two builds without knowing which is running. It must not show the build name or the word "engine" anywhere. |

## Settings file

The app classifies `settings.json` each time it reads it: missing, readable, unreadable (it cannot be opened, is not valid JSON, or is not a JSON object), or newer (a readable file whose `schema` is greater than 1).

| ID | Rule |
|---|---|
| UI-060 | The app must never write over an unreadable file. While the file is unreadable, every control that changes a setting must be disabled, and a change that was still waiting to be saved when the file became unreadable must be dropped. |
| UI-061 | While the file is unreadable, the full window must show an error banner at the top of the page that says the file cannot be read, with the reason, and offers **Open file** and **Reset to defaults**. **Open file** must open `settings.json` in the app Windows uses for `.json` files, or in Notepad when that fails. |
| UI-062 | **Reset to defaults** must rename the unreadable file to `settings.json.bak`, replacing an older one, then save the defaults. |
| UI-063 | While the file is unreadable, the app must re-read it on every poll (UI-028). Once it reads cleanly, the app must load it, enable the controls, and remove the banner. |
| UI-064 | A newer file must be read for the keys this version knows. Saving must keep its `schema` value and every other key. The full window must show an informational banner that the file comes from a newer version of Magnetic Borders. |
| UI-065 | A save that fails must not end the app. The change must stay pending, the full window must show a warning banner with the reason, and the app must try again on every poll until a save succeeds, which removes the banner. |
| UI-066 | While the file is unreadable or a save has failed, the flyout must show one line under its toggles that says settings cannot be saved and points to the settings window. |
| UI-067 | The **Style** drop-down must offer **Snap (Recommended)** (pull-in 16 px, breakaway 24 px, speed 600 px per second), **Stop at edges** (pull-in 0 px, breakaway 40 px, speed 600 px per second), and **Custom**. Choosing a preset must set all three **Fine-tune** values at once and save like any other change (UI-027). The drop-down must show the preset the three values match, or **Custom** when they match none. The style is not saved; it follows from the values. |
| UI-068 | The app must remember the last **Fine-tune** values that matched no preset, in `attraction.custom`, so choosing a preset never loses them. Choosing **Custom** must restore them and open **Fine-tune**. With nothing remembered, choosing **Custom** must keep the current values, show **Custom**, and open **Fine-tune**. |
| UI-069 | **Restore defaults** in Magnetic attraction must set the Snap style and both target toggles on. It must leave the Magnetic attraction toggle, the **Work with Grab And Move** toggle, and the remembered custom values as they are. |

## Start at login

| ID | Rule |
|---|---|
| UI-070 | The **Start at login** toggle must show whether the startup entry `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MagneticBorders` exists, whatever path it holds. Turning it on must write the quoted path of `MagneticBorders.exe` in the folder above the settings app's folder, and turning it off must delete the value, both at once. The toggle must be disabled when that exe does not exist. A write that Windows refuses must show a warning banner with the reason, and the toggle must show the entry as it is. The app must re-read the entry on every poll (UI-028). The toggle must stay enabled while the file is unreadable (UI-060), and **Reset to defaults** must leave the entry as it is. |

## Apps running as administrator

| ID | Rule |
|---|---|
| UI-071 | The **Warn about apps running as administrator** toggle must save `warnings.elevated_apps` (CFG-027). It is on by default. |
| UI-072 | `MagneticBorders.Settings.exe --elevated-notice` must show a Windows notification under the app's name and icon, saying that an app running as administrator is open and that Magnetic Borders cannot move or resize its windows, with a **Learn more** button that opens the [Elevated administrative applications](../troubleshooting.md#elevated-administrative-applications) section of the docs site in the browser and a **Don't show again** button. It must then exit, without single-instance redirection and without opening a window. **Don't show again** must start the app, which writes the current time to the key in ENG-113 and exits. The notification's text comes from the resource file. |

## Smoke test

| ID | Rule |
|---|---|
| UI-043 | `MagneticBorders.Settings.exe --smoke [folder]` must open the settings window and then the flyout, let each load, and exit with code 0, without single-instance redirection. It must start from a settings file that lists one excluded app, and add and remove a second one while the settings window is open, so the Excluded apps list is drawn with items and changed under Native AOT. It must read and write settings and the crash log in `folder` (a temporary folder by default), never in `%LOCALAPPDATA%`. An unhandled exception must exit with 1 and a timeout with 2. CI runs it on the published x64 and ARM64 builds. |

## Diagnostics

The settings app writes diagnostic lines to `%LOCALAPPDATA%\MagneticBorders\logs\settings.log`, the file that also holds crash entries. Each line starts with the local time. The app replaces the file when it grows past 1 MB, and during a smoke test it writes to the smoke folder instead. Writing never fails the app: a write error is ignored.

| ID | Rule |
|---|---|
| UI-050 | Each time the flyout opens, the app must write the lines `flyout open`, `flyout backdrop`, `flyout power`, `flyout dwm` and `flyout window`, in that order. |
| UI-051 | The flyout must write a `flyout activation` line for every activation change and a `flyout closed` line when it closes. |
| UI-052 | A failure while collecting these facts must write a `flyout diagnostics failed` line and must not stop the flyout from opening. |

| Line | Fields |
|---|---|
| `flyout open` | `os` (Windows version), `app_theme` (the app theme WinUI resolved at start-up), `content_theme` (the theme the flyout content is drawn with), `system_theme` (`dark` or `light` from the system background color) and `high_contrast`. A difference between `app_theme` and `system_theme` shows a theme that changed after the app started. |
| `flyout backdrop` | `setting` (`translucent` or `solid`), `effective` (`acrylic`, `solid` or `solid-fallback`), the `reason` for it, `desktop_acrylic_supported` and `mica_supported` (the `IsSupported()` results of the system backdrop controllers) and `transparency_effects` (`UISettings.AdvancedEffectsEnabled`). `solid-fallback` means acrylic is requested but Windows is expected to draw a solid color: acrylic is unsupported, transparency effects are off or energy saver is on. |
| `flyout power` | `energy_saver` (`PowerManager.EnergySaverStatus`) and `power_supply` (`PowerManager.PowerSupplyStatus`). |
| `flyout dwm` | The HRESULT of each DWM call: the corner preference, the border color applied (a COLORREF, `0x00BBGGRR`) with its HRESULT, the border color read back with its HRESULT, and the frame extension. A read back that differs from the applied color means DWM did not keep it. An HRESULT other than `0x00000000` means the call failed. |
| `flyout window` | `dpi` and `scale` of the window, `size` and `position` in physical pixels, and the `work_area` of the monitor it was placed in. |
| `flyout activation` | The activation `state` (`CodeActivated`, `PointerActivated` or `Deactivated`) and `after_ms`, the time since the flyout was shown. |
| `flyout closed` | `after_ms`, the time since the flyout was shown. |

To capture a log, open the flyout from the notification area icon on the affected machine while the problem shows, close it, and attach `settings.log`.
