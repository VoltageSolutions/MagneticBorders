// DragController implementation: classification, throttled apply, minimum-size learning, settle, and verify passes.
#include "drag_controller.hpp"

#include <algorithm>
#include <cmath>
#include <span>

#include "diagnostics.hpp"

namespace mb {
namespace {
constexpr std::uint64_t kThrottleMs = 8;
constexpr unsigned kSettleMs = 150;
// SNAP-078: how long a pointer-held move may go without a location report before the window position is read again.
constexpr unsigned kPointerQuietMs = 50;
constexpr unsigned kVerifyMs = 60;
// SNAP-102: how long the window of a Grab And Move drag must stand still after the overlay is hidden.
constexpr unsigned kToolEndMs = 50;

const char* edge_name(Edge e) {
    switch (e) {
        case Edge::Left: return "left";
        case Edge::Right: return "right";
        case Edge::Top: return "top";
        default: return "bottom";
    }
}

const char* kind_name(TargetKind k) {
    switch (k) {
        case TargetKind::Screen: return "screen";
        case TargetKind::EdgeToEdge: return "edge-to-edge";
        default: return "aligned";
    }
}

std::string size_str(const Rect& r) {
    return std::to_string(r.width()) + "x" + std::to_string(r.height());
}
}  // namespace

DragController::DragController(WindowInventory& inventory, WindowMover& mover, Clock& clock,
                               Timer& timer, Log& log, ControllerOptions options)
    : inventory_(inventory), mover_(mover), clock_(clock), timer_(timer), log_(log),
      opts_(std::move(options)) {}

void DragController::say(const std::string& msg) { say_since(drag_start_ms_, msg); }

void DragController::say_since(std::uint64_t start_ms, const std::string& msg) {
    log_.info("[" + opts_.build_name + " +" + std::to_string(clock_.now_ms() - start_ms) + "ms] " +
              msg);
}

void DragController::on_move_size_start(WindowId id) {
    timer_.cancel_all();
    tool_.reset();  // SNAP-103: a drag run by Windows ends a Grab And Move drag
    seams_.clear();
    requested_.clear();
    verify_pending_ = false;
    pending_ = false;
    last_apply_ms_.reset();
    dragged_ = id;
    drag_start_ms_ = clock_.now_ms();
    stop_pointer();
    attraction_.reset();
    last_held_.reset();
    drag_snaps_ = 0;
    drag_coupling_ = coupling_active_;
    drag_attraction_ = attraction_active_;
    if (!drag_coupling_ && !drag_attraction_) {
        state_ = State::Ignoring;
        return;
    }
    if (notice_ != nullptr) notice_->check(std::span{&id, 1});  // ENG-110: the dragged window
    // SNAP-079: the grip comes from the window and the cursor at the start, before a slow window can fall behind.
    grip_start_.reset();
    if (drag_attraction_ && hook_ != nullptr) {
        const auto frame = inventory_.frame_of(id);
        const auto cursor = hook_->cursor();
        if (frame && cursor) grip_start_ = std::pair{*frame, *cursor};
    }
    snapshot_ = inventory_.snapshot(id);
    for (auto& w : snapshot_.windows) {
        if (const auto it = learned_min_.find(w.id); it != learned_min_.end()) {
            w.min_w = std::max(w.min_w, it->second.first);
            w.min_h = std::max(w.min_h, it->second.second);
        }
    }
    const auto it = std::ranges::find(snapshot_.windows, id, &WinInfo::id);
    if (it == snapshot_.windows.end()) {
        state_ = State::Ignoring;
        return;
    }
    start_frame_ = last_frame_ = it->frame;
    state_ = State::Classifying;
}

bool DragController::classify(const Rect& frame) {
    if (drag_coupling_) ++drags_;  // drags() counts resizes seen by Magnetic coupling

    std::vector<Edge> grabbed;
    if (frame.l != start_frame_.l)
        grabbed.push_back(Edge::Left);
    else if (frame.r != start_frame_.r)
        grabbed.push_back(Edge::Right);
    if (frame.t != start_frame_.t)
        grabbed.push_back(Edge::Top);
    else if (frame.b != start_frame_.b)
        grabbed.push_back(Edge::Bottom);

    const Config cfg{
        static_cast<int>(std::lround(opts_.coupling_tolerance_px * snapshot_.dpi_scale))};
    std::string line = "resize start id=" + std::to_string(dragged_);
    std::vector<Edge> free_edges;
    for (const Edge e : grabbed) {
        // RESIZE-027: an edge without a seam is left to Windows, or to Magnetic attraction (SNAP-090).
        std::optional<Seam> seam =
            drag_coupling_ ? build_seam(snapshot_.windows, dragged_, e, snapshot_.work_area, cfg)
                           : std::nullopt;
        if (!seam.has_value()) {
            free_edges.push_back(e);
            continue;
        }
        Seam& built = seams_.emplace_back(std::move(*seam));
        line += std::string(" ") + edge_name(e) + "=[";
        for (std::size_t i = 0; i < built.members.size(); ++i)
            line += (i > 0 ? "," : "") + std::to_string(built.members[i].id);
        line += "]";
    }
    if (notice_ != nullptr && !seams_.empty()) {
        // ENG-110: a window coupling would move.
        std::vector<WindowId> members;
        for (const Seam& s : seams_)
            for (const SeamMember& m : s.members) members.push_back(m.id);
        notice_->check(members);
    }
    if (drag_attraction_ && !free_edges.empty()) begin_resize_attraction(free_edges);
    if (seams_.empty() && !pointer_) return false;
    if (!seams_.empty()) ++coupled_drags_;
    if (pointer_) {
        line += " attract=";
        for (std::size_t i = 0; i < free_edges.size(); ++i)
            line += std::string(i > 0 ? "," : "") + edge_name(free_edges[i]);
    }
    say(line);
    return true;
}

AttractionConfig DragController::attraction_config(const Snapshot& snapshot) const {
    const double scale = snapshot.dpi_scale;
    const AttractionOptions& o = opts_.attraction;
    AttractionConfig cfg;
    cfg.pull_in = static_cast<int>(std::lround(o.distance_px * scale));
    cfg.breakaway = static_cast<int>(std::lround(o.breakaway_px * scale));
    cfg.max_speed = o.max_speed * scale;
    cfg.screen_edges = o.screen_edges;
    cfg.windows = o.windows;
    return cfg;
}

std::vector<TargetWindow> DragController::attraction_targets(const Snapshot& snapshot,
                                                             WindowId dragged) {
    std::vector<TargetWindow> others;
    for (const auto& w : snapshot.windows) {
        if (w.id == dragged) continue;
        // SNAP-038: only the parts of w that the windows above it leave visible attract. The dragged window moves,
        // so it never counts as covering anything.
        std::vector<Rect> above;
        for (const auto& [id, frame] : snapshot.stack) {
            if (id == w.id) break;
            if (id != dragged) above.push_back(frame);
        }
        others.push_back(make_target(w.frame, above));
    }
    return others;
}

void DragController::begin_resize_attraction(const std::vector<Edge>& edges) {
    if (hook_ == nullptr) return;  // SNAP-094: a resize is only attracted with the pointer hook
    AttractionConfig cfg = attraction_config(snapshot_);
    cfg.edges = {false, false, false, false};
    for (const Edge e : edges) cfg.edges.at(static_cast<std::size_t>(e)) = true;
    // SNAP-093: never hold the window below its minimum size, including minimums learned earlier.
    if (const auto it = std::ranges::find(snapshot_.windows, dragged_, &WinInfo::id);
        it != snapshot_.windows.end()) {
        cfg.min_w = it->min_w;
        cfg.min_h = it->min_h;
    }
    const SideTargets sides = screen_side_targets(snapshot_.work_area, snapshot_.work_areas);
    attraction_.emplace(cfg, attraction_targets(snapshot_, dragged_), snapshot_.work_area, sides);
    attraction_->block_start(start_frame_);  // SNAP-092
    start_pointer();
    attraction_.reset();  // without the hook there is no attraction for a resize
}

DragController::Planned DragController::plan_for(const Rect& frame) const {
    Planned out;
    for (const auto& seam : seams_) {
        const Plan plan = propagate(seam, edge_coord(frame, seam.edge));
        out.clamped.push_back(plan.clamped_pos);
        const bool vertical = is_vertical_line(seam.edge);
        for (const auto& mv : plan.moves) {
            auto it = std::ranges::find(out.moves, mv.id, &Move::id);
            if (it == out.moves.end()) {
                out.moves.push_back(mv);
            } else if (vertical) {
                it->frame.l = mv.frame.l;
                it->frame.r = mv.frame.r;
            } else {
                it->frame.t = mv.frame.t;
                it->frame.b = mv.frame.b;
            }
        }
    }
    return out;
}

void DragController::learn_minimums(const std::vector<Move>& requested,
                                    const std::vector<Move>& applied) {
    for (const auto& a : applied) {
        const auto r = std::ranges::find(requested, a.id, &Move::id);
        if (r == requested.end()) continue;
        const bool wider = a.frame.width() > r->frame.width();
        const bool taller = a.frame.height() > r->frame.height();
        if (!wider && !taller) continue;
        auto& learned = learned_min_.try_emplace(a.id, 1, 1).first->second;
        if (wider) learned.first = std::max(learned.first, a.frame.width());
        if (taller) learned.second = std::max(learned.second, a.frame.height());
        for (auto& seam : seams_) {
            for (auto& m : seam.members) {
                if (m.id != a.id) continue;
                m.min_w = std::max(m.min_w, learned.first);
                m.min_h = std::max(m.min_h, learned.second);
            }
        }
    }
}

void DragController::apply(const std::vector<Move>& moves, bool live) {
    if (moves.empty()) return;
    const auto applied = live ? mover_.apply_live(moves) : mover_.apply(moves);
    pending_ = false;
    for (const auto& m : moves)
        if (m.id != dragged_) requested_[m.id] = m.frame;
    learn_minimums(moves, applied);
}

void DragController::apply_frame(const Rect& frame) {
    // RESIZE-040: the throttle window starts when the batch starts, so a slow batch does not delay the next one.
    last_apply_ms_ = clock_.now_ms();
    const Planned planned = plan_for(frame);
    if (opts_.verbose && !seams_.empty()) {
        std::string line = "apply";
        for (std::size_t i = 0; i < seams_.size(); ++i) {
            line += std::string(" ") + edge_name(seams_[i].edge) + "=" +
                    std::to_string(edge_coord(frame, seams_[i].edge)) +
                    " clamp=" + std::to_string(planned.clamped[i]) +
                    " members=" + std::to_string(seams_[i].members.size());
        }
        say(line);
    }
    apply(planned.moves, true);
}

void DragController::on_location_change(WindowId id) {
    // SNAP-102: wait until the window of an ending Grab And Move drag stops moving.
    if (tool_ && tool_->ending && id == tool_->id) timer_.arm(TimerKind::ToolEnd, kToolEndMs);
    if (id != dragged_ ||
        (state_ != State::Classifying && state_ != State::Resizing && state_ != State::Moving))
        return;
    const auto frame = inventory_.frame_of(id);
    if (!frame) return;
    if (state_ == State::Moving) {
        if (pointer_) {
            observe_pointer(*frame);
            // SNAP-078: when the reports stop, read the window position once more, so a window that landed off its
            // target and then stood still is still seen twice.
            timer_.arm(TimerKind::Settle, kPointerQuietMs);
            return;
        }
        on_move(*frame);
        return;
    }
    last_frame_ = *frame;
    if (state_ == State::Resizing && pointer_) observe_pointer(*frame);  // SNAP-077, SNAP-078

    if (state_ == State::Classifying) {
        if (frame->width() == start_frame_.width() && frame->height() == start_frame_.height()) {
            if (!drag_attraction_) {
                state_ = State::Ignoring;
                return;
            }
            begin_move();
            state_ = State::Moving;
            on_move(*frame);
            return;
        }
        if (!classify(*frame)) {
            state_ = State::Ignoring;
            seams_.clear();
            return;
        }
        state_ = State::Resizing;
    }
    if (seams_.empty()) {
        timer_.arm(TimerKind::Settle, kPointerQuietMs);  // SNAP-078: only attraction runs
        return;
    }

    timer_.arm(TimerKind::Settle, kSettleMs);
    if (last_apply_ms_) {
        const auto elapsed = clock_.now_ms() - *last_apply_ms_;
        if (elapsed < kThrottleMs) {
            pending_frame_ = *frame;
            pending_ = true;
            timer_.arm(TimerKind::Flush,
                       static_cast<unsigned>(kThrottleMs - elapsed));  // trailing flush
            return;
        }
    }
    apply_frame(*frame);
}

void DragController::begin_move() {
    ++move_drags_;
    const SideTargets sides = screen_side_targets(snapshot_.work_area, snapshot_.work_areas);
    attraction_.emplace(attraction_config(snapshot_), attraction_targets(snapshot_, dragged_),
                        snapshot_.work_area, sides);
    start_pointer();
    last_free_ = start_frame_;
    say("move start id=" + std::to_string(dragged_) + (pointer_ ? " pointer" : ""));
}

void DragController::start_pointer() {
    if (hook_ == nullptr || !attraction_) return;
    // SNAP-079: the window and the cursor read at the start of the drag, when available.
    const auto frame =
        grip_start_ ? std::optional{grip_start_->first} : inventory_.frame_of(dragged_);
    if (!frame || !hook_->start(*this)) return;  // SNAP-076: fall back to moving the window back
    const auto cursor = grip_start_ ? std::optional{grip_start_->second} : hook_->cursor();
    if (!cursor) {
        hook_->stop();
        return;
    }
    pointer_.emplace(std::move(*attraction_), *frame, *cursor);
    attraction_.reset();
    hook_live_ = true;
}

void DragController::stop_pointer() {
    if (!pointer_) return;
    if (hook_ != nullptr) hook_->stop();
    hook_live_ = false;
    pointer_.reset();
}

std::optional<Rect> DragController::drop_snap(WindowId id) {
    // SNAP-082: a window that did not follow the cursor, or that was dropped off the line it was held on, is put on a
    // line within the pull-in distance, as if the drag had just reached it.
    if (!pointer_) return std::nullopt;
    const auto frame = inventory_.frame_of(id);
    if (!frame) return std::nullopt;
    const auto held = pointer_->drop(*frame, clock_.now_ms());
    if (held) mover_.apply(std::vector<Move>{{id, *held}});
    return held;
}

void DragController::observe_pointer(const Rect& frame) {
    if (!pointer_ || !hook_live_) return;  // after the button release the cursor is no longer held
    // SNAP-077: learn the grip from where Windows put the window.
    const Observation seen = pointer_->observe(frame);
    if (seen.grip && opts_.verbose)
        log_.debug(drag_diag::pointer_grip_line(seen.grip->before, seen.grip->after));
    // SNAP-078: a held axis that landed off its target moves the cursor, and Windows moves the window onto it.
    if (seen.cursor && hook_ != nullptr) {
        hook_->set_cursor(*seen.cursor);
        if (opts_.verbose)
            log_.debug(drag_diag::pointer_settle_line(*seen.cursor, pointer_->window()));
    }
}

Attraction* DragController::active_attraction() {
    if (pointer_) return &pointer_->attraction();
    return attraction_ ? &*attraction_ : nullptr;
}

std::optional<Point> DragController::on_pointer_move(const Point& proposed) {
    if (!pointer_ || (state_ != State::Moving && state_ != State::Resizing)) return std::nullopt;
    const Point out = pointer_->move(proposed, clock_.now_ms());
    const Rect window = pointer_->window();
    log_snap_events();
    if (out == proposed) return std::nullopt;
    if (opts_.verbose) log_.debug(drag_diag::pointer_hold_line(proposed, out, window));
    return out;
}

void DragController::on_pointer_release(const Point& cursor) {
    if (!pointer_) return;
    if (opts_.verbose) log_.debug(drag_diag::pointer_release_line(cursor, pointer_->cursor()));
    if (hook_ != nullptr) hook_->stop();
    hook_live_ = false;
}

void DragController::log_snap_events() {
    Attraction* attraction = active_attraction();
    if (attraction == nullptr) return;
    for (const AttractionEvent& ev : attraction->take_events()) {
        if (ev.engaged) {
            ++snaps_;
            ++drag_snaps_;
            say(std::string("snap hold ") + edge_name(ev.edge) + "=" + std::to_string(ev.line) +
                " target=" + kind_name(ev.kind) +
                " speed=" + std::to_string(static_cast<int>(std::lround(ev.speed))));
        } else {
            say(std::string("snap release ") + edge_name(ev.edge) + "=" + std::to_string(ev.line) +
                (ev.reason == ReleaseReason::Breakaway ? " reason=breakaway"
                                                       : " reason=target-gone"));
        }
    }
}

void DragController::on_move(const Rect& frame) {
    if (!attraction_) return;
    if (last_held_ && frame == *last_held_ && frame != last_free_)
        return;  // SNAP-024: our own move
    last_free_ = frame;
    const Rect held = attraction_->update(frame, clock_.now_ms());
    log_snap_events();
    if (held == frame) {
        last_held_.reset();
        return;
    }
    const std::vector<Move> moves{{dragged_, held}};
    const auto applied = mover_.apply(moves);  // SNAP-025: never throttled
    last_held_ = applied.empty() ? held : applied.front().frame;
}

std::optional<Rect> DragController::held_position() {
    const Attraction* a = active_attraction();
    if (a == nullptr || !a->held()) return std::nullopt;
    return a->current();
}

void DragController::finish_pointer_move(WindowId id) {
    // SNAP-075: Windows already put the window where the cursor is, so nothing is applied, unless the window did not
    // follow the cursor or landed off its held line (SNAP-082).
    const bool lag = pointer_ && pointer_->lagging();
    const auto dropped = drop_snap(id);
    const auto held = dropped ? dropped : opts_.verbose ? held_position() : std::nullopt;
    stop_pointer();
    say("move end id=" + std::to_string(id) + " snaps=" + std::to_string(drag_snaps_) + " pointer" +
        (lag ? " lag" : "") + (dropped ? " dropped" : ""));
    if (opts_.verbose) inventory_.report_move_result(id, held);
}

void DragController::finish_move(WindowId id) {
    if (pointer_) {
        finish_pointer_move(id);
        return;
    }
    const auto held = opts_.verbose ? held_position() : std::nullopt;
    const auto frame = inventory_.frame_of(id);
    if (!attraction_) return;
    bool applied = false;
    if (frame && attraction_->held() && *frame == last_free_ &&
        frame->width() == start_frame_.width() && frame->height() == start_frame_.height() &&
        attraction_->current() != *frame) {  // SNAP-050, SNAP-051
        const std::vector<Move> moves{{id, attraction_->current()}};
        mover_.apply(moves);
        applied = true;
    }
    say("move end id=" + std::to_string(id) + " snaps=" + std::to_string(drag_snaps_) +
        (applied ? " applied" : ""));
    if (opts_.verbose) inventory_.report_move_result(id, held);
    attraction_.reset();  // SNAP-052: nothing more is applied
}

std::vector<Move> DragController::final_moves(const Rect& frame, bool& snapped) {
    Planned planned = plan_for(frame);
    Rect fixed = frame;
    snapped = false;
    for (std::size_t i = 0; i < seams_.size(); ++i) {
        if (planned.clamped[i] != edge_coord(frame, seams_[i].edge)) {
            fixed = with_edge(fixed, seams_[i].edge, planned.clamped[i]);
            snapped = true;
        }
    }
    final_frame_ = fixed;
    if (snapped) planned.moves.push_back({dragged_, fixed});
    return std::move(planned.moves);
}

void DragController::on_move_size_end(WindowId id) {
    if (id != dragged_) return;
    timer_.cancel_all();
    const State prev = std::exchange(state_, State::Idle);
    if (prev == State::Moving) {
        finish_move(id);
        return;
    }
    if (prev != State::Resizing) {
        seams_.clear();
        return;
    }
    // SNAP-075: Windows already sized the window to where the cursor is, so the attraction applies nothing, unless the
    // window did not follow the cursor or landed off its held line (SNAP-082).
    const bool attracted = pointer_.has_value();
    const bool lag = attracted && pointer_->lagging();
    const auto dropped = attracted ? drop_snap(id) : std::nullopt;
    const std::string snaps = attracted ? " snaps=" + std::to_string(drag_snaps_) +
                                              (lag ? " lag" : "") + (dropped ? " dropped" : "")
                                        : "";
    stop_pointer();
    if (seams_.empty()) {
        say("resize end id=" + std::to_string(id) + " ok" + snaps);
        return;
    }
    const Rect frame = dropped ? *dropped : inventory_.frame_of(id).value_or(last_frame_);
    bool snapped = false;
    apply(final_moves(frame, snapped));
    // Minimums learned from that batch may tighten the clamp (RESIZE-037).
    const Rect first = final_frame_;
    auto tightened = final_moves(frame, snapped);
    if (final_frame_ != first) apply(tightened);
    say(std::string("resize end id=") + std::to_string(id) + (snapped ? " snapped-back" : " ok") +
        snaps);
    verify_pending_ = true;  // seams are kept for Verify
    timer_.arm(TimerKind::Verify, kVerifyMs);
}

std::string DragController::find_mismatches() {
    std::string details;
    std::vector<Move> req, got;
    std::vector<std::pair<WindowId, Rect>> sorted(requested_.begin(), requested_.end());
    std::ranges::sort(sorted, {}, &std::pair<WindowId, Rect>::first);
    for (const auto& [id, want] : sorted) {
        if (mover_.busy(id)) continue;  // RESIZE-049: its size is not known yet
        const auto actual = inventory_.frame_of(id);
        if (!actual) continue;
        if (actual->width() == want.width() && actual->height() == want.height()) continue;
        details +=
            " id" + std::to_string(id) + " req=" + size_str(want) + " got=" + size_str(*actual);
        req.push_back({id, want});
        got.push_back({id, *actual});
    }
    learn_minimums(req, got);
    return details;
}

bool DragController::any_busy() {
    return std::ranges::any_of(requested_, [&](const auto& r) { return mover_.busy(r.first); });
}

void DragController::on_timer(TimerKind kind) {
    switch (kind) {
        case TimerKind::Flush: on_flush(); break;
        case TimerKind::Settle: on_settle(); break;
        case TimerKind::Verify: on_verify(); break;
        case TimerKind::ToolEnd: finish_tool_drag(); break;
    }
}

void DragController::on_tool_drag_start(WindowId id) {
    if (tool_ && tool_->id == id) {
        tool_->ending = false;  // SNAP-102: the overlay showed again, so the drag goes on
        return;
    }
    tool_.reset();
    // SNAP-100: only with Magnetic attraction and its Grab And Move setting on, and never during a drag run by Windows.
    if (!attraction_active_ || !opts_.attraction.grab_and_move) return;
    if (state_ == State::Classifying || state_ == State::Moving || state_ == State::Resizing)
        return;
    Snapshot snapshot = inventory_.snapshot(id);
    const auto it = std::ranges::find(snapshot.windows, id, &WinInfo::id);
    if (it == snapshot.windows.end()) return;  // SNAP-003: not eligible
    if (const auto learned = learned_min_.find(id); learned != learned_min_.end()) {
        it->min_w = std::max(it->min_w, learned->second.first);
        it->min_h = std::max(it->min_h, learned->second.second);
    }
    const Rect start = it->frame;
    tool_.emplace(ToolDrag{id, start, std::move(snapshot), clock_.now_ms(), false});
    say_since(tool_->start_ms, "grab and move start id=" + std::to_string(id));
}

void DragController::on_tool_drag_end(WindowId id) {
    if (!tool_ || tool_->id != id) return;
    tool_->ending = true;
    timer_.arm(TimerKind::ToolEnd, kToolEndMs);  // SNAP-102
}

void DragController::finish_tool_drag() {
    if (!tool_ || !tool_->ending) return;
    const ToolDrag drag = std::move(*tool_);
    tool_.reset();
    const auto frame = inventory_.frame_of(drag.id);
    if (!frame) return;
    // SNAP-102: a window of the same size was moved, so all four edges follow; otherwise only the edges that moved,
    // at most one per axis, as Grab And Move resizes from one edge or corner.
    AttractionConfig cfg = attraction_config(drag.snapshot);
    const bool resized =
        frame->width() != drag.start.width() || frame->height() != drag.start.height();
    if (resized) {
        cfg.edges = {false, false, false, false};
        if (frame->l != drag.start.l)
            cfg.edges.at(static_cast<std::size_t>(Edge::Left)) = true;
        else if (frame->r != drag.start.r)
            cfg.edges.at(static_cast<std::size_t>(Edge::Right)) = true;
        if (frame->t != drag.start.t)
            cfg.edges.at(static_cast<std::size_t>(Edge::Top)) = true;
        else if (frame->b != drag.start.b)
            cfg.edges.at(static_cast<std::size_t>(Edge::Bottom)) = true;
        // SNAP-093: never leave the window below its minimum size.
        if (const auto it = std::ranges::find(drag.snapshot.windows, drag.id, &WinInfo::id);
            it != drag.snapshot.windows.end()) {
            cfg.min_w = it->min_w;
            cfg.min_h = it->min_h;
        }
    }
    const SideTargets sides =
        screen_side_targets(drag.snapshot.work_area, drag.snapshot.work_areas);
    Attraction fresh(cfg, attraction_targets(drag.snapshot, drag.id), drag.snapshot.work_area,
                     sides);
    // No speed and no history, so a line within the pull-in distance takes the edge (SNAP-082).
    const Rect held = fresh.update(*frame, clock_.now_ms());
    std::uint64_t snaps = 0;
    for (const AttractionEvent& ev : fresh.take_events()) {
        if (!ev.engaged) continue;
        ++snaps;
        say_since(drag.start_ms,
                  std::string("snap hold ") + edge_name(ev.edge) + "=" + std::to_string(ev.line) +
                      " target=" + kind_name(ev.kind) +
                      " speed=" + std::to_string(static_cast<int>(std::lround(ev.speed))));
    }
    snaps_ += snaps;
    const bool dropped = held != *frame;
    if (dropped) mover_.apply(std::vector<Move>{{drag.id, held}});
    say_since(drag.start_ms, "grab and move end id=" + std::to_string(drag.id) +
                                 " snaps=" + std::to_string(snaps) + (dropped ? " dropped" : ""));
}

void DragController::on_flush() {
    if (state_ != State::Resizing || !pending_) return;
    apply_frame(pending_frame_);
}

void DragController::on_settle() {
    if ((state_ == State::Moving || state_ == State::Resizing) && pointer_) {
        if (const auto frame = inventory_.frame_of(dragged_)) observe_pointer(*frame);
        if (state_ == State::Moving) return;
    }
    if (state_ != State::Resizing || seams_.empty()) return;
    const std::string details = find_mismatches();
    const Rect frame = inventory_.frame_of(dragged_).value_or(last_frame_);
    last_frame_ = frame;
    const Planned planned = plan_for(frame);
    if (!details.empty() || any_busy()) apply(planned.moves);
    std::string line = "settled +" + std::to_string(since_start());
    for (std::size_t i = 0; i < seams_.size(); ++i) {
        const int pos = edge_coord(frame, seams_[i].edge);
        line += std::string(" ") + edge_name(seams_[i].edge) + "=" + std::to_string(pos) +
                " clamp=" + std::to_string(planned.clamped[i]) +
                " gap=" + std::to_string(pos - planned.clamped[i]);
    }
    say(line + details);
}

void DragController::on_verify() {
    if (!verify_pending_) return;
    verify_pending_ = false;
    std::string details = find_mismatches();
    const auto actual = inventory_.frame_of(dragged_);
    for (const auto& seam : seams_) {
        if (!actual) break;
        if (edge_coord(*actual, seam.edge) != edge_coord(final_frame_, seam.edge)) {
            details += std::string(" dragged ") + edge_name(seam.edge) + "=" +
                       std::to_string(edge_coord(*actual, seam.edge)) +
                       " want=" + std::to_string(edge_coord(final_frame_, seam.edge));
        }
    }
    if (details.empty()) {
        say("end +" + std::to_string(since_start()) + " ok");
    } else {
        bool snapped = false;
        auto moves = final_moves(final_frame_, snapped);
        if (!std::ranges::any_of(moves, [&](const Move& m) { return m.id == dragged_; }))
            moves.push_back({dragged_, final_frame_});
        apply(moves);  // ONCE
        say("end +" + std::to_string(since_start()) + " fixed" + details);
    }
    seams_.clear();
}

}  // namespace mb
