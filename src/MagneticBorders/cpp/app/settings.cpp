// parse_settings implementation (BOM tolerant, clamped, type-checked).
#include "settings.hpp"

#include <algorithm>
#include <cmath>

#include <nlohmann/json.hpp>

namespace mb {
namespace {
using nlohmann::json;

bool get_bool(const json& o, const char* key, bool def) {
    const auto it = o.find(key);
    return it != o.end() && it->is_boolean() ? it->get<bool>() : def;
}

int get_int(const json& o, const char* key, int def, int lo, int hi) {
    const auto it = o.find(key);
    if (it == o.end() || !it->is_number()) return def;
    const double v = std::round(it->get<double>());  // CFG-024: halves away from zero
    return static_cast<int>(std::clamp(v, static_cast<double>(lo), static_cast<double>(hi)));
}

const json* get_obj(const json& o, const char* key) {
    const auto it = o.find(key);
    return it != o.end() && it->is_object() ? &*it : nullptr;
}
}  // namespace

std::optional<Settings> parse_settings(std::string_view text) {
    // Tolerate a UTF-8 BOM.
    if (text.starts_with("\xEF\xBB\xBF")) text.remove_prefix(3);
    const json doc = json::parse(text.begin(), text.end(), nullptr, false);
    if (doc.is_discarded() || !doc.is_object()) return std::nullopt;

    Settings s;
    s.enabled = get_bool(doc, "enabled", s.enabled);
    if (const json* g = get_obj(doc, "coupling")) {
        s.coupling_enabled = get_bool(*g, "enabled", s.coupling_enabled);
        s.coupling_tolerance_px = get_int(*g, "tolerance_px", s.coupling_tolerance_px, 0, 64);
    }
    if (const json* sn = get_obj(doc, "attraction")) {
        s.attraction_enabled = get_bool(*sn, "enabled", s.attraction_enabled);
        s.attraction_distance_px = get_int(*sn, "distance_px", s.attraction_distance_px, 0, 64);
        s.attraction_breakaway_px = get_int(*sn, "breakaway_px", s.attraction_breakaway_px, 0, 128);
        s.attraction_max_speed = get_int(*sn, "max_speed", s.attraction_max_speed, 100, 5000);
        s.attraction_screen_edges = get_bool(*sn, "screen_edges", s.attraction_screen_edges);
        s.attraction_windows = get_bool(*sn, "windows", s.attraction_windows);
        s.attraction_grab_and_move = get_bool(*sn, "grab_and_move", s.attraction_grab_and_move);
    }
    if (const json* wn = get_obj(doc, "warnings")) {
        s.warn_elevated_apps = get_bool(*wn, "elevated_apps", s.warn_elevated_apps);
    }
    if (const json* lg = get_obj(doc, "logging")) {
        s.logging_verbose = get_bool(*lg, "verbose", s.logging_verbose);
    }
    if (const auto it = doc.find("excluded_apps"); it != doc.end() && it->is_array()) {
        for (const auto& e : *it)
            if (e.is_string() && !e.get<std::string>().empty())
                s.excluded_apps.push_back(e.get<std::string>());
    }
    return s;
}

std::optional<std::string> with_enabled(std::string_view text, bool enabled) {
    using nlohmann::ordered_json;
    if (text.starts_with("\xEF\xBB\xBF")) text.remove_prefix(3);
    ordered_json doc = ordered_json::object();
    if (text.find_first_not_of(" \t\r\n") != std::string_view::npos) {
        doc = ordered_json::parse(text.begin(), text.end(), nullptr, false);
        if (doc.is_discarded() || !doc.is_object()) return std::nullopt;
    }
    doc["enabled"] = enabled;
    return doc.dump(2) + "\n";
}

}  // namespace mb
