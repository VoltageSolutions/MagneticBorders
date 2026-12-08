# Magnetic attraction

Magnetic attraction snaps a window that is being moved against the edges of the screen and of other windows. Windows moves the window itself, in its own modal move loop. Magnetic Borders never takes that loop over. It decides where the window should be and steers the cursor so that Windows puts it there. The rules are in the [spec](../spec/magnetic-attraction.md).

## When it runs

A drag starts with `EVENT_SYSTEM_MOVESIZESTART` (see [watching windows](watching-windows.md)). The first location change tells a move from a resize: when the width and height stay the same, the window is moving. Magnetic coupling ignores a move, and Magnetic attraction takes it. A resize goes to Magnetic coupling for its coupled edges and to Magnetic attraction for the rest (see [Resizing](#resizing)). It runs only while `enabled` and `attraction.enabled` are both on.

At the start of the move, MB takes the same snapshot as for a resize: the [visible frame](window-position.md) of every eligible window on the monitor, the monitor's work area, and the parts of each window's edges that no other window covers. A covered edge cannot attract, so a window behind another one does not pull at an edge that cannot be seen.

## Targets

Each side of the moving window looks for a line to snap to.

| Target | Line | Condition |
|---|---|---|
| Screen edge | The same side of the work area | `attraction.screen_edges` is on. A side shared with another monitor is skipped, so a window can cross monitors. |
| Edge to edge | The opposite side of another window, such as the moving window's right side against the other's left | The two windows overlap on the other axis, or nearly do. |
| Aligned | The same side of another window, such as left against left | The two windows are stacked: the facing edges on the other axis are within the pull-in distance. |

When several lines are close, the nearest wins. A tie goes to a window over a screen edge.

## Free position and held position

MB keeps two positions for the window.

- The **free position** is where the mouse alone would put the window.
- The **held position** is the free position with each held edge moved onto its line.

Each axis is handled on its own, so a window can be held on a vertical line and a horizontal line at once, in a corner. Along a held edge the window still follows the mouse. This is sliding.

## Holding and letting go

Three distances and a speed decide what happens. All of them are in effective pixels and are scaled to the monitor's DPI.

1. A free edge starts being held when a line is within the **pull-in distance** (`attraction.distance_px`, 16 by default) and the window moves at the **snapping speed** (`attraction.max_speed`, 600 per second by default) or slower. The speed comes from the last 80 ms of the drag, so a quick flick passes an edge without snapping.
1. A free edge also starts being held when it reaches a line: the position MB last showed had it on one side, and the new free position has it on the line or past it. This counts at any distance, so a quick step can't jump over a line, and with the pull-in distance at 0 it is the only way an edge holds. Windows then stop at edges instead of snapping onto them. An edge that sat on a line and moves off it has not reached it.
1. A held edge stays held at any speed until the free position is more than the **breakaway distance** (`attraction.breakaway_px`, 24 by default) from the line. Then it lets go.
1. A line that just let go cannot catch the same edge again until the free position has moved more than the pull-in distance away from it. Nothing else is held on that axis in the same update.
1. After a breakaway, no line may pull the window back against the direction it broke away in, until it has moved more than the pull-in distance on. Without this, a window that exactly fits between two others would let go of one side and land 1 px past the other side, which would pull it straight back. The window could never leave the slot, and the back-and-forth could set off the Windows shake gesture. A line ahead of the window may still catch it right away.

## Holding the cursor

Windows keeps a fixed offset between the cursor and the window during its move loop, and it moves the window wherever the cursor goes. So the simplest way to hold the window is to hold the cursor.

While a move runs, MB installs a low-level mouse hook (`WH_MOUSE_LL`). For every mouse movement, it works out the held position and where the cursor must be for Windows to put the window there. When that differs from where Windows was about to put the cursor, the hook replaces the movement and sets the cursor itself. On a held axis the cursor stays still. On the free axis it follows the mouse.

MB measures the grip, the cursor's offset from the window, when the drag starts. At that moment the window has not moved yet, so even a slow app that falls behind later cannot throw the reading off. It can still be a few pixels off: the cursor and the window are read a moment apart while the mouse may already be moving. So MB keeps learning the grip from Windows itself. Every time Windows reports where it put the window, MB pairs that position with the cursor position it last passed on. Their difference is exactly the grip Windows is using. When two reports in a row agree, the axes that are not held take that grip. Nothing moves when it changes: the next snap simply lands in the right place.

Some apps fall behind the cursor during a drag. Two reports in a row can then agree while the window still trails, and their difference is the lag, not the grip. So while the cursor moves, MB takes a new grip only when it is close to the old one: at most half the breakaway distance, which covers apps that round their size, such as Windows Terminal with its character cells. A larger change counts once the cursor has stood still, or when Windows resized the window because it moved to a monitor with another scale.

A few apps do not follow the cursor at all. Device Manager, for example, redraws slowly, and on a scaled display Windows also scales it, because it does not support display scaling. Its window stalls, then jumps to a place far behind the cursor, so no grip predicts where it will be. When two reports in a row show the window more than twice the breakaway distance off, beyond what the cursor's own movement explains, MB stops holding the cursor for the rest of that drag and lets the app move its window as it likes.

Such a window is snapped when it is dropped instead. At the end of the drag, MB takes the window's final position, and if an edge is within the pull-in distance of a line, it moves the window onto the line once. The same happens when a drag ends while an edge is held but the window shows up off the line, for example a slow app that only catches up after the button is released, or an app that rounded its size.

A fast drag can snap before MB has seen two reports, so the window can land a few pixels off the edge. While an edge is held, MB keeps the cursor still on that axis, so the reports show exactly where the window landed. When two in a row show it off the edge, MB takes the grip they give and moves the cursor by the difference, and Windows moves the window onto the edge. The window settles onto the edge before the button is released, so it stays exactly where it is dropped. If the window stops moving after only one report, MB reads its position once more 50 ms later.

The hook runs only during a move. MB removes it at the end of the move, at the start of the next drag, and as soon as a mouse button is released, so the cursor is never held afterward. The hook sees mouse movement and button releases only. It never reads the keyboard, so FancyZones and Grab And Move keep their modifier keys.

When the hook cannot be installed, or the cursor position cannot be read, MB falls back: it lets Windows move the window and then moves it back to the held position. That can flicker, which is why the hook is the normal path.

## Resizing

A resize is attracted the same way. MB grabs the edges that Windows moves (one per axis, so two in a corner drag) and leaves out any edge that has a seam, because [Magnetic coupling](seams.md) owns that one. The other edges stay put, so a held line stops the border, not the whole window.

Windows keeps the grabbed border at a fixed offset from the cursor while it sizes the window, just as it keeps the window at a fixed offset during a move. So the same cursor hold works: MB measures the grip from the grabbed edge instead of the top-left corner, and on the axis without a grabbed edge the cursor moves freely.

Two rules only matter for a resize. A line the edge starts on, or one within the pull-in distance of it, cannot hold that edge until the edge has moved the pull-in distance away, so a border that sits on the screen edge can always be dragged off it. And a line that would make the window smaller than its minimum size, including a minimum MB learned earlier, never holds. Without the cursor hold, a resize is not attracted.

## End of the move

When the move ends, the window is where Windows put it. Without the hook, MB applies the held position once if an edge was held and nothing else moved the window. If the window's size changed, a tool such as Windows Snap or FancyZones placed it, and MB leaves it alone. Nothing is applied after that.

## In the log

Every hold and release is a line in the log, for example `snap hold right=1440 target=edge-to-edge speed=212` and `snap release right=1440 reason=breakaway`. Each move writes `move start` and `move end` lines with the number of snaps. With [detailed logging](../troubleshooting.md#turn-on-detailed-logging) on, MB also writes every candidate window (`diag: window`), every cursor hold (`diag: pointer hold`), the button release (`diag: pointer release`), and where the window landed (`diag: move result`). The [engine spec](../spec/engine.md#diagnostics) explains each field.
