# eng

The code behind `build.ps1` at the root of the repo. `build.ps1` is the one way to build, check, and package each part of the repo. Developers, the local build watcher, and the GitHub workflows all call it, so results match.

```powershell
./build.ps1 [-Target <cpp|rust|settings|application|docs>] [-Steps <steps>] [-Arch x64|arm64] [-Group <groups>] [-Ci]
./build.ps1 -Stage     # publish, then lay out artifacts/local/<arch>/ to run the apps
./build.ps1 -Setup     # install the toolchains (elevated, Visual Studio closed)
```

| Step | Meaning |
|---|---|
| `restore` | Fetch pinned dependencies from lock files (fails if a lock file would change). |
| `lint` | Formatting and static analysis. Read-only: it reports, it never rewrites files. |
| `build` | Release build for `-Arch`, warnings as errors. |
| `test` | The unit, integration, and conformance test groups (x64 only; ARM64 is cross-built). `-Group` runs a subset. Results go to `artifacts/test-results/<group>/<target>.xml` (JUnit XML from ctest and cargo-nextest) or `.trx` (the settings app). Every group runs even when another fails; the step then fails on any failed or skipped test. When every group ran, the census also fails the step if a test the tools discover ran in no group or in more than one (`artifacts/test-results/census/<target>.txt`). See `tests.ps1` and the Tests page in the docs. |
| `census` | The summary and the census over every group's results, after test steps that each ran some of the groups (as CI's Run tests job does). |
| `coverage` | Tests with coverage, writes `artifacts/coverage/<target>.cobertura.xml`, fails below 40% line coverage. |
| `publish` | Release output into `artifacts/<target>/<arch>/`. |
| `smoke` | `settings` only: starts the published app with `--smoke`; it opens the settings window and the flyout, then exits. Fails on a crash (the exception is printed). Opens windows on the desktop, so the watcher runs it only when asked. |

With no `-Target`, every part runs except `application` (the Application tests in `tests/application/`, which take over the mouse and test the published engines in `artifacts/<part>/x64`); with no `-Steps`, the steps are restore, lint, build, and test.

Each target lives in `targets/<target>.ps1` and defines only the steps that apply to it as `Invoke-<Step>` functions taking the context from `common.ps1`. `-Ci` makes restores locked and builds deterministic (`ContinuousIntegrationBuild`, `/Brepro`, `--locked`).

Run `./build.ps1 -Setup` once to install the tools these steps need.

Also here: `tests.ps1` (the test groups, the summary, and the census), `build-watcher.ps1` (the local build loop), `setup-dev.ps1` (behind `-Setup`), and `stage-local.ps1` (behind `-Stage`).

Scripts that only the workflows run are in `.github/scripts/`. Test and benchmark scripts are in `tests/`: `application/`, `parity/`, `smoke/`, `installer/`, and `bench/`, with `common/junit.ps1` for their JUnit output and `common/WindowRig.cs` for the test windows and mouse drags that the Application tests and the benchmark share.

## Installers

`pwsh ./build.ps1 -Setup` installs Inno Setup 7 for your user (`eng/installer/inno.ps1`). To build an installer, publish the apps for an architecture, then run the installer script:

```powershell
./build.ps1 -Target cpp -Steps publish -Arch x64
./build.ps1 -Target settings -Steps publish -Arch x64
pwsh .github/scripts/installer.ps1 -Arch x64     # writes artifacts/release/MagneticBorders-<version>-x64-setup.exe
```

`pwsh tests/installer/installer-smoke.ps1 -InstallerPath <setup.exe> -Force` installs, upgrades, and removes it for your user. It needs a machine without Magnetic Borders settings.
