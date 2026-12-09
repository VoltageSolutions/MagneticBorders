# Tests

Magnetic Borders reports its tests by kind, not by part. Each kind is a test group with its own check on a pull request, and each check lists the C++ engine, the Rust engine, and the settings app as separate suites, so a failure names both its kind and its part.

## The groups

| Group | What it proves | Where its tests come from |
|---|---|---|
| Unit Tests | The logic is right, with no Windows involved. No OS state outside a temporary folder. | `tests/cpp/unit/`; the Rust `mb-core` and `mb-app` crates; `tests/settings/MagneticBorders.Settings.UnitTests` |
| Integration Tests | The code works against real Windows inside one process: pipes, hooks, windows, the registry, and DPI. | `tests/cpp/integration/`; the Rust `mb-win32` and `mb-host` crates; `tests/settings/MagneticBorders.Settings.IntegrationTests` |
| Conformance Tests | Both engines do what the spec's examples say, and do it identically (D-020). | The `.layout` files in `tests/fixtures/` through each engine's fixture runner, the fixture runner tests, and Parity (`tests/parity/parity.ps1`) |
| Application Tests | The published executables start and work as a user would see them. | The settings app smoke test (`tests/smoke/smoke-settings.ps1`), on x64 and ARM64 |
| Installer Tests | The installers install, upgrade, and uninstall. | `tests/installer/installer-smoke.ps1`, on x64 and ARM64, one case per check |

The fixtures in Conformance Tests cover resize coupling: one edge of one window dragged, and the final frames. The format is in [Fixtures](../spec/fixtures.md).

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

On a pull request, the Run tests job runs the unit and conformance tests of all three parts at once, then the integration tests one part at a time, because they use the real desktop. The census step follows. The Installer (x64) and Installer (ARM64) jobs write the application and installer results. The Report test results job then publishes the five group checks. It only reports: each job that runs tests fails on its own failed or skipped tests.

## Where each group's members are defined

Membership follows the test's place in the code:

- C++: the folder in `tests/cpp/` (`unit/`, `integration/`, or `conformance/`). Each is one executable whose tests carry the group as a CTest label.
- Settings app: the project in `tests/settings/` (`MagneticBorders.Settings.UnitTests` or `MagneticBorders.Settings.IntegrationTests`).
- Rust: the crate, through nextest filtersets in `eng/targets/rust.ps1`. Rust keeps unit tests in the files they test, because that is how they reach private items.

A new test lands in its group by where it is written. The census catches one that lands nowhere.
