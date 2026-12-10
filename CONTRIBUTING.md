# Contributing

Thank you for helping. Ideas, bug reports, and pull requests are all welcome. I am happy to talk through an idea before you write code.

## Ideas and bugs

Open an issue. For a bug, tell me what you did, what you expected, what happened, and which engine you ran (C++ or Rust). Attach that engine's log from `%LOCALAPPDATA%\MagneticBorders\logs\`.

## What you need

- Windows 11
- Visual Studio 2026 with the Desktop development with C++ workload, or the Visual Studio Build Tools 2026 with the C++ build tools
- The .NET 10 SDK at the version in `global.json`
- Rust through `rustup`, with the MSVC toolchain
- PowerShell 7 for `build.ps1` and the build watcher

The docs site needs Python and `pip install -r docs/requirements.txt`.

## First-time setup

Close Visual Studio, open an elevated PowerShell 7 window, and run:

```powershell
pwsh ./build.ps1 -Setup
```

It installs or checks everything below, so you do not have to do it by hand. On a PC without Visual Studio, it installs the Visual Studio Build Tools with the C++ components and a Windows SDK. Run it again if a step fails: it skips what is already there.

## Build everything

From the root of the repo:

```powershell
./build.ps1                         # restore, lint, build, and test every part for x64
./build.ps1 cpp,rust -Steps test    # some parts, some steps
./build.ps1 -Stage                  # publish the apps into artifacts/local/x64/, ready to run
```

## Building each part

The repo holds three apps. Pick the one you want to change.

### C++ engine

Open `src/MagneticBorders/cpp` in Visual Studio with **File, Open, Folder**. Visual Studio reads `CMakePresets.json` and offers the `release` preset. Build, then run the tests from Test Explorer.

```powershell
cd src/MagneticBorders/cpp
cmake --preset release
cmake --build --preset release
ctest --preset release
```

### Rust engine

Open `src/MagneticBorders/rust` in VS Code with the rust-analyzer extension.

```powershell
cd src/MagneticBorders/rust
cargo build --release --workspace
cargo test --release --workspace
cargo clippy --workspace
```

### Settings app

Open `src/MagneticBorders.Settings/MagneticBorders.Settings.slnx` in Visual Studio with the .NET desktop development workload. WinUI 3 has no XAML designer. Run the app with F5 and use **XAML Hot Reload** and the **Live Visual Tree** instead.

```powershell
cd src/MagneticBorders.Settings
dotnet build MagneticBorders.Settings.slnx -c Release -p:Platform=x64
dotnet test
```

### Docs

```powershell
pip install -r docs/requirements.txt
zensical serve                   # live preview at http://localhost:8000
zensical build --clean --strict  # must finish with no warnings
```

## Check before a pull request

Run the same steps CI runs, for each part you changed:

```powershell
pwsh ./build.ps1 -Target <part> -Steps lint,build,test,coverage
```

`<part>` is `cpp`, `rust`, `settings`, or `docs`. The build watcher and GitHub both use this script, so a green run here means a green run there. Lint is read-only. It tells you what to fix and never rewrites your files.

## The build watcher

`eng/build-watcher.ps1` builds everything on request, so half-written code is never built. Start it in a terminal and leave it running.

```powershell
pwsh eng/build-watcher.ps1 -Check   # report the toolchains it finds
pwsh eng/build-watcher.ps1          # watch .build/ for requests
```

Ask for a build by writing a request file, then read the status file.

```json
{"id":"cpp-1","targets":["cpp"],"test":true,"publish":true}
```

Save that as `.build/request-<name>.json`. A request can also name `steps`, `arch` (`x64` or `arm64`), `groups` (test groups for the test step), and `ci`. The watcher answers in `.build/status-<name>.json` when `state` is `done`. Targets are `cpp`, `rust`, `settings`, `application`, `docs`, and `compare`. `application` runs the Application tests, which take over the mouse for about 20 seconds, so ask for it only when the desktop is free. Published exes land in `artifacts/<target>/<arch>/`. To run them together, `pwsh ./build.ps1 -Stage` arranges them in `artifacts/local/<arch>/` with the same layout as a release zip, so each build finds the settings app.

## Tests

Tests are reported in five groups: Unit, Integration, Conformance, Application, and Installer. The [Tests page](docs/how-it-works/tests.md) says what belongs in each and how to run them.

- **Fixtures.** Tiny `.layout` files in `tests/fixtures/` describe windows, a drag, and the expected result. Every engine runs all of them (Conformance Tests).
- **Unit and integration tests.** C++ in `tests/cpp/`, the settings app in `tests/settings/`, one folder or project per group. Rust's sit in the files they test.
- **Skipped tests fail.** A test that cannot run in its environment fails with the reason instead of skipping.
- **By hand.** Before a release, try two side-by-side windows, a FancyZones layout with gaps, a corner drag, and an elevated window, at 100 and 150 percent scaling.

## Versioning

The version lives in three files. A release bumps all three together.

| Part | File | Field |
|---|---|---|
| C++ engine | `src/MagneticBorders/cpp/CMakeLists.txt` | `project(... VERSION x.y.z)` |
| Rust engine | `src/MagneticBorders/rust/Cargo.toml` | `[workspace.package] version` |
| Settings app | `src/MagneticBorders.Settings/Directory.Build.props` | `<Version>` |

Change it with `pwsh .github/scripts/set-version.ps1 -Version x.y.z`. It edits all three files and the Rust `Cargo.lock`, then runs `.github/scripts/check-version.ps1` to confirm they agree.

## Pull requests

- `main` is the latest version. Work on a feature branch.
- Every part you changed passes `lint,build,test,coverage`: no warnings, all tests and fixtures green, and coverage at or above 40 percent. Codecov asks for 60 percent on the lines you change.
- A behavior change lands in both engines and updates the matching spec page in `docs/spec/`.
- A fix comes with a test that fails on the release branch without it.
- Every manual test step in the description has an automated test in CI, or the description says why it cannot run on a runner.
- The docs still build with `zensical build --clean --strict`.
- If you change the UI, add screenshots to the description: each changed screen in light and dark mode.
- Be kind. The [Code of Conduct](CODE_OF_CONDUCT.md) applies.

AI coding agents should read [AGENTS.md](AGENTS.md).
