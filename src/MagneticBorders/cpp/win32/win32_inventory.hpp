// Win32Inventory, the WindowInventory adapter.
#pragma once
#include <functional>
#include <utility>

#include "app/ports.hpp"
#include "win_common.hpp"

namespace mb::win32 {

/// The effective DPI of a monitor (MDT_EFFECTIVE_DPI), or 0 when Windows cannot tell.
[[nodiscard]] UINT monitor_dpi(HMONITOR monitor);

/// Enumerates eligible top-level windows on the dragged window's monitor (visible, resizable, not minimized,
/// maximized, cloaked, owned, tool, excluded, or banned) and records their frame offsets in the WindowRegistry.
/// With a diagnostics log it also writes the `diag: window` and `diag: move result` lines described in
/// docs/spec/engine.md.
/// UI thread. Borrows the registry.
class Win32Inventory final : public WindowInventory {
public:
    /// Reads the DPI of a monitor; monitor_dpi in the engine, a fixed value in tests.
    using MonitorDpi = std::function<UINT(HMONITOR)>;
    /// Creates the adapter over a shared registry.
    /// `diagnostics` is the log that receives the verbose `diag:` lines, or null for none (the normal case).
    explicit Win32Inventory(WindowRegistry& registry, Log* diagnostics = nullptr,
                            MonitorDpi dpi = monitor_dpi)
        : registry_(registry), diagnostics_(diagnostics), dpi_(std::move(dpi)) {}
    /// Builds the Snapshot for the monitor of the dragged window.
    Snapshot snapshot(WindowId dragged) override;
    /// Returns the visual frame of a window.
    std::optional<Rect> frame_of(WindowId id) override;
    /// Writes the `diag: move result` line when a diagnostics log is set.
    void report_move_result(WindowId id, const std::optional<Rect>& held) override;

    /// Sets the log that receives the verbose `diag:` lines, or null for none. UI thread.
    void set_diagnostics(Log* diagnostics) noexcept { diagnostics_ = diagnostics; }

private:
    WindowRegistry& registry_;
    Log* diagnostics_;
    MonitorDpi dpi_;
};

}  // namespace mb::win32
