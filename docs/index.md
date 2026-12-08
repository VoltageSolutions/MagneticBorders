# Magnetic Borders

<img width="128" align="right" src="./assets/images/logo.png" alt="Magnetic Borders icon">

Magnetic Borders is a small Windows utility made to help with managing window tiling. When two windows touch, you can drag the border between them and both resize together.

Windows Snap resizes snapped windows together when you drag the line between them, but only for its built-in layouts. [FancyZones](https://learn.microsoft.com/en-us/windows/powertoys/fancyzones), included in [Microsoft PowerToys](https://github.com/microsoft/PowerToys), lets you create custom window tile layouts, but each window then resizes on its own. Magnetic Borders adds the missing piece: any windows whose edges touch resize together while you drag one of them.

I built Magnetic Borders to stay out of your way. It doesn't use the modifier keys Shift, Ctrl, Alt, or Win, so utilities like FancyZones and Grab And Move keep working as before.

!!! example "GIF: two docked windows resizing together as I drag the border between them"
    File: `assets/gifs/drag-border.gif`

## Run it

Download the latest release from [GitHub](https://github.com/VoltageSolutions/MagneticBorders/releases) and pick one of two ways to run it:

- **Installer** (`MagneticBorders-<version>-x64-setup.exe`, or `arm64` on Windows on Arm). It installs for your user account without an administrator prompt, adds Start menu entries, and can start Magnetic Borders when you sign in. Uninstall it from **Apps & features**. Your settings and logs stay unless you choose to remove them.
- **Portable zip** (`MagneticBorders-<version>-x64.zip`). Run the app where it is, or move it to a folder of your choice.

The installers are not signed yet, so Windows SmartScreen may ask before an installer starts.

## Good to know

Windows does not let Magnetic Borders move or resize the windows of apps that run as administrator, such as Device Manager or Task Manager when they run elevated. Those windows do not resize with their neighbors and do not snap when you drag them, but other windows still resize and snap next to them. See [Elevated administrative applications](troubleshooting.md#elevated-administrative-applications).

## Configure it

Magnetic Borders lives in the notification area of your taskbar (the system tray). Click on the magnet icon to access a quick configuration toggle, or select to open the full Settings menu.
