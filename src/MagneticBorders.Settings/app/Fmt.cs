using System.Globalization;
using MagneticBorders.Settings.Core;
using Microsoft.UI.Xaml;
using Microsoft.Windows.ApplicationModel.Resources;

namespace MagneticBorders.Settings;

/// <summary>
/// Looks up localized strings from Strings/en-US/Resources.resw and formats them for display. The Format methods
/// are called from XAML as x:Bind function bindings (for example local:Fmt.Px(...)); code uses Get. UI thread only.
/// </summary>
public static class Fmt
{
    /// <summary>Resource loader for the default resource map (Resources.resw).</summary>
    private static readonly ResourceLoader Loader = new();

    /// <summary>Localized string for a resource key without a control suffix, for example "WindowTitle".</summary>
    public static string Get(string key) => Loader.GetString(key);

    /// <summary>Localized composite format filled with the arguments.</summary>
    private static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>Opacity for a label whose control is disabled (0.4) or enabled (1), so text greys out like the control beside it.</summary>
    public static double Dim(bool enabled) => enabled ? 1.0 : 0.4;
    /// <summary>Formats a slider value as whole pixels, for example "12 px".</summary>
    public static string Px(double v) => F("PixelsFormat", (int)Math.Round(v));
    /// <summary>Formats a slider value as whole pixels per second, for example "600 px/s".</summary>
    public static string Speed(double v) => F("SpeedFormat", (int)Math.Round(v));
    /// <summary>Drag counters as text, or the placeholder when Magnetic Borders is not running.</summary>
    public static string Drags(EngineStatus? s) => s is null ? Get("NoValue") : F("DragsFormat", s.Drags, s.CoupledDrags);
    /// <summary>One-line status of the flyout header: "Running · N coupled drags" or "Not running".</summary>
    public static string StatusLine(EngineStatus? s) => s is null ? Get("StatusNotRunning") : F("StatusRunning", s.CoupledDrags);
    /// <summary>Description of the status card: "Version x.y.z" or "Not running".</summary>
    public static string Summary(EngineStatus? s) => s is null ? Get("StatusNotRunning") : Version(s.Version);
    /// <summary>Message of the banner shown while settings.json cannot be read, with the reason.</summary>
    public static string FileUnreadable(string? reason) => F("FileUnreadableFormat", reason ?? "");
    /// <summary>Message of the banner shown while saves fail, with the reason.</summary>
    public static string SaveFailed(string? reason) => F("SaveFailedFormat", reason ?? "");
    /// <summary>Visible when true, collapsed when false.</summary>
    public static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>"Version x.y.z" line of the About card.</summary>
    public static string Version(string version) => F("VersionFormat", version);
}
