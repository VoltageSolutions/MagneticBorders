# Tests

Magnetic Borders reports its tests by kind, not by part. Each kind is a test group with its own check on a pull request, and each check lists the C++ engine, the Rust engine, and the settings app as separate suites, so a failure names both its kind and its part.

## The groups

| Group | What it proves | Where its tests come from |
|---|---|---|
| Unit Tests | The logic is right, with no Windows involved. No OS state outside a temporary folder. | `tests/cpp/unit/`; the Rust `mb-core` and `mb-app` crates; `tests/settings/MagneticBorders.Settings.UnitTests` |
| Integration Tests | The code works against real Windows inside one process: pipes, hooks, windows, the registry, and DPI. | `tests/cpp/integration/`; the Rust `mb-win32` and `mb-host` crates; `tests/settings/MagneticBorders.Settings.IntegrationTests` |
| Conformance Tests | Both engines do what the spec's examples say, and do it identically (D-020). | The `.layout` files in `tests/fixtures/` through each engine's fixture runner, the fixture runner tests, and Parity (`tests/parity/parity.ps1`) |
| Application Tests | The published executables start and work as a user would see them, with real windows, real mouse input, and UI Automation. | `tests/application/MagneticBorders.ApplicationTests` (all of it on x64, the settings window tests on ARM64), and the settings app smoke test (`tests/smoke/smoke-settings.ps1`), on x64 and ARM64 |
| Installer Tests | The installers install, upgrade, and uninstall. | `tests/installer/installer-smoke.ps1`, on x64 and ARM64, one case per check |

The fixtures in Conformance Tests cover resize coupling: one edge of one window dragged, and the final frames. The format is in [Fixtures](../spec/fixtures.md).

## Application tests

The Application tests start each published engine, open test windows, and drag them with real mouse input (`SendInput`), through the window rig in `tests/common/WindowRig.cs` that the benchmark also uses. They cover:

- Magnetic coupling: dragging a shared border resizes the neighbor, and the drag is counted in the pipe's status.
- DPI: a dragged window that is not DPI aware, which Windows scales on a scaled display, still moves its neighbor with it.
- Minimum width: a neighbor that cannot be made narrower stops at its minimum, and at the release the dragged edge goes back to meet it.
- Reload: with Magnetic Borders turned off in `settings.json` and a `reload` over the pipe, the same drag leaves the neighbor alone.
- Magnetic attraction: a moved and a resized edge snap to the other window, hold, and break away.
- Grab And Move: a window moved or resized the way Grab And Move does it, with an overlay of its window class and no move/size loop, snaps onto the other window's edge at the release, and not during a held pause. With the setting off, it stays where it was dropped. Grab And Move ignores injected input, so the rig stands in for it; the hand test below uses the real one.
- A held window that is not DPI aware ends on its line. At 125%, Windows places such a window in steps of 1.25 px, so it cannot reach 1 pixel in 5. On such a line it ends 1 px off. The test tries the line at 5 pixels in a row: at 100% every line is hit exactly, and at 125% at most one is missed, by 1 px.
- Apps running as administrator: with the engine started without administrator rights, dragging a rig window, which is elevated because the tests run as administrator on the runners, logs the notice once, and a second drag logs nothing more. Without administrator rights there is no elevated window, so the test checks nothing.
- Lifecycle: `quit` over the pipe ends the engine within one second, and a second launch of either engine says it is already running and exits.
- The settings app, through UI Automation with FlaUI (`SettingsUiTests`, the `SettingsUi` category). The published app runs from a copy of the release layout in `artifacts/test-work/settings-ui/`, so the Start at login switch has a `MagneticBorders.exe` to point at. The tests find controls by their automation IDs and check:
    - The flyout's Enabled, Magnetic coupling, and Magnetic attraction switches save their settings, and the engine reports the change on its pipe.
    - The flyout's status line with each engine, and "Not running" with none.
    - The flyout opens at the bottom right of the work area, and **Open settings** opens the window and closes the flyout.
    - The Style presets, the remembered Custom values, the Fine-tune sliders, and **Restore defaults**.
    - With Magnetic attraction off, its other settings are disabled.
    - **Work with Grab And Move** starts off and saves its setting.
    - **Warn about apps running as administrator** starts on and saves its setting.
    - **Start at login** writes and deletes the Run entry. The real entry is put back afterward.
    - **Quit Magnetic Borders** ends the engine.
    - An unreadable `settings.json` disables the settings, and **Reset to defaults** keeps it as `settings.json.bak`.

Every drag test runs at 100% and at 125% display scale, as separate results named by scale. The tests set the primary monitor's scale the way the Settings app does, without signing out, and wait until the monitor reports the new DPI. Windows has no documented API for this, so the rig uses the request types the Settings app uses with `DisplayConfigSetDeviceInfo`. The tests of a class run in order of scale, so the display changes scale at most once per scale and class.

The tests take over the mouse and the desktop, which must stay unlocked while they run. Before they start, they refuse to run when an engine or another settings app is already running, back up `settings.json`, and note the display scale. They turn on verbose logging, a 1 ms timer, and **Show window contents while dragging** for the session. Afterward they put each one back, including the scale. Without that setting, Windows drags an outline and moves the window only at the release, so there is no live drag to follow. The test windows are raised above other windows before each drag, so the tests also run behind a full-screen app. A failure message ends with the last lines of the engine's log, and a screenshot and the full log go to `artifacts/test-results/application-diagnostics/`.

The attraction drags in `AttractionTests` fail now and then on CI runners, with either engine. The window crosses the line slower than the snapping speed, but no hold starts. Every other Application test is steady. Until the cause is found, each of those drags gets one more try when it fails. A break in attraction fails both tries and still fails the test. Each retry is printed in the test step's output, and on CI as a warning on the run, so a flaky drag stays visible.

### PowerToys tests

The FancyZones tests (`FancyZonesTests`, the `PowerToys` category) need PowerToys running with FancyZones on. Their fixture backs up the FancyZones layout files, gives the primary monitor three columns with 16 px between zones, and puts the files back afterward. Windows go into zones with a Shift drag of their title bar, and each test takes the zones from where FancyZones puts the windows. They check:

- Two zoned windows couple when the coupling Detection zone (24 px) covers the 16 px between zones, and do not couple at the default 12 px.
- With three zones, dragging the middle window's border moves only its neighbor on that side.
- A window moved toward a zoned window snaps edge to edge with it.
- A Shift drag ends exactly in its zone with Magnetic attraction on, as it does with Magnetic Borders off.

CI runs the other Application tests first, on a desktop without PowerToys (`-Group desktop`). Then it installs a pinned PowerToys with `.github/scripts/install-powertoys.ps1` and runs the PowerToys tests (`-Group powertoys`). On a PC without PowerToys, run `-Group desktop`; with no group, both run.

On x64 every Application test runs. On ARM64 only the settings window tests run. Hosted ARM64 runners do not deliver real mouse input to the desktop, which UI Automation does not need. Their "Microsoft account" prompt also holds the foreground, so the flyout, which closes when it loses focus, does not stay open there.

```powershell
./build.ps1 -Target application -Steps restore,build,test   # needs the published engines in artifacts/<part>/x64
```

## Hand tests

These checks cannot run on a hosted runner, so they are done by hand when a change touches what they cover.

| Check | Why a runner cannot do it | How |
|---|---|---|
| The drag and flyout tests on ARM64 | Hosted ARM64 runners do not deliver real mouse input, and their "Microsoft account" prompt holds the foreground, which closes the flyout. | On an ARM64 PC, publish the engines and the settings app with `-Arch arm64`, then run the tests with `dotnet test tests/application/MagneticBorders.ApplicationTests -c Release`. Leave the mouse alone for about two minutes. |
| Coupling and attraction across monitors with different scales | Hosted runners have one monitor. | With two monitors at different scales, drag a shared border and move a window across the boundary onto an edge on the other monitor. |
| Start at login at an actual sign-in | A runner cannot sign out and back in. The Application and Installer tests check the Run entry itself. | Turn **Start at login** on, sign out and in, and check that Magnetic Borders starts; then turn it off and check that it does not. |
| The notification about apps running as administrator | Windows shows notifications outside any window the tests can read, and the runners have no notification center to check. The Application tests check the engine's log line, and the unit and integration tests check the dismissal time. | Run an app as administrator, such as Registry Editor, and drag its window: a notification from Magnetic Borders appears. Drag it again: no second notification. **Learn more** opens the troubleshooting page. Restart Magnetic Borders, drag it, and choose **Don't show again**; restart and drag again: no notification. Delete the value under `HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\{69557e3a-943d-47b2-862f-fd9a57010d88}` afterward. |
| Grab And Move | Grab And Move ignores injected input, which every test tool sends, so no automated test can drive it. The Application tests stand in for it with the same overlay classes and timing, but only the real one shows that its overlay classes and its way of moving windows still match. | With Grab And Move on and **Work with Grab And Move** off, Alt-drag a window inside its body to stop a few pixels short of another window: it stays there. Turn **Work with Grab And Move** on. Alt-drag the window the same way, pause with the button held, and let go: nothing moves during the pause, and at the release the window snaps edge to edge. Alt-right-drag its border to stop a few pixels short of the other window: only that edge snaps. Then drag the same windows by the title bar and the border, and check that Magnetic attraction and Magnetic coupling act as before. |

## Running them

`./build.ps1 -Steps test` runs the unit, integration, and conformance groups of each part (x64 only). `-Group` runs a subset:

```powershell
./build.ps1 -Target cpp -Steps test                        # all three groups
./build.ps1 -Target rust -Steps test -Group integration
```

The build watcher takes the same choice as `"groups":["unit","integration"]` in a request.

Results go to `artifacts/test-results/<group>/<part>.xml` (JUnit XML) or `.trx` (the settings app). The application and installer groups write theirs from the scripts in `tests/` when they get `-JUnitPath`, as CI does.

`./build.ps1 -Steps census` runs the summary and the census on its own, after test steps that each ran some of the groups.

## What fails the step

- **A failed test.** Every group still runs and writes its results first.
- **A skipped test.** A test that cannot run in its environment fails instead, with the reason, so a gap in what was tested is never silent.
- **A census mismatch.** When every group ran, the step lists every test the tools discover (`ctest --show-only`, `cargo nextest list`, and `dotnet test --list-tests`) and compares it with the results. A test that ran in no group, or in more than one, fails the step. The census is in `artifacts/test-results/census/<part>.txt`.

On a pull request, the Run tests job runs the unit and conformance tests of all three parts at once, then the integration tests one part at a time, because they use the real desktop. The census step follows. The Application tests job runs the Application tests and the x64 settings smoke test. The Installer (x64) and Installer (ARM64) jobs write the installer results, and the ARM64 job also runs the ARM64 settings smoke test. The Report test results job then publishes the five group checks. It only reports: each job that runs tests fails on its own failed or skipped tests.

## Where each group's members are defined

Membership follows the test's place in the code:

- C++: the folder in `tests/cpp/` (`unit/`, `integration/`, or `conformance/`). Each is one executable whose tests carry the group as a CTest label.
- Settings app: the project in `tests/settings/` (`MagneticBorders.Settings.UnitTests` or `MagneticBorders.Settings.IntegrationTests`).
- Rust: the crate, through nextest filtersets in `eng/targets/rust.ps1`. Rust keeps unit tests in the files they test, because that is how they reach private items.

A new test lands in its group by where it is written. The census catches one that lands nowhere.
