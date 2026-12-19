# AGENTS.md

Guidance for AI coding agents (Claude Code, Codex, Copilot, Cursor, Gemini CLI, and others) working in this repo. Humans should read [CONTRIBUTING.md](CONTRIBUTING.md).

## What this is

Magnetic Borders is a Windows 10/11 utility that couples touching window edges: drag the border between docked windows and every window on that border resizes with it, for any layout, including FancyZones. It never takes over window management and never reads modifier keys.

The same engine is built twice, in C++ and Rust, so the languages can be compared. C++ is the main engine; Rust is the comparison build, kept in parity (D-020). One shared WinUI 3 app provides the tray flyout and the settings window. The layout follows PowerToys: a small native engine owns the tray icon and hooks, and a separate WinUI 3 app owns all UI.

| Part | Path | Role |
|---|---|---|
| C++ engine | `src/MagneticBorders/cpp/` | Main engine (CMake + MSVC). `MagneticBorders.Cpp.exe`. The PowerToys candidate. |
| Rust engine | `src/MagneticBorders/rust/` | Comparison build. Cargo workspace, `windows` crate. `magnetic-borders-rs.exe`. |
| Settings app | `src/MagneticBorders.Settings/` | WinUI 3 (Windows App SDK), MVVM. `MagneticBorders.Settings.exe` (`--flyout` or full window). |
| Common | `src/common/` | `assets/`: icon sources (`icon.svg`, `icon-small.svg`), `icon.ico`, brand wordmarks. Shared contract files and engine strings also live here. |
| Fixtures | `tests/fixtures/` | Shared `.layout` test cases. Every engine must pass all of them. |
| C++ tests | `tests/cpp/` | `unit/`, `integration/`, and `conformance/`, one GoogleTest executable each, built by the engine's CMake project. |
| Application tests | `tests/application/` | `MagneticBorders.ApplicationTests` (xUnit): the published engines with real windows and real mouse input, at 100% and 125% display scale, through the window rig `tests/common/WindowRig.cs`, and the published settings app through UI Automation (FlaUI, the `SettingsUi` category). The `PowerToys` category (FancyZones) needs PowerToys running with FancyZones on. They change the display scale and the FancyZones layout while they run and restore them, and need an unlocked desktop. Built and run by the `application` target. |
| Settings tests | `tests/settings/` | `MagneticBorders.Settings.UnitTests` and `MagneticBorders.Settings.IntegrationTests` (xUnit). |
| Tests | `tests/` | `parity/parity.ps1` (the engines print identical fixture results), `smoke/smoke-settings.ps1` (the published settings app starts), `installer/installer-smoke.ps1` (an installer installs, upgrades, and uninstalls), `common/junit.ps1` (their JUnit output), `common/WindowRig.cs` (test windows and real mouse drags, for the Application tests and the benchmark), `bench/` (engine benchmark, and `compare.ps1` for the watcher's `compare` target). |
| Installer | `eng/installer/` | `MagneticBorders.iss` (Inno Setup, per user, x64 and ARM64) and `helper.ps1` (closes the running app). Built by `.github/scripts/installer.ps1`, tested by `tests/installer/installer-smoke.ps1`. Spec: `docs/spec/installer.md`. |
| Docs | `docs/` | The specs in `docs/spec/` and the docs site. |
| Build | `build.ps1`, `eng/` | `build.ps1` at the root is the one build entry point. `eng/` holds its targets (`targets/`), `tests.ps1` (test groups, the summary, and the census), `build-watcher.ps1` (local build loop), `setup-dev.ps1` (behind `build.ps1 -Setup`), and `stage-local.ps1` (behind `build.ps1 -Stage`). |
| Workflow scripts | `.github/scripts/` | Scripts that only the workflows run: version checks, packaging, the installers, the tester build, the vulnerability check, and the PowerToys install for the FancyZones tests. |

Every engine uses the same folders, so the languages can be read side by side: `core/` (pure geometry), `app/` (drag controller, ports, settings, pipe protocol), `win32/` (adapters), `host/` (composition root), and `fixture-runner/`. Test code lives in `tests/` at the root (`tests/cpp/` and `tests/settings/`, one build per test group), except Rust's unit tests, which sit in the files they test, as Rust requires for testing private items. Dependencies point inward only: core <- app <- win32 <- host. Keep Win32 types out of core and app. The settings app uses `app/` (WinUI 3 exe) and `core/` (view models, settings model, pipe client).

## Build, test, and run

The engines and the settings app build on Windows only. The C++ domain library and fixture runner have no Windows headers and also build with g++/clang.

Every build step is `pwsh ./build.ps1 -Target <cpp|rust|settings|application|docs> -Steps <restore,lint,build,test,coverage,publish,smoke> [-Arch x64|arm64] [-Group unit,integration,conformance] [-Ci]`. The `application` target has its own groups, `desktop` and `powertoys`. With no `-Target` it runs every part except `application`, which takes over the mouse and needs the published engines, and with no `-Steps` it runs restore, lint, build, and test. `smoke` (settings only) starts the published app with `--smoke`, which opens the settings window and the flyout and exits; it catches start-up crashes that only the Native AOT build has. The build watcher and the GitHub workflows both call it, so results match. Agents do not run compilers on the Windows machine directly. Go through the watcher (`eng/build-watcher.ps1`):

1. Write `.build/request-<name>.json`, for example `{"id":"cpp-12","targets":["cpp"],"steps":["lint","build","test","coverage"],"arch":"x64","ci":false}`. `targets` are `cpp`, `rust`, `settings`, `application`, `docs` (and `commit`, `push`, `compare`). `steps` defaults to restore, build, and test or publish when `test` or `publish` is true. `arch` is `x64` or `arm64`. `ci` runs locked restores and deterministic builds as GitHub does. `groups` limits the test step to some of `unit`, `integration`, and `conformance`.
2. Poll `.build/status-<name>.json` until `state` is `done` and `id` matches.
3. Read `results.<target>.errors` (the first 30 error lines). Open the log it names only with grep or tail.
4. Published exes land in `artifacts/<target>/<arch>/`, and coverage in `artifacts/coverage/<target>.cobertura.xml`.

`commit` uses `.build/commit-msg.txt` as the message and `push` pushes the current branch. Do not commit or push unless asked. `pwsh ./build.ps1 -Setup` (elevated, Visual Studio closed) installs the tools.

### Quality rules

Run `lint,build,test,coverage` for each part you change before you finish. All four must pass.

| Target | Lint | Coverage |
|---|---|---|
| `cpp` | clang-format `--Werror` and clang-tidy (all findings are errors); `/W4 /WX` | OpenCppCoverage, GoogleTest |
| `rust` | `cargo fmt --check` and clippy pedantic with `-D warnings` | `cargo llvm-cov` |
| `settings` | `dotnet format --verify-no-changes`, analyzers at `latest-recommended`, warnings as errors, no IL2xxx/IL3xxx, plus XamlStyler (passive) | coverlet, xUnit, ReportGenerator |
| `docs` | strict Zensical build | none |

- The coverage step fails below 40 percent line coverage. Codecov (`codecov.yml`) expects 40 percent for the project and 60 percent for a patch. Aim for 80 percent in `core` and `app`.
- Add or update tests with every change. Behavior changes also need a fixture when they are geometric.
- Tests are reported in five groups: Unit, Integration, Conformance, Application, and Installer ([Tests](docs/how-it-works/tests.md)). The test step fails on any failed or skipped test, and when a discovered test ran in no group or in more than one (the census in `eng/tests.ps1`). Never skip a test: when it cannot run in its environment, fail with the reason.
- A fix comes with a test that fails on the release branch without it.
- Every manual test step a pull request asks for has an automated test in CI, or the pull request says why it cannot run on a runner.
- Builds are deterministic: do not unpin toolchains or edit lock files by hand. Run `restore` and commit the changed lock file.
- ARM64 is cross-built (`-Arch arm64`); tests, lint, and coverage run on x64.

### Versions

The version lives in three files: `src/MagneticBorders/cpp/CMakeLists.txt`, `src/MagneticBorders/rust/Cargo.toml` (and the workspace crates in `Cargo.lock`), and `src/MagneticBorders.Settings/Directory.Build.props`. Change it only with `pwsh .github/scripts/set-version.ps1 -Version x.y.z`. `pwsh .github/scripts/check-version.ps1` verifies that all three agree and that a `release/vX.Y.Z` branch carries X.Y.Z.

### GitHub workflows

In `.github/workflows/`, named after GameControllerForZwift's workflows without the platform prefix:

- `ci.yml` (**CI**): every app on every pull request (into `main` or a `release/**` branch). Not on push to `main`: the pull request already ran it. Eight jobs, with independent work as parallel steps inside each: Lint (every part and the version check), Vulnerabilities (NuGet and RustSec), Build (publishes every part for x64 and ARM64, without tests), Run tests (every test group of every part, Parity, the census, and coverage uploaded to Codecov, one flag per part), Application tests (x64: the Application tests against Build's engines, then PowerToys installed and the FancyZones tests, and the settings smoke test), Installer (x64) and Installer (ARM64) (each builds its Inno Setup installer from Build's apps, installs, upgrades, and uninstalls it; the ARM64 job also runs the settings smoke test and the settings window UI tests, and the x64 job attaches the tester build), and Report test results (one check per test group: Unit Tests, Integration Tests, Conformance Tests, Application Tests, and Installer Tests; the jobs that run the tests fail on a failed or skipped test themselves).
- `cd.yml` (**CD**): when a new version lands on `main`, builds, packages, and publishes the GitHub release `vX.Y.Z`, then opens `release/vX.(Y+1).0` with its version set. A release carries the zips and the installers.
- `bench.yml` (**Benchmark**): by hand. Builds the two engines and runs `tests/bench/bench.ps1` on x64 and ARM64 runners. Hosted runners are noisy, so read it for trends and leaks. It is not a required check.
- `docs-ci.yml` (**Docs CI**): strict docs build on pull requests that touch the docs.
- `docs-cd.yml` (**Docs CD**): builds the docs and deploys them to GitHub Pages from `main`.
- `codeql.yml` (**CodeQL**): on pull requests and monthly, and called by `codeql-and-coverage.yml`.
- `codeql-and-coverage.yml` (**CodeQL and Coverage**): on push to `main`, refreshes the CodeQL and Codecov baselines that pull requests are compared against.
- `release-branch.yml` (**Release Branch**): when a `release/vX.Y.Z` branch is created by hand, sets its version to X.Y.Z. The version must be higher than the latest release.

No check is required. Each job is its own check, and the run fails when any job fails.

## Source of truth

- Share the plan before a design or behavior change, and wait for an answer before building it. A plan names what changes, which spec rules are added or changed, and how it will be tested.
- The specs in `docs/spec/` define behaviour: [magnetic coupling](docs/spec/magnetic-coupling.md) (resize behaviour and domain algorithm), [fixtures](docs/spec/fixtures.md) (fixture format), [engine](docs/spec/engine.md), [contract](docs/spec/contract.md) (`settings.json` and the named pipe) and [settings app](docs/spec/settings-app.md). Read the relevant one before changing behaviour, and update it in the same change.
- The two engines must behave identically. A behaviour change lands in both, with a fixture when it is geometric.
- `src/common/assets/icon.svg` is the icon source. Regenerate `icon.ico` from `icon-small.svg` (16-32 px) and `icon.svg` (40-256 px). Never edit a copy.

## Conventions

- Never read modifier-key state or register a default hotkey. FancyZones owns Shift and Ctrl during drags; Grab And Move owns Alt and Win.
- Everything Win32 runs on one UI thread with a message loop. Other threads only post messages to it.
- Leave zero warnings. Every build treats warnings as errors; see the quality rules above.
- Comments and docs describe what the code does now. Do not write history ("previously", "used to") or future plans.
- Use the serial (Oxford) comma in all English text: UI strings and their translator comments, docs, specs, the README, code comments, and commit messages. Write "A, B, and C", never "A, B and C".
- Docs voice: Home pages may address the reader ("you"). How it works and Spec use the app name ("Magnetic Borders" or "MB") or impersonal instructions, never "I". US spelling, active voice, short sentences, no em dashes.
- User-facing text belongs in resource files so it can be localized: `.resw` with `x:Uid` in the settings app, `STRINGTABLE` resources in the C++ engine, and the equivalent in Rust. Do not add new hard-coded UI strings.
- Keep private data out of the repo: no machine names, local user paths, or log files.
- When an AI helped with a commit, end the message with a `Co-Authored-By` trailer. Do not add links to AI sessions.
