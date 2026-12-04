namespace MagneticBorders.Settings.Core;

/// <summary>The styles of Magnetic attraction (UI-067). A preset sets every Fine-tune value together.</summary>
public enum AttractionStyle
{
    /// <summary>Snap onto edges from the default pull-in distance. The default and the recommended style.</summary>
    Snap,
    /// <summary>Pull-in distance 0: a window stops when its edge reaches another edge (SNAP-045), like macOS.</summary>
    Stop,
    /// <summary>Any other Fine-tune values.</summary>
    Custom,
}

/// <summary>The Fine-tune values of Magnetic attraction: pull-in and breakaway distances in pixels, and the snapping speed in pixels per second.</summary>
public readonly record struct AttractionTuning(int DistancePx, int BreakawayPx, int MaxSpeed);

/// <summary>The values of each preset style, and which style a set of values matches.</summary>
public static class AttractionPresets
{
    /// <summary>The Fine-tune values of a preset style.</summary>
    public static AttractionTuning Values(AttractionStyle style) => style switch
    {
        AttractionStyle.Snap => new(16, 24, 600),
        // Stop at edges has no pull-in, so it needs a longer breakaway for the same push after the window stops.
        AttractionStyle.Stop => new(0, 40, 600),
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Custom has no preset values."),
    };

    /// <summary>The preset these values match, or Custom.</summary>
    public static AttractionStyle Match(AttractionTuning tuning)
    {
        foreach (var style in new[] { AttractionStyle.Snap, AttractionStyle.Stop })
        {
            if (Values(style) == tuning) return style;
        }
        return AttractionStyle.Custom;
    }
}
