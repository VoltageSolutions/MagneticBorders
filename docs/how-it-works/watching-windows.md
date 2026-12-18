# Watching other windows

A normal program can only see its own windows. To follow a drag in another program, Magnetic Borders asks Windows to tell it about window events. The tool for that is a **WinEvent hook**.

## What a WinEvent hook is

Install a hook with `SetWinEventHook`, passing a range of event numbers and a callback. From then on, Windows calls the callback when one of those events happens anywhere on the desktop.

Magnetic Borders uses five events.

| Event | Meaning |
|---|---|
| `EVENT_SYSTEM_MOVESIZESTART` | Someone grabbed a title bar or a border. |
| `EVENT_OBJECT_LOCATIONCHANGE` | A window moved or changed size. |
| `EVENT_SYSTEM_MOVESIZEEND` | They let go. |
| `EVENT_OBJECT_SHOW`, `EVENT_OBJECT_HIDE` | A window appeared or disappeared. MB only looks for the overlays of Grab And Move (see below). |

The start and end events are quiet, so MB installs one hook for that range and keeps it for the whole run. Location changes are very noisy, because every window on the desktop sends them. So MB installs that second hook only when a drag starts, limits it to the dragged window's process, and removes it at the end.

## Out of context

The hook uses `WINEVENT_OUTOFCONTEXT`. Windows does not load MB's code into the other program. It sends a message to MB's thread, and the callback runs there. That is why MB needs no injection and cannot crash other apps. It also uses `WINEVENT_SKIPOWNPROCESS`, so MB ignores its own windows.

The callback runs on the thread that installed the hook, so that thread must run a [message loop](message-loop.md).

## In both builds

=== "C++"

    ```cpp
    constexpr DWORD kHookFlags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;

    // WinEventSource constructor: one permanent hook for start..end.
    session_hook_ = UniqueWinEventHook{SetWinEventHook(
        EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND,
        nullptr, &WinEventSource::on_win_event, 0, 0, kHookFlags)};

    // When a drag starts: a second hook, only for the dragged window's process.
    location_hook_ = UniqueWinEventHook{SetWinEventHook(
        EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
        nullptr, &WinEventSource::on_win_event, pid, 0, kHookFlags)};
    ```

    The callback is a plain C function, so `on_win_event` is `static`. It finds the object through a `thread_local` pointer, `t_instance`.

=== "Rust"

    ```rust
    // events.rs, on EVENT_MOVESIZESTART:
    let mut pid = 0u32;
    GetWindowThreadProcessId(hwnd, Some(&mut pid));
    let hook = SetWinEventHook(
        EVENT_LOCATIONCHANGE, EVENT_LOCATIONCHANGE,
        None, Some(loc_proc), pid, 0, OUTOFCONTEXT_SKIPOWN,
    );
    LOC_HOOK.with(|c| c.set(hook.0 as usize));
    with_handler(|h| h.on_move_size_start(id));
    ```

    The callbacks are `extern "system"` functions. They reach the controller through a `thread_local!` slot.

## One callback, one global

A C callback has no `this`. Each build therefore keeps exactly one slot (a `thread_local` pointer, a `thread_local!`, or a static field) that routes the callback to the drag controller. It is the only global in each build, apart from the Ctrl+C thread id in console mode.

## Filtering the noise

The location callback checks three things before it forwards an event: `idObject == OBJID_WINDOW`, `idChild == CHILDID_SELF`, and the window is the one being dragged. Scroll bars, carets, and child controls also send location events, and MB ignores them.

If a drag never sends `MOVESIZESTART`, MB never hears about it. PowerToys Grab And Move works this way: it moves the window itself. While its drag lasts, it shows an overlay window over the window it moves, so MB keeps a third permanent hook, for `EVENT_OBJECT_SHOW` and `EVENT_OBJECT_HIDE`. When a window of one of Grab And Move's overlay classes shows, MB finds the window under it and watches that window's location changes. When the overlay hides, the drag is over, and with **Work with Grab And Move** on, MB snaps the window once it stops moving ([SNAP-100 to SNAP-104](../spec/magnetic-attraction.md#grab-and-move)).
