# Start at login

Windows starts every program listed under a certain registry key when the user signs in:

```text
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run
```

Each value is a name and a command line. Magnetic Borders uses a value named `MagneticBorders` that holds the quoted path of the installed `MagneticBorders.exe`. The value is the only record of **Start at login**. It is not in `settings.json`, so the file and Windows can never disagree.

Because the key is under the current user, no administrator rights are needed.

Two things write the value:

- The installer's **Start Magnetic Borders when I sign in to Windows** task writes it. An unchecked task leaves an existing value alone.
- The settings app's **Start at login** toggle writes or deletes it at once. The toggle shows whether the value exists, and re-reads it on every poll, so a change made elsewhere shows up. It registers `MagneticBorders.exe` in the folder above the settings app, so it is disabled when that exe is missing, as in a build that is not installed.

The engines never read or write the value. The uninstaller deletes it. See the [settings app spec](../spec/settings-app.md#start-at-login).

```csharp
// StartupEntry.cs
public void SetEnabled(bool enabled)
{
    if (enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key, writable: true);
        key.SetValue(_name, $"\"{_exe}\"", RegistryValueKind.String);
    }
    else
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key, writable: true);
        key?.DeleteValue(_name, throwOnMissingValue: false);
    }
}
```

## Why not a service

A Windows service runs in a separate session and cannot see or hook the user's desktop. A Run entry gives the same always-on behavior and runs in the user's session.
