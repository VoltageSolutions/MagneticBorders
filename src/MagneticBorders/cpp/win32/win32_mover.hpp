// Win32Mover, the WindowMover adapter.
#pragma once
#include "app/ports.hpp"
#include "app/slow_windows.hpp"
#include "win_common.hpp"

namespace mb::win32 {

/// Applies moves with one BeginDeferWindowPos/DeferWindowPos/EndDeferWindowPos batch, falling back to SetWindowPos
/// per window (banning windows that fail). Moves slow windows with SWP_ASYNCWINDOWPOS outside the batch, at most one
/// move in flight each (RESIZE-048, RESIZE-049). Converts visual frames to window rects with the registry offsets.
/// With a diagnostics log it also writes the `move:` lines described in docs/spec/engine.md.
/// UI thread. Borrows the registry and the log.
class Win32Mover final : public WindowMover {
public:
    /// Creates the adapter over a shared registry. `diagnostics` is the log that receives the verbose `move:` lines,
    /// or null for none (the normal case).
    explicit Win32Mover(WindowRegistry& registry, Log* diagnostics = nullptr)
        : registry_(registry), diagnostics_(diagnostics) {}
    /// Applies the moves and returns the visual frames read back; skips hung, banned, or never-inventoried windows.
    std::vector<Move> apply(std::span<const Move> moves) override;
    /// Like apply, but a slow window with a move in flight keeps only the newest request (RESIZE-049).
    std::vector<Move> apply_live(std::span<const Move> moves) override;
    /// Returns whether a slow window has a move in flight or a request waiting (RESIZE-049).
    bool busy(WindowId id) override;

    /// Sets the log that receives the verbose `move:` lines, or null for none. UI thread.
    void set_diagnostics(Log* diagnostics) noexcept { diagnostics_ = diagnostics; }

private:
    std::vector<Move> apply_batch(std::span<const Move> moves, bool live);
    void move_slow(WindowId id, HWND hwnd, const Rect& frame, const RECT& wr, bool live);

    WindowRegistry& registry_;
    Log* diagnostics_;
    SlowWindows slow_;
};

}  // namespace mb::win32
