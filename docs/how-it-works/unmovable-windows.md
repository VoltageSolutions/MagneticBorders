# Windows you cannot move

Some windows refuse to follow. Magnetic Borders handles each case without errors.

## Elevated windows (UIPI)

Windows has a rule called User Interface Privilege Isolation. A normal program cannot send input or move windows that belong to a program running as administrator. The call fails with "access denied".

MB finds out the hard way. The first move that fails marks that window as banned until Magnetic Borders restarts. The other windows in the seam keep working.

What still works depends on who moves the window:

- **Coupling**, when a neighbor of the elevated window is dragged: MB would have to move the elevated window, so it stays put and a gap opens.
- **Coupling**, when the elevated window itself is resized: Windows resizes it, and MB only moves the neighbors, so this works.
- **Attraction** of other windows to the elevated window: MB only reads its position, so this works.
- **Attraction** of the elevated window while it is dragged: it does not follow the held cursor, and the [snap on release](attraction.md) is refused, so it does not snap.

Some apps run elevated without a prompt, depending on how they are started, such as Device Manager and other `mmc.exe` consoles, Task Manager, and Registry Editor.

=== "C++"

    ```cpp
    if (!SetWindowPos(t.hwnd, nullptr, /* ... */ kFlags)) {
        registry_.ban(t.id);  // e.g. elevated window: access denied
    }
    ```

=== "Rust"

    ```rust
    // mover.rs: a failed per-window SetWindowPos adds the id to the banned set
    self.shared.banned.borrow_mut().insert(id);
    ```

To move elevated windows, Magnetic Borders itself must run elevated. Then coupling and attraction work with them like with any other window. That is not recommended, because any bug would then run with administrator rights. A signed build with UI access, installed under Program Files, could move them without running elevated; it is on the roadmap.

## Hung apps

If a program stops answering, moving its window can block MB for seconds. Before each move, the mover calls `IsHungAppWindow` and skips windows that report true.

## Cloaked windows

A window on another virtual desktop, or hidden by the shell, still exists. `DwmGetWindowAttribute` with `DWMWA_CLOAKED` reports it. The inventory skips cloaked windows, so MB never moves a window that cannot be seen.

## Windows that close mid-drag

A window can close while you drag. Its move fails, and it is banned like any other failure.

## Apps with a minimum size

Some programs refuse to get smaller than a fixed size. They are not banned. Their limit is [learned](seams.md#learning-minimums), and the seam stops there.
