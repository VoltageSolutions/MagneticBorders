using System.Runtime.Versioning;
using Microsoft.Win32;

namespace MagneticBorders.Settings.Core;

/// <summary>
/// When the user chose Don't show again on the notice for apps running as administrator: the default value of a key
/// under HKEY_CURRENT_USER, as a REG_QWORD of seconds since 1970 (UI-072). The engines read it and stay quiet for 30
/// days after it (ENG-113). Tests pass their own key so they never touch the real one.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ElevatedNoticeDismissal
{
    /// <summary>The key both engines read, under HKEY_CURRENT_USER.</summary>
    public const string NoticeKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\{69557e3a-943d-47b2-862f-fd9a57010d88}";

    private readonly string _key;

    /// <summary>Uses <paramref name="key"/> under HKEY_CURRENT_USER.</summary>
    public ElevatedNoticeDismissal(string key = NoticeKey) => _key = key;

    /// <summary>When Don't show again was chosen, or null when it never was or the value is not a REG_QWORD.</summary>
    public DateTimeOffset? DismissedAt()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key);
        return key?.GetValue(null) is long seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    /// <summary>Records Don't show again at <paramref name="now"/>. Throws IOException, UnauthorizedAccessException, or System.Security.SecurityException when the registry refuses.</summary>
    public void Dismiss(DateTimeOffset now)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_key, writable: true);
        key.SetValue(null, now.ToUnixTimeSeconds(), RegistryValueKind.QWord);
    }
}
