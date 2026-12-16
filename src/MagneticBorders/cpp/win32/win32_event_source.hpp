// WinEventSource, the WinEvent hook adapter that turns move/size events into DragEvents.
#pragma once
#include "app/ports.hpp"
#include "win_common.hpp"

namespace mb::win32 {

/// Installs the permanent MOVESIZESTART/END hook, the permanent SHOW/HIDE hook that finds Grab And Move drags
/// (SNAP-100), and, per drag, a LOCATIONCHANGE hook scoped to the dragged window's process. Forwards events to the
/// sink on the installing thread (out-of-context hooks need its message loop). Owns the hooks and unhooks on
/// destruction. At most one instance per thread.
class WinEventSource {
public:
    /// Installs the hook; throws std::logic_error if one exists on this thread or std::runtime_error on failure.
    explicit WinEventSource(DragEvents& sink);
    /// Unhooks every hook.
    ~WinEventSource();
    WinEventSource(const WinEventSource&) = delete;
    WinEventSource& operator=(const WinEventSource&) = delete;

private:
    static void CALLBACK on_win_event(HWINEVENTHOOK, DWORD event, HWND hwnd, LONG id_object,
                                      LONG id_child, DWORD, DWORD);
    void handle(DWORD event, HWND hwnd, LONG id_object, LONG id_child);
    // Watches location changes of `hwnd`'s process; replaces the previous location hook.
    void watch(HWND hwnd);
    // A Grab And Move overlay was shown or hidden (SNAP-100, SNAP-101).
    void on_tool_overlay(HWND overlay, bool shown);

    DragEvents& sink_;
    UniqueWinEventHook session_hook_;
    UniqueWinEventHook overlay_hook_;
    UniqueWinEventHook location_hook_;
    HWND dragged_{};
    HWND tool_target_{};  // the window of the Grab And Move drag while its overlay shows
    HWND
        tool_watch_{};  // the window of the last Grab And Move drag, watched until it stops moving (SNAP-102)
};

}  // namespace mb::win32
