<p align="center">
  <img width="128" align="center" src="src/common/assets/icon-256.png" alt="Magnetic Borders icon">
</p>
<h1 align="center">
  Magnetic Borders
</h1>

<p align="center">
  Drag the border between two docked windows and both resize together, for any layout on Windows, including FancyZones.
</p>

<p align="center">
  <a href="https://VoltageSolutions.github.io/MagneticBorders" title="Docs"><img alt="Docs" src="https://github.com/VoltageSolutions/MagneticBorders/actions/workflows/docs-cd.yml/badge.svg?branch=main"></a>
  &nbsp;
  <a href="https://github.com/VoltageSolutions/MagneticBorders/releases"><img alt="Current Release" src="https://img.shields.io/github/release/VoltageSolutions/MagneticBorders.svg"></a>
</p>

## Introduction

Windows Snap resizes snapped windows together when you drag the line between them, but only for its built-in layouts. [FancyZones](https://learn.microsoft.com/en-us/windows/powertoys/fancyzones), included in [Microsoft PowerToys](https://github.com/microsoft/PowerToys), lets you create custom window tile layouts, but each window then resizes on its own. **Magnetic Borders** adds the missing piece: any windows whose edges touch resize together while you drag one of them.

- It works with windows you placed by hand, with Windows Snap, and with FancyZones layouts, including the gaps between zones when the coupling Detection zone is at least FancyZones' **Space around zones** (16 pixels by default in FancyZones, 12 in Magnetic Borders).
- It never takes over window management and never reads modifier keys, so FancyZones and Grab And Move keep working exactly as before. Magnetic coupling acts on drags by the title bar and the borders. Turn on **Work with Grab And Move**, and Magnetic attraction also snaps a window you move or resize with Grab And Move when you let go.
- It runs in the background with a tray icon. Left-click the icon for a quick flyout, or open the full settings window.

It's my long-term hope that this application would be considered for addition to Microsoft's PowerToys.

## Key features

**Magnetic coupling** resizes neighboring windows that share a border with the window you are resizing.

**Magnetic attraction** snaps a window you are moving to a nearby window border, or the edge of your monitor. This mimics the app edge detection of macOS.

## Known limitation: apps running as administrator

Windows does not let a normal app move or resize the windows of an app that runs as administrator (elevated). Magnetic Borders runs as a normal app, so it cannot resize those windows along with their neighbors, and they do not snap when you drag them. Other windows still resize and snap next to them. Some apps run elevated without asking, depending on how you start them, for example Device Manager and other Microsoft Management Console tools, Task Manager, and Registry Editor. See [Elevated administrative applications](https://VoltageSolutions.github.io/MagneticBorders/troubleshooting/#elevated-administrative-applications) for details and the workaround.

## Installation

Download the latest [release](https://github.com/VoltageSolutions/MagneticBorders/releases) and pick one:

- **Installer**: `MagneticBorders-<version>-x64-setup.exe`, or the `arm64` installer on Windows on Arm. It installs for your user account with no administrator prompt, and offers to start Magnetic Borders when you sign in.
- **Portable zip**: unzip it and run `MagneticBorders.exe` where it is.

The installers are not signed yet, so Windows SmartScreen may ask before one starts. Uninstall from **Apps & features**; your settings and logs stay unless you choose to remove them.

## Roadmap

- Improved error handling, such as for invalid settings files.
- Running as administrator: resize windows of elevated apps (uiAccess, which needs a signed build installed under Program Files).
- Packaging: MSIX installer, Microsoft Store listing, a winget package, and signed installers.
- Updates: automatic updates through MSIX/Store, and an update check against GitHub Releases for the zip build.
- Support tools: a "Copy diagnostics" button that bundles logs for bug reports, and issue templates.
- Privacy policy (Magnetic Borders does not collect your data)
- Accessibility checks in CI pipeline
- Localization

### Bugs

- Sometimes, a window can become trapped between two others, and is unable to breakaway.
- Performance differences on some older machines leads to magnetic attraction (snapping windows together) over or under-shooting.
- Performance differences on some older machines causes the flyout to render its border incorrectly.
- Rust implementation tray tooltip never shows.

## Status

Magnetic Borders should be small, performant, and blend into your workflow. On Windows, the prime candidates for low CPU usage and least likely to disrupt operations are C++ and Rust. For that reason, I am implementing both simultaneously to compare and contrast how they work.

## Contributing and support

Ideas, bugs, and pull requests are welcome. Start with [the contributing guide](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md). The [docs site](https://VoltageSolutions.github.io/MagneticBorders) explains how the app works. 

If this app helps, you, please consider supporting me on [Ko-fi](https://ko-fi.com/voltagesolutions).

## Quick start

1. Build the repo (below), or download a release, then run one engine from `artifacts\cpp` or `artifacts\rust`.
2. Dock two or more windows edge to edge, by hand or with FancyZones.
3. Drag the border between them. With Magnetic coupling on, every window on that border follows.
4. Left-click the magnet in the tray for the flyout. The **Enabled** switch turns the app on or off, and the settings window has the rest. Run an engine with `--console` to watch its log.

## Building from source

You need Windows 11, Visual Studio 2026 with the Desktop development with C++ workload, the .NET 10 SDK (for the settings app), and Rust through `rustup` (MSVC toolchain). Run `./build.ps1` to build and test everything; see [CONTRIBUTING.md](CONTRIBUTING.md).

```text
src/MagneticBorders/cpp        C++ engine (CMake + MSVC)
src/MagneticBorders/rust       Rust engine (Cargo)
                               each engine: core/ app/ win32/ host/ fixture-runner/ + unit tests
src/MagneticBorders.Settings   Settings app and tray flyout (WinUI 3): app/ core/ tests/
src/common                     Shared icon and brand assets
tests/fixtures                 Shared test layouts every engine must pass
docs                           Documentation site: Home, How it works, Spec
build.ps1, eng                 The build: ./build.ps1 builds and tests everything
tests/parity, smoke, bench     Cross-engine and app checks, and the benchmark
```
