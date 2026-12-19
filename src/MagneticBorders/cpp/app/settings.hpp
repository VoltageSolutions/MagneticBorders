// Settings value type and the pure settings.json parser.
#pragma once
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace mb {

/// Engine settings as stored in settings.json (schema 1). Pure: no file or OS access.
struct Settings {
    /// Master switch (`enabled`).
    bool enabled{true};
    /// Coupling switch (`coupling.enabled`).
    bool coupling_enabled{true};
    /// Coupling tolerance in pixels (`coupling.tolerance_px`).
    int coupling_tolerance_px{12};
    /// Magnetic attraction switch (`attraction.enabled`).
    bool attraction_enabled{true};
    /// Pull-in distance in pixels (`attraction.distance_px`, 0..64).
    int attraction_distance_px{16};
    /// Breakaway distance in pixels (`attraction.breakaway_px`, 0..128).
    int attraction_breakaway_px{24};
    /// Snapping speed limit in pixels per second (`attraction.max_speed`, 100..5000).
    int attraction_max_speed{600};
    /// Work-area sides are targets (`attraction.screen_edges`).
    bool attraction_screen_edges{true};
    /// Other windows are targets (`attraction.windows`).
    bool attraction_windows{true};
    /// Windows moved or resized with PowerToys Grab And Move are put on a line when dropped (`attraction.grab_and_move`).
    bool attraction_grab_and_move{false};
    /// Executable names (UTF-8) of apps never coupled (`excluded_apps`).
    std::vector<std::string> excluded_apps;  // UTF-8
    /// Verbose logging (`logging.verbose`).
    bool logging_verbose{false};
    /// The notice for apps running as administrator (`warnings.elevated_apps`, ENG-112).
    bool warn_elevated_apps{true};

    /// Member-wise equality.
    friend bool operator==(const Settings&, const Settings&) = default;
    /// True when magnetic coupling should act: enabled && coupling_enabled.
    [[nodiscard]] bool coupling_active() const { return enabled && coupling_enabled; }
    /// True when magnetic attraction should act: enabled && attraction_enabled (SNAP-001).
    [[nodiscard]] bool attraction_active() const { return enabled && attraction_enabled; }
};

/// Parses a settings document. Missing or ill-typed keys fall back to defaults; numbers are clamped into the range of their key (CFG-011).
/// Returns nullopt when the text is not a JSON object (the caller keeps the previous settings). Called by the host.
[[nodiscard]] std::optional<Settings> parse_settings(std::string_view text);

/// Returns the settings document with the top-level `enabled` key set to `enabled`, every other key (known or
/// unknown) preserved in order. Empty or whitespace-only text yields a fresh object. Returns nullopt when the text
/// is not a JSON object (the caller must not overwrite the file). Pure: the host does the atomic file write.
[[nodiscard]] std::optional<std::string> with_enabled(std::string_view text, bool enabled);

}  // namespace mb
