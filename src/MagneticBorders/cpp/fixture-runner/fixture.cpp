// Fixture parser, runner, and checker (pure domain code, no Windows headers).
#include "fixture.hpp"

#include <algorithm>
#include <sstream>
#include <stdexcept>

namespace mb::fixture {
namespace {

[[noreturn]] void fail(const std::string& m) { throw std::runtime_error(m); }

Rect parse_pos_size(const std::string& pos, const std::string& size) {
    int x = 0, y = 0, w = 0, h = 0;
    char c1 = 0, c2 = 0;
    std::istringstream p(pos), s(size);
    if (!(p >> x >> c1 >> y) || c1 != ',') fail("bad position '" + pos + "'");
    if (!(s >> w >> c2 >> h) || (c2 != 'x' && c2 != 'X')) fail("bad size '" + size + "'");
    return {x, y, x + w, y + h};
}

Edge parse_edge(const std::string& s) {
    if (s == "left") return Edge::Left;
    if (s == "right") return Edge::Right;
    if (s == "top") return Edge::Top;
    if (s == "bottom") return Edge::Bottom;
    fail("bad edge '" + s + "'");
}

const NamedWin* find_win(const Fixture& f, const std::string& name) {
    const auto it = std::ranges::find(f.windows, name, &NamedWin::name);
    return it == f.windows.end() ? nullptr : &*it;
}

bool parse_switch(const std::string& v, const std::string& line) {
    if (v == "on") return true;
    if (v == "off") return false;
    fail("expected 'on' or 'off' in: " + line);
}

std::string rect_str(const Rect& r) {
    return std::to_string(r.l) + "," + std::to_string(r.t) + " " + std::to_string(r.width()) + "x" +
           std::to_string(r.height());
}

}  // namespace

Fixture parse(std::string_view text) {
    Fixture f;
    std::istringstream in{std::string(text)};
    std::string line;
    while (std::getline(in, line)) {
        if (const auto hash = line.find('#'); hash != std::string::npos) line.erase(hash);
        std::istringstream ls(line);
        std::vector<std::string> tok;
        for (std::string t; ls >> t;) tok.push_back(t);
        if (tok.empty()) continue;
        const auto& k = tok[0];
        if (k == "tolerance" && tok.size() == 2) {
            f.tolerance = std::stoi(tok[1]);
        } else if (k == "workarea" && tok.size() == 3) {
            f.work_area = parse_pos_size(tok[1], tok[2]);
        } else if (k == "win" && (tok.size() == 4 || tok.size() == 6)) {
            NamedWin w{tok[1], {}};
            w.info.id = f.windows.size() + 1;
            w.info.frame = parse_pos_size(tok[2], tok[3]);
            if (tok.size() == 6) {
                if (tok[4] != "min") fail("expected 'min' in: " + line);
                const Rect m = parse_pos_size("0,0", tok[5]);
                w.info.min_w = m.width();
                w.info.min_h = m.height();
            }
            f.windows.push_back(std::move(w));
        } else if (k == "drag" && tok.size() == 4) {
            f.drag_name = tok[1];
            f.drag_edge = parse_edge(tok[2]);
            f.drag_delta = std::stoi(tok[3]);
        } else if (k == "expect" && tok.size() == 3 && tok[1] == "clamp") {
            f.expect_clamp = std::stoi(tok[2]);
        } else if (k == "expect" && tok.size() == 4) {
            f.expects.emplace_back(tok[1], parse_pos_size(tok[2], tok[3]));
        } else if (k == "attraction" && tok.size() % 2 == 1 && tok.size() > 1) {
            for (std::size_t i = 1; i < tok.size(); i += 2) {
                const auto& key = tok[i];
                const auto& v = tok[i + 1];
                if (key == "distance") {
                    f.attraction.pull_in = std::stoi(v);
                } else if (key == "breakaway") {
                    f.attraction.breakaway = std::stoi(v);
                } else if (key == "speed") {
                    f.attraction.max_speed = std::stoi(v);
                } else if (key == "screen") {
                    f.attraction.screen_edges = parse_switch(v, line);
                } else if (key == "windows") {
                    f.attraction.windows = parse_switch(v, line);
                } else {
                    fail("bad attraction setting '" + key + "'");
                }
            }
        } else if (k == "move" && tok.size() == 2) {
            f.attract_name = tok[1];
            f.resize = false;
        } else if (k == "resize" && (tok.size() == 3 || tok.size() == 4)) {
            f.attract_name = tok[1];
            f.resize = true;
            for (std::size_t i = 2; i < tok.size(); ++i)
                f.resize_edges.at(static_cast<std::size_t>(parse_edge(tok[i]))) = true;
        } else if (k == "step" && tok.size() == 7 && tok[4] == "->") {
            f.steps.push_back({static_cast<std::uint64_t>(std::stoull(tok[1])),
                               parse_pos_size(tok[2], tok[3]), parse_pos_size(tok[5], tok[6])});
        } else if (k == "drop" && tok.size() == 4 && tok[1] == "->") {
            f.drop = parse_pos_size(tok[2], tok[3]);
        } else {
            fail("cannot parse line: " + line);
        }
    }
    if (f.is_attraction() == !f.drag_name.empty())
        fail("a fixture needs either a drag line or a move or resize line");
    if (f.is_attraction() && f.steps.empty()) fail("an attraction fixture needs a step line");
    if (f.drop && f.resize) fail("a drop line goes with a move, not a resize");
    if (!f.is_attraction() && (!f.steps.empty() || f.drop))
        fail("step and drop lines go with a move or resize line");
    return f;
}

namespace {

// An attraction like the drag controller builds at the start (SNAP-030 to SNAP-038, SNAP-090 to SNAP-093): the
// other windows as targets, each partly covered by the windows listed before it (z-order, top first), and the
// sides of the work area.
Attraction start_attraction(const Fixture& f, const NamedWin& moved) {
    AttractionConfig cfg = f.attraction;
    if (f.resize) {
        cfg.edges = f.resize_edges;
        cfg.min_w = moved.info.min_w;
        cfg.min_h = moved.info.min_h;
    }
    std::vector<TargetWindow> targets;
    for (const auto& w : f.windows) {
        if (w.info.id == moved.info.id) continue;
        std::vector<Rect> above;
        for (const auto& a : f.windows) {
            if (a.info.id == w.info.id) break;
            if (a.info.id != moved.info.id) above.push_back(a.info.frame);
        }
        targets.push_back(make_target(w.info.frame, above));
    }
    const std::vector<Rect> areas{f.work_area};
    Attraction a(cfg, std::move(targets), f.work_area, screen_side_targets(f.work_area, areas));
    if (f.resize) a.block_start(moved.info.frame);  // SNAP-092
    return a;
}

Outcome run_attraction(const Fixture& f) {
    const auto* moved = find_win(f, f.attract_name);
    if (!moved) fail("unknown window '" + f.attract_name + "'");
    Outcome out;
    Attraction a = start_attraction(f, *moved);
    for (const Step& s : f.steps) out.held.push_back(a.update(s.free, s.t));
    if (f.drop) {
        // SNAP-082: the attraction as it was at the start, given the last free frame once.
        Attraction fresh = start_attraction(f, *moved);
        out.dropped = fresh.update(f.steps.back().free, f.steps.back().t);
    }
    return out;
}

}  // namespace

Outcome run(const Fixture& f) {
    if (f.is_attraction()) return run_attraction(f);
    const auto* dragged = find_win(f, f.drag_name);
    if (!dragged) fail("unknown drag window '" + f.drag_name + "'");

    std::vector<WinInfo> infos;
    infos.reserve(f.windows.size());
    for (const auto& w : f.windows) infos.push_back(w.info);

    Outcome out;
    const int x = edge_coord(dragged->info.frame, f.drag_edge);
    const int target = x + f.drag_delta;
    int final_pos = target;
    std::vector<Move> moves;
    if (auto seam = build_seam(infos, dragged->info.id, f.drag_edge, f.work_area, {f.tolerance})) {
        Plan plan = propagate(*seam, target);
        final_pos = plan.clamped_pos;
        moves = std::move(plan.moves);
    }
    out.clamp = final_pos;  // rule 3: the final dragged edge, with or without a seam
    moves.push_back({dragged->info.id, with_edge(dragged->info.frame, f.drag_edge, final_pos)});

    for (const auto& w : f.windows) {
        Rect r = w.info.frame;
        if (const auto it = std::ranges::find(moves, w.info.id, &Move::id); it != moves.end())
            r = it->frame;
        out.finals.emplace_back(w.name, r);
    }
    std::ranges::sort(out.finals, {}, &std::pair<std::string, Rect>::first);
    return out;
}

std::string check(const Fixture& f, const Outcome& o) {
    if (f.is_attraction()) {
        for (std::size_t i = 0; i < f.steps.size(); ++i) {
            if (!(o.held.at(i) == f.steps[i].held))
                return "step " + std::to_string(f.steps[i].t) + ": expected " +
                       rect_str(f.steps[i].held) + " got " + rect_str(o.held.at(i));
        }
        if (f.drop && !(o.dropped == f.drop))
            return "drop: expected " + rect_str(*f.drop) + " got " +
                   (o.dropped ? rect_str(*o.dropped) : std::string("nothing"));
        return {};
    }
    for (const auto& [name, want] : f.expects) {
        const auto it = std::ranges::find(o.finals, name, &std::pair<std::string, Rect>::first);
        if (it == o.finals.end()) return "expect names unknown window " + name;
        if (!(it->second == want))
            return name + ": expected " + rect_str(want) + " got " + rect_str(it->second);
    }
    for (const auto& w : f.windows) {
        const bool named =
            std::ranges::any_of(f.expects, [&](const auto& e) { return e.first == w.name; });
        if (named) continue;
        const auto it = std::ranges::find(o.finals, w.name, &std::pair<std::string, Rect>::first);
        if (!(it->second == w.info.frame))
            return w.name + ": expected unchanged " + rect_str(w.info.frame) + " got " +
                   rect_str(it->second);
    }
    if (f.expect_clamp && o.clamp != *f.expect_clamp)
        return "clamp: expected " + std::to_string(*f.expect_clamp) + " got " +
               std::to_string(o.clamp);
    return {};
}

std::string format(const Fixture& f, const Outcome& o) {
    std::string s;
    if (f.is_attraction()) {
        for (std::size_t i = 0; i < o.held.size(); ++i)
            s += "step " + std::to_string(f.steps.at(i).t) + " " + rect_str(o.held[i]) + "\n";
        if (o.dropped) s += "drop " + rect_str(*o.dropped) + "\n";
        return s;
    }
    for (const auto& [name, r] : o.finals) s += name + " " + rect_str(r) + "\n";
    return s;
}

}  // namespace mb::fixture
