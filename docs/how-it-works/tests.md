# Tests

Magnetic Borders reports its tests by kind, not by part. Each kind is a test group with its own check on a pull request, and each check lists the C++ engine, the Rust engine, and the settings app as separate suites, so a failure names both its kind and its part.

## The groups

| Group | What it proves | Where its tests come from |
|---|---|---|
| Unit Tests | The logic is right, with no Windows involved. No OS state outside a temporary folder. | `tests/cpp/unit/`; the Rust `mb-core` and `mb-app` crates; `tests/settings/MagneticBorders.Settings.UnitTests` |
| Integration Tests | The code works against real Windows inside one process: pipes, hooks, windows, the registry, and DPI. | `tests/cpp/integration/`; the Rust `mb-win32` and `mb-host` crates; `tests/settings/MagneticBorders.Settings.IntegrationTests` |
| Conformance Tests | Both engines do what the spec's examples say, and do it identically (D-020). | The `.layout` files in `tests/fixtures/` through each engine's fixture runner, the fixture runner tests, and Parity (`tests/parity/parity.ps1`) |
| Application Tests | The published executables start and work as a user would see them, with real windows and real mouse input. | `tests/application/MagneticBorders.ApplicationTests` (x64), and the settings app smoke test (`tests/smoke/smoke-settings.ps1`), on x64 and ARM64 |
| Installer Tests | The installers install, upgrade, and uninstall. | `tests/installer/installer-smoke.ps1`, on x64 and ARM64, one case per check |

The fixtures in Conformance Tests cover resize coupling: one edge of one window dragged, and the final frames. The format is in [Fixtures](../spec/fixtures.md).

## Application tests

The Application tests start each published engine, open test windows, and drag them with real mouse input (`SendInput`), through the window rig in `tests/common/WindowRig.cs` that the benchmark also uses. They cover:

- Magnetic coupling: dragging a shared border resizes the neighbor, and the drag is counted in the pipe's status.
- DPI: a dragged window that is not DPI aware, which Windows scales on a scaled display, still moves its neighbor with it.
- Minimum width: a neighbor that cannot be made narrower stops at its minimum, and at the release the dragged edge goes back to meet it.
- Reload: with Magnetic Borders turned off in `settings.json` and a `reload` over the pipe, the same drag leaves the neighbor alone.
- Magnetic attraction: a moved and a resized edge snap to the other window, hold, and break away.
- A held window that is not DPI aware ends on its line. At 125%, Windows places such a window in steps of 1.25 px, so it cannot reach 1 pixel in 5. On such a line it ends 1 px off. The test tries the line at 5 pixels in a row: at 100% every line is hit exactly, and at 125% at most one is missed, by 1 px.
- Lifecycle: `quit` over the pipe ends the engine within one second, and a second launch of either engine says it is already running and exits.

Every test except the lifecycle tests runs at 100% and at 125% display scale, as separate results named by scale. The tests set the primary monitor's scale the way the Settings app does, without signing out, and wait until the monitor reports the new DPI. Windows has no documented API for this, so the rig uses the request types the Settings app uses with `DisplayConfigSetDeviceInfo`. The tests of a class run in order of scale, so the display changes scale at most once per scale and class.

The tests take over the mouse and the desktop. Before they start, they refuse to run when an engine is already running, back up `settings.json`, and note the display scale. They turn on verbose logging, a 1 ms timer, and **Show window contents while dragging** for the session. Afterward they put each one back, including the scale. Without that setting, Windows drags an outline and moves the window only at the release, so there is no live drag to follow. The test windows are raised above other windows before each drag, so the tests also run behind a full-screen app. A failure message ends with the last lines of the engine's log, and a screenshot and the full log go to `artifacts/test-results/application-diagnostics/`.

They run on x64 only. Hosted ARM64 runners do not deliver real mouse input to the desktop.

```powershell
./build.ps1 -Target application -Steps restore,build,test   # needs the published engines in artifacts/<part>/x64
```

## Hand tests

These checks cannot run on a hosted runner, so they are done by hand when a change touches what they cover.

| Check | Why a runner cannot do it | How |
|---|---|---|
| The Application tests on ARM64 | Hosted ARM64 runners do not deliver real mouse input. | On an ARM64 PC, publish the engines with `-Arch arm64` and run `./build.ps1 -Target application -Steps restore,build,test`. Leave the mouse alone for about a minute. |
| Coupling and attraction across monitors with different scales | Hosted runners have one monitor. | With two monitors at different scales, drag a shared border and move a window across the boundary onto an edge on the other monitor. |
| The settings app's **Start at login** switch | It needs UI Automation of the settings app. The installer's startup task is covered by the Installer tests. | Turn the switch on and off, sign out and in, and check that Magnetic Borders starts only when it is on. |
| FancyZones layouts | PowerToys is not on the runner image. | Dock two apps with FancyZones and drag the border between them. |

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
