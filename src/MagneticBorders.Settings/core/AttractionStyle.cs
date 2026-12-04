namespace MagneticBorders.Settings.Core;

/// <summary>The styles of Magnetic attraction (UI-067). A preset sets the pull-in and breakaway distances together.</summary>
public enum AttractionStyle
{
    /// <summary>Snap onto edges from the default pull-in distance. The default and the recommended style.</summary>
    Snap,
    /// <summary>Pull-in distance 0: a window stops when its edge reaches another edge (SNAP-045), like macOS.</summary>
    Stop,
    /// <summary>Any other pair of distances.</summary>
    Custom,
}

/// <summary>The distances of each preset style, and which style a pair of distances matches.</summary>
public static class AttractionPresets
{
    /// <summary>Pull-in and breakaway distances in pixels of a preset style.</summary>
    public static (int DistancePx, int BreakawayPx) Values(AttractionStyle style) => style switch
    {
        AttractionStyle.Snap => (16, 24),
        // Stop at edges has no pull-in, so it needs a longer breakaway for the same push after the window stops.
        AttractionStyle.Stop => (0, 40),
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Custom has no preset values."),
    };

    /// <summary>The preset these distances match, or Custom.</summary>
    public static AttractionStyle Match(int distancePx, int breakawayPx)
    {
        foreach (var style in new[] { AttractionStyle.Snap, AttractionStyle.Stop })
        {
            if (Values(style) == (distancePx, breakawayPx)) return style;
        }
        return AttractionStyle.Custom;
    }
}
