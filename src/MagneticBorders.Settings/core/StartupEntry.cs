using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MagneticBorders.Settings.Core;

/// <summary>
/// Whether Magnetic Borders starts at sign-in. Windows' Run entry is the only record of it (UI-070): there is no
/// copy in settings.json, so a reset or unreadable settings file never changes it.
/// </summary>
public interface IStartupEntry
{
    /// <summary>True when the entry can be turned on: the app is installed beside the settings app.</summary>
    bool Available { get; }

    /// <summary>True when the entry exists, whatever path it holds.</summary>
    bool IsEnabled();

    /// <summary>Writes the entry with the app's quoted path, or deletes it. Throws IOException, UnauthorizedAccessException, or System.Security.SecurityException when the registry refuses.</summary>
    void SetEnabled(bool enabled);
}

/// <summary>A startup entry that never exists and cannot be turned on. The default where no real one is given.</summary>
public sealed class NoStartupEntry : IStartupEntry
{
    /// <inheritdoc/>
    public bool Available => false;

    /// <inheritdoc/>
    public bool IsEnabled() => false;

    /// <inheritdoc/>
    public void SetEnabled(bool enabled)
    {
    }
}

/// <summary>
/// The startup entry as a value under a key in HKEY_CURRENT_USER: by default Run\MagneticBorders, holding the quoted
/// path of MagneticBorders.exe in the folder above the settings app (UI-070). Writing HKEY_CURRENT_USER needs no
/// administrator rights. Tests pass their own key so they never touch the real Run entry.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RunKeyStartupEntry : IStartupEntry
{
    /// <summary>The key Windows starts programs from at sign-in, under HKEY_CURRENT_USER.</summary>
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The value name, shared with the installer (INST-018).</summary>
    public const string ValueName = "MagneticBorders";

    /// <summary>The app's file name in an installed or packaged copy.</summary>
    public const string AppExe = "MagneticBorders.exe";

    private readonly string _key;
    private readonly string _name;
    private readonly string _exe;

    /// <summary>Uses the given key and value name, and the app at <paramref name="exe"/>.</summary>
    public RunKeyStartupEntry(string key, string name, string exe)
    {
        _key = key;
        _name = name;
        _exe = exe;
    }

    /// <summary>The real Run entry, for the app found from the settings app's folder.</summary>
    public static RunKeyStartupEntry ForInstalledApp(string settingsFolder) =>
        new(RunKey, ValueName, Path.GetFullPath(Path.Combine(settingsFolder, "..", AppExe)));

    /// <summary>The app the entry starts.</summary>
    public string ExePath => _exe;

    /// <inheritdoc/>
    public bool Available => File.Exists(_exe);

    /// <inheritdoc/>
    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key);
        return key?.GetValue(_name) is not null;
    }

    /// <inheritdoc/>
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
}
