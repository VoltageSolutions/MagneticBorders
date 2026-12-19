using System.Text.Json.Nodes;

namespace MagneticBorders.Settings.Core;

/// <summary>How the tray flyout paints its background (JSON "ui.flyout_backdrop": "translucent" or "solid").</summary>
public enum FlyoutBackdrop
{
    /// <summary>Acrylic, as the Windows 11 quick settings flyouts (JSON "translucent"). The default.</summary>
    Translucent,
    /// <summary>The theme's opaque background colour (JSON "solid").</summary>
    Solid,
}

/// <summary>
/// Typed view of settings.json (schema 1), shared by the engines and this app. Unknown keys are not held here;
/// they stay in the JSON file and SettingsStore preserves them on save. A plain data class with no
/// threading of its own; SettingsViewModel and SettingsStore hand copies around.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Upper bound in pixels for both detection zones.</summary>
    public const int MaxZone = 64;
    /// <summary>Upper bound in pixels for the breakaway distance.</summary>
    public const int MaxBreakaway = 128;
    /// <summary>Lower bound of the snapping speed in pixels per second.</summary>
    public const int MinSpeed = 100;
    /// <summary>Upper bound of the snapping speed in pixels per second.</summary>
    public const int MaxSpeed = 5000;

    /// <summary>Master switch (JSON "enabled").</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Magnetic coupling on or off (JSON "coupling.enabled").</summary>
    public bool CouplingEnabled { get; set; } = true;
    /// <summary>Coupling detection zone in pixels (JSON "coupling.tolerance_px"), 0 to MaxZone.</summary>
    public int CouplingTolerancePx { get; set; } = 12;
    /// <summary>Magnetic attraction on or off (JSON "attraction.enabled").</summary>
    public bool AttractionEnabled { get; set; } = true;
    /// <summary>Pull-in distance in pixels (JSON "attraction.distance_px"), 0 to MaxZone.</summary>
    public int AttractionDistancePx { get; set; } = 16;
    /// <summary>Breakaway distance in pixels (JSON "attraction.breakaway_px"), 0 to MaxBreakaway.</summary>
    public int AttractionBreakawayPx { get; set; } = 24;
    /// <summary>Snapping speed in pixels per second (JSON "attraction.max_speed"), MinSpeed to MaxSpeed.</summary>
    public int AttractionMaxSpeed { get; set; } = 600;
    /// <summary>Snap to screen edges (JSON "attraction.screen_edges").</summary>
    public bool AttractionScreenEdges { get; set; } = true;
    /// <summary>Snap to other windows (JSON "attraction.windows").</summary>
    public bool AttractionWindows { get; set; } = true;
    /// <summary>Snap windows moved or resized with PowerToys Grab And Move when they are dropped (JSON "attraction.grab_and_move").</summary>
    public bool AttractionGrabAndMove { get; set; }
    /// <summary>The last custom Fine-tune values (JSON "attraction.custom"), or null when none were set (UI-068, CFG-025).</summary>
    public AttractionTuning? AttractionCustom { get; set; }
    /// <summary>Executable names whose windows never couple (JSON "excluded_apps").</summary>
    public List<string> ExcludedApps { get; set; } = new();
    /// <summary>Flyout background (JSON "ui.flyout_backdrop").</summary>
    public FlyoutBackdrop FlyoutBackdrop { get; set; } = FlyoutBackdrop.Translucent;
    /// <summary>Detailed logging in Magnetic Borders (JSON "logging.verbose").</summary>
    public bool LoggingVerbose { get; set; }
    /// <summary>Warn when Magnetic Borders cannot move a window of an app running as administrator (JSON "warnings.elevated_apps").</summary>
    public bool WarnElevatedApps { get; set; } = true;

    /// <summary>The schema version this build writes.</summary>
    public const int Schema = 1;

    /// <summary>The "schema" number of a settings object, or null when it is missing or not an integer.</summary>
    public static int? SchemaOf(JsonObject root)
    {
        try { return root["schema"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>JSON value of "ui.flyout_backdrop" for a backdrop.</summary>
    public static string BackdropToJson(FlyoutBackdrop b) => b == FlyoutBackdrop.Solid ? "solid" : "translucent";

    /// <summary>Parses "ui.flyout_backdrop"; anything but "solid" or "translucent" (case-insensitive) is the default, translucent.</summary>
    public static FlyoutBackdrop BackdropFromJson(string? v) =>
        string.Equals(v, "solid", StringComparison.OrdinalIgnoreCase) ? FlyoutBackdrop.Solid : FlyoutBackdrop.Translucent;

    /// <summary>Copy that does not share the ExcludedApps list.</summary>
    public AppSettings Clone()
    {
        var c = (AppSettings)MemberwiseClone();
        c.ExcludedApps = new List<string>(ExcludedApps);
        return c;
    }

    /// <summary>Limits a detection zone to 0 through MaxZone.</summary>
    public static int ClampZone(int v) => Math.Clamp(v, 0, MaxZone);

    /// <summary>Limits a breakaway distance to 0 through MaxBreakaway.</summary>
    public static int ClampBreakaway(int v) => Math.Clamp(v, 0, MaxBreakaway);

    /// <summary>Limits a snapping speed to MinSpeed through MaxSpeed.</summary>
    public static int ClampSpeed(int v) => Math.Clamp(v, MinSpeed, MaxSpeed);

    /// <summary>Reads known keys from a JSON object; anything missing or of the wrong type falls back to the default.</summary>
    public static AppSettings FromJson(JsonObject? root)
    {
        var s = new AppSettings();
        if (root is null) return s;
        s.Enabled = Bool(root["enabled"], s.Enabled);
        if (root["coupling"] is JsonObject g)
        {
            s.CouplingEnabled = Bool(g["enabled"], s.CouplingEnabled);
            s.CouplingTolerancePx = ClampZone(Int(g["tolerance_px"], s.CouplingTolerancePx));
        }
        if (root["attraction"] is JsonObject n)
        {
            s.AttractionEnabled = Bool(n["enabled"], s.AttractionEnabled);
            s.AttractionDistancePx = ClampZone(Int(n["distance_px"], s.AttractionDistancePx));
            s.AttractionBreakawayPx = ClampBreakaway(Int(n["breakaway_px"], s.AttractionBreakawayPx));
            s.AttractionMaxSpeed = ClampSpeed(Int(n["max_speed"], s.AttractionMaxSpeed));
            s.AttractionScreenEdges = Bool(n["screen_edges"], s.AttractionScreenEdges);
            s.AttractionWindows = Bool(n["windows"], s.AttractionWindows);
            s.AttractionGrabAndMove = Bool(n["grab_and_move"], s.AttractionGrabAndMove);
            if (n["custom"] is JsonObject c)
            {
                var d = Int(c["distance_px"], -1);
                var b = Int(c["breakaway_px"], -1);
                var v = Int(c["max_speed"], -1);
                if (d >= 0 && b >= 0 && v >= 0) s.AttractionCustom = new(ClampZone(d), ClampBreakaway(b), ClampSpeed(v));
            }
        }
        if (root["ui"] is JsonObject ui)
        {
            string? b = null;
            try { b = ui["flyout_backdrop"] is JsonValue bv && bv.TryGetValue<string>(out var bs) ? bs : null; }
            catch (InvalidOperationException) { b = null; }
            s.FlyoutBackdrop = BackdropFromJson(b);
        }
        if (root["logging"] is JsonObject lg) s.LoggingVerbose = Bool(lg["verbose"], s.LoggingVerbose);
        if (root["warnings"] is JsonObject w) s.WarnElevatedApps = Bool(w["elevated_apps"], s.WarnElevatedApps);
        if (root["excluded_apps"] is JsonArray arr)
        {
            s.ExcludedApps.Clear();
            foreach (var item in arr)
            {
                try
                {
                    var v = item?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(v)) s.ExcludedApps.Add(v.Trim());
                }
                catch (InvalidOperationException) { continue; }
            }
        }
        return s;
    }

    /// <summary>Writes known keys into <paramref name="root"/>, leaving every other key untouched.</summary>
    public void WriteTo(JsonObject root)
    {
        // A file from a newer version keeps its schema number (UI-064).
        if (SchemaOf(root) is not > Schema) root["schema"] = Schema;
        root["enabled"] = Enabled;
        root["coupling"] = Merge(root["coupling"], ("enabled", CouplingEnabled), ("tolerance_px", ClampZone(CouplingTolerancePx)));
        root["attraction"] = Merge(
            root["attraction"],
            ("enabled", AttractionEnabled),
            ("distance_px", ClampZone(AttractionDistancePx)),
            ("breakaway_px", ClampBreakaway(AttractionBreakawayPx)),
            ("max_speed", ClampSpeed(AttractionMaxSpeed)),
            ("screen_edges", AttractionScreenEdges),
            ("windows", AttractionWindows),
            ("grab_and_move", AttractionGrabAndMove));
        if (AttractionCustom is AttractionTuning c && root["attraction"] is JsonObject attraction)
        {
            attraction["custom"] = Merge(
                attraction["custom"],
                ("distance_px", ClampZone(c.DistancePx)),
                ("breakaway_px", ClampBreakaway(c.BreakawayPx)),
                ("max_speed", ClampSpeed(c.MaxSpeed)));
        }
        var arr = new JsonArray();
        foreach (var a in ExcludedApps) arr.Add((JsonNode?)JsonValue.Create(a));
        root["excluded_apps"] = arr;
        root["ui"] = Merge(root["ui"], ("flyout_backdrop", BackdropToJson(FlyoutBackdrop)));
        root["logging"] = Merge(root["logging"], ("verbose", LoggingVerbose));
        root["warnings"] = Merge(root["warnings"], ("elevated_apps", WarnElevatedApps));
    }

    /// <summary>Returns a copy of an existing JSON object (or a new one) with the given bool, int, and string keys set, so sibling unknown keys survive.</summary>
    private static JsonObject Merge(JsonNode? existing, params (string Key, object Value)[] values)
    {
        var obj = existing as JsonObject ?? new JsonObject();
        // Detach from the old parent so it can be re-assigned.
        if (existing is JsonObject) obj = (JsonObject)obj.DeepClone();
        foreach (var (k, v) in values)
            obj[k] = v switch { bool b => JsonValue.Create(b), int i => JsonValue.Create(i), string t => JsonValue.Create(t), _ => null };
        return obj;
    }

    /// <summary>Reads a JSON boolean, or the default when absent or of another type.</summary>
    private static bool Bool(JsonNode? n, bool d)
    {
        try { return n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : d; }
        catch (InvalidOperationException) { return d; }
    }

    /// <summary>Reads a JSON number as int (doubles are rounded), or the default when absent or of another type.</summary>
    private static int Int(JsonNode? n, int d)
    {
        try
        {
            if (n is JsonValue v)
            {
                if (v.TryGetValue<int>(out var i)) return i;
                if (v.TryGetValue<double>(out var dd)) return (int)Math.Round(dd, MidpointRounding.AwayFromZero);  // CFG-024
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OverflowException) { return d; }
        return d;
    }
}
