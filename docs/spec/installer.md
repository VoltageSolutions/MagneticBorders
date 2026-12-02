# Installer

The installer is a setup wizard for the current user, built with [Inno Setup](https://jrsoftware.org/isinfo.php) from `eng/installer/MagneticBorders.iss`. It installs the C++ build and the settings app, one installer per architecture, for the current user only. There is no machine-wide installer. The Rust build is not installed this way. The zip files stay available beside the installers.

## Builds

| ID | Rule |
|---|---|
| INST-001 | A release must carry `MagneticBorders-<version>-x64-setup.exe` and `MagneticBorders-<version>-arm64-setup.exe`, both listed in `SHA256SUMS.txt`. |
| INST-002 | Every pull request build must upload both installers as artifacts named after the file, with the version label `<version>-pr<number>-<short sha>`, and must install, upgrade, and uninstall each one on a runner of its architecture (`tests/installer/installer-smoke.ps1`). |
| INST-003 | An installer must hold the layout of the release zip: `MagneticBorders.exe`, `settings\`, and `LICENSE`. |
| INST-004 | The ARM64 installer must install only on Windows on Arm. The x64 installer must also install there. |
| INST-005 | The x64 installer on Windows on Arm must recommend the ARM64 installer and let the user continue. A silent install continues. |
| INST-006 | Installers are not signed yet. |

## Install

| ID | Rule |
|---|---|
| INST-010 | The installer must not ask for administrator rights, and must install for the current user only. |
| INST-011 | The default folder must be `%LOCALAPPDATA%\MagneticBorders`, the folder that also holds the settings and logs. An upgrade must reuse the folder of the earlier install. |
| INST-012 | The wizard must show, in order, the license, the folder, the tasks, and a finish page with **Launch Magnetic Borders**. The license page must have no accept or decline choice. It must say that installing accepts the terms, and offer **Next**. |
| INST-013 | The tasks must be **Start Magnetic Borders when I sign in to Windows** and **Create a desktop shortcut**, both off by default. The startup task must be on when the earlier install had a startup entry. |
| INST-014 | The installer must add a Start menu entry for Magnetic Borders and one for its settings app. |
| INST-015 | The installer must run on Windows 10 version 1809 and later, and on Windows 11. |
| INST-016 | An install over a running Magnetic Borders must close it first: ask the engine to quit over the pipe (PIPE-014), close the settings app, wait up to 8 seconds, and end the processes of an installed copy that are still running. |
| INST-017 | An upgrade must remove files of the settings app that the new version does not have. |
| INST-018 | The startup task must set `start_at_login` to `true` in `settings.json`, keep every other key, create the file with `"schema": 1` when it is missing, and leave an unreadable file alone. It must never write the Run key, which the running engine owns (CFG-034), and an unchecked task must never set `start_at_login` to `false`. |
| INST-019 | The installer must register an uninstall entry in **Apps & features** named `Magnetic Borders`, with the version, publisher, and links in their own fields, not in the name. An installer with the same `AppId` must upgrade that install in place, whether it is a preview or a release build. |

## Earlier installs

| ID | Rule |
|---|---|
| INST-020 | When an earlier install exists, the installer must compare versions on major, minor, and patch only. Build labels such as `-pr42-f3ec319` must not count. |
| INST-021 | The first wizard page must say which of three things Setup is about to do: upgrade to a newer version, overwrite the same release, or replace a newer version with an older one. The text must name both full versions. |
| INST-022 | Before replacing a newer version with an older one, the installer must ask for confirmation, with **No** as the default. A silent install must stop unless it gets `/ALLOWDOWNGRADE`. |
| INST-023 | A version the installer cannot read must not stop the install or show a message. |

## Uninstall

| ID | Rule |
|---|---|
| INST-030 | The uninstaller must close Magnetic Borders the way INST-016 describes, then remove the program files, the shortcuts, and the uninstall entry. It must remove only files the installer put there, because the program folder also holds settings and logs. |
| INST-031 | The uninstaller must delete `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MagneticBorders`. |
| INST-032 | The uninstaller must keep `%LOCALAPPDATA%\MagneticBorders` (settings and logs) unless the user chooses to remove it. The prompt must default to keeping it. |
| INST-033 | A silent uninstall must keep the data folder unless it gets `/PURGEDATA`. |

## Command line

The installer takes the standard Inno Setup switches. The ones that matter:

| Switch | Effect |
|---|---|
| `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` | Installs without any window or prompt. |
| `/DIR="<folder>"` | Installs into that folder. |
| `/TASKS="startup,desktopicon"` | Selects tasks. |
| `/LOG="<file>"` | Writes a log of the install. |
| `/PURGEDATA` | To the uninstaller: also removes settings and logs. |
| `/ALLOWDOWNGRADE` | Lets a silent install replace a newer version with an older one. |

## Text

The wizard is English only. Its strings are in the `[CustomMessages]` section of the script, so they can be translated there later (see [Localization](localization.md)).
