// Fixture model and API for `.layout` test files (parse, run, check, format).
#pragma once
#include <array>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include "core/attraction.hpp"
#include "core/seam.hpp"

namespace mb::fixture {

/// A window in a fixture, addressed by name.
struct NamedWin {
    /// Name used by `drag` and `expect` lines.
    std::string name;
    /// Domain info (id, frame, minimum size).
    WinInfo info;
};

/// One step of an attraction fixture: the time, where Windows puts the window, and where the attraction holds it.
struct Step {
    /// Milliseconds since the drag started.
    std::uint64_t t{0};
    /// The free frame: where Windows puts the window.
    Rect free{};
    /// The expected held frame.
    Rect held{};
};

/// One parsed `.layout` case: layout, then either a coupling drag or an attraction move or resize, and expectations.
struct Fixture {
    /// Coupling tolerance in pixels.
    int tolerance{12};
    /// Work area; defaults to a huge rectangle so no edge is a screen border.
    Rect work_area{-100000, -100000, 100000, 100000};
    /// Windows in file order; ids are 1-based indices.
    std::vector<NamedWin> windows;  // ids are 1-based indices
    /// Name of the dragged window.
    std::string drag_name;
    /// Dragged edge.
    Edge drag_edge{Edge::Right};
    /// Pixels the edge moves (signed).
    int drag_delta{0};
    /// Expected final frames by window name.
    std::vector<std::pair<std::string, Rect>> expects;
    /// Expected clamped edge position, if given.
    std::optional<int> expect_clamp;

    /// Attraction tunables from the `attraction` line (defaults otherwise).
    AttractionConfig attraction;
    /// Name of the window an attraction fixture moves or resizes; empty for a coupling fixture.
    std::string attract_name;
    /// True for `resize`, false for `move`.
    bool resize{false};
    /// The grabbed edges of a resize, indexed by Edge.
    std::array<bool, 4> resize_edges{false, false, false, false};
    /// The steps of an attraction fixture, in order.
    std::vector<Step> steps;
    /// The expected frame of the release snap, if given.
    std::optional<Rect> drop;

    /// True for an attraction fixture (a `move` or `resize` line).
    [[nodiscard]] bool is_attraction() const { return !attract_name.empty(); }
};

/// Result of running a fixture.
struct Outcome {
    /// Final frame of every window, sorted by name.
    std::vector<std::pair<std::string, Rect>> finals;  // sorted by name
    /// Final position of the dragged edge: the clamped position, or the unclamped one when no seam was built.
    int clamp{0};
    /// Attraction fixtures: the held frame after each step.
    std::vector<Rect> held;
    /// Attraction fixtures: where the release snap puts the window, when the fixture has a `drop` line.
    std::optional<Rect> dropped;
};

/// Parses fixture text; throws std::runtime_error on a bad line.
Fixture parse(std::string_view text);  // throws std::runtime_error
/// Coupling fixtures: runs build_seam and propagate and moves the dragged window to the clamped position. Attraction
/// fixtures: puts every step through one attraction, and the last free frame through a new one for `drop`.
Outcome run(const Fixture& f);
/// Compares the outcome with the expectations (unnamed windows must be unchanged). Returns an empty string on pass,
/// otherwise a failure message.
std::string check(const Fixture& f, const Outcome& o);  // empty == pass
/// Formats the result: one `name x,y WxH` line per window for a coupling fixture; one `step t x,y WxH` line per step
/// and a `drop x,y WxH` line for an attraction fixture.
std::string format(const Fixture& f, const Outcome& o);

}  // namespace mb::fixture
