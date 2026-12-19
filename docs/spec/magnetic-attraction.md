# Magnetic attraction

While a window is moved slowly, an edge that comes near a screen edge or another window's edge is pulled onto it and held there. The window can slide along the edge it is held to. Moving on past the edge by a set distance pulls it free. A fast move never snaps, so moving a window across the screen does not catch on everything it passes. This follows how windows align on macOS.

Magnetic Borders does not take over the drag. Windows runs the drag and keeps the window at a fixed offset from the cursor, so Magnetic Borders holds the window by holding the cursor: while a window is moved, a mouse hook decides where each mouse movement may put the cursor ([D-018](decisions.md)).

## When it applies

| ID | Rule |
|---|---|
| SNAP-001 | Magnetic attraction must be active only when `enabled` and `attraction.enabled` are both true. |
| SNAP-002 | Only a drag that begins with `EVENT_SYSTEM_MOVESIZESTART` may be handled, apart from a Grab And Move drag (SNAP-100). A first location change that leaves width and height unchanged makes it a move (RESIZE-016). Any other makes it a resize, which follows the Resizing rules (SNAP-090 to SNAP-094). |
| SNAP-003 | The dragged window must be eligible under RESIZE-001 to RESIZE-006. |
| SNAP-004 | Magnetic attraction must never read the keyboard or key state. The mouse hook sees only mouse movement and button releases, and only during a move. There is no key that turns it off during a drag: a fast move is the way past an edge. |

## Distances and speed

All distances are in effective pixels and are scaled by the DPI of the dragged window's monitor, `round(value * dpi / 96)`, like RESIZE-014. This is the monitor's effective DPI, not the DPI the window reports: a DPI-unaware window reports 96 on any monitor.

| ID | Rule |
|---|---|
| SNAP-010 | The **pull-in distance** must be `attraction.distance_px` (default 16). An edge within this distance of a target line may snap to it. At 0 nothing snaps from a distance: an edge only stops where it reaches a line (SNAP-045), like window alignment on macOS. |
| SNAP-011 | The **breakaway distance** must be `attraction.breakaway_px` (default 24). A held edge is released when the window's free position is farther than this from the line. |
| SNAP-012 | The **snapping speed** must be `attraction.max_speed` in effective pixels per second (default 600), scaled to physical pixels by the dragged window's monitor DPI like the distances. An edge may only start snapping while the window moves at this speed or slower. |
| SNAP-013 | The speed must be measured from the free positions of the last 80 ms of the drag. With fewer than two positions in that span, the speed is the last measured value, or 0 at the start of a drag. |
| SNAP-014 | The speed limit must apply only to starting a snap. A held edge stays held at any speed until it breaks away. |

## Free position and held position

| ID | Rule |
|---|---|
| SNAP-020 | The **free position** is where the window would be from the mouse's movement alone. The **held position** is the free position with each held edge moved onto its line. |
| SNAP-021 | Each axis must be handled on its own. A window can be held on one vertical line and one horizontal line at once (a corner). |
| SNAP-022 | Along a held edge the window must follow the mouse. This is sliding. |
| SNAP-023 | Without the mouse hook (SNAP-076), every location change that is not Magnetic Borders' own move must update the free position, and the window must be moved to the held position when the two differ. |
| SNAP-024 | Without the mouse hook, a location change whose frame equals the last held position Magnetic Borders applied must be treated as its own move and must not update the free position. |
| SNAP-025 | Without the mouse hook, moves of the dragged window must not be throttled. |

## Target lines

| ID | Rule |
|---|---|
| SNAP-030 | When `attraction.screen_edges` is true (default), each side of the work area of the dragged window's monitor (at drag start) must be a target for the same side of the window. The taskbar is outside the work area, so the window snaps against it. |
| SNAP-031 | A work-area side that lies on another monitor's work area must not be a target, so a window moves between monitors freely. |
| SNAP-032 | When `attraction.windows` is true (default), the other eligible windows on the same monitor (RESIZE-007) must be targets. |
| SNAP-033 | **Edge to edge:** the dragged window's left side must target another window's right side, and right must target left (top and bottom likewise), when the two windows overlap on the other axis or are within the pull-in distance of overlapping. |
| SNAP-034 | **Aligned:** the dragged window's left side must target another window's left side, and right must target right (top and bottom likewise), only when the two windows are stacked: on the other axis, the facing edges are within the pull-in distance of each other, apart or overlapping. |
| SNAP-035 | An edge-to-edge or aligned target must stop being a target as soon as its condition no longer holds. A held edge on such a target is released, for example when the window slides off the end of the other window. |
| SNAP-036 | Windows that overlap the dragged window must not create inner targets: no left-to-left or top-to-top target unless SNAP-034 holds. |
| SNAP-037 | When several targets on one axis are within the pull-in distance, the nearest one must win. A tie must go to a window over a screen edge. |
| SNAP-038 | Only the visible parts of another window may attract. An edge pixel is hidden when a window above the target in the z-order covers it: a visible, not minimized, uncloaked window that is not click-through (`WS_EX_TRANSPARENT`). The dragged window never counts as covering. An edge-to-edge target needs its edge visible within the pull-in distance of the dragged window's span. An aligned target needs the edge the dragged window is stacked against visible within the pull-in distance of the dragged window's span. |

## Holding and releasing

| ID | Rule |
|---|---|
| SNAP-040 | A free edge must start being held when a target line is within the pull-in distance or the edge reached it (SNAP-045), the speed is within the snapping speed, and the line was not just released (SNAP-042). |
| SNAP-041 | A held edge must be released when the free position is more than the breakaway distance from the line. Without the pointer hook, the window then jumps back to the free position, under the mouse. With the pointer hook, SNAP-073 applies instead. |
| SNAP-042 | A released line must not hold that edge again until a later free position is more than the pull-in distance from the line. Nothing else may be held on that axis in the update that released it. |
| SNAP-043 | When `attraction.breakaway_px` is less than `attraction.distance_px`, the pull-in distance must be used as the breakaway distance. |
| SNAP-044 | After a breakaway, that axis must not start holding a line that would move the window back against the breakaway, until the free position has moved more than the pull-in distance from where it was in the first update after the breakaway. A line ahead, in the direction of the breakaway, may hold at once. A release because the target is gone (SNAP-035) sets no such guard. |
| SNAP-045 | An edge reaches a line when the position Magnetic attraction last returned had the edge on one side of the line and the new free position has it on the line or past it. A reached line counts at any distance, so a step that jumps past a line stops on it. An edge that was on the line and moves off it has not reached it. The speed limit still applies (SNAP-012). |

## End of the drag

| ID | Rule |
|---|---|
| SNAP-050 | Without the mouse hook, on `EVENT_SYSTEM_MOVESIZEEND`, if any edge is held and the window's current frame equals the last free position, the held position must be applied once. |
| SNAP-051 | If the window's size changed by the end of the drag (Windows Snap, FancyZones, or another tool placed it), Magnetic attraction must not move it. |
| SNAP-052 | After the drag ends nothing more may be applied. Unlike Magnetic coupling there is no Verify pass, so a tool that places the window after the drop always wins. |

## Holding the cursor

| ID | Rule |
|---|---|
| SNAP-070 | When a drag is classified as a move, or as a resize with an attracted edge (SNAP-090), Magnetic Borders must install a low-level mouse hook (`WH_MOUSE_LL`) and remove it when the drag ends. The hook must never run outside such a drag. |
| SNAP-071 | The free position must start at the window's frame when the hook starts. On a held axis, each mouse movement must add to the free position. On a free axis, the free position must follow the cursor. |
| SNAP-072 | For each mouse movement, the cursor must go where the held position puts it: the cursor at hook start plus the held position's offset from the frame at hook start. When that differs from where Windows was about to put the cursor, the movement must be blocked and the cursor set there. Windows then moves the window to the held position, so Magnetic Borders never moves the window itself. |
| SNAP-073 | When a movement releases an axis, the cursor must move by that movement only on that axis, so neither the cursor nor the window jumps. |
| SNAP-074 | While an axis is held, the cursor must not move on that axis. Sliding on the other axis follows the mouse. |
| SNAP-075 | The hook must be removed at the end of the move, at the start of the next drag, and as soon as a mouse button is released, so the cursor is never held after a move. |
| SNAP-076 | When the hook cannot be installed or the cursor cannot be read, Magnetic attraction must fall back to moving the window back to the held position after Windows moves it (SNAP-023 to SNAP-025, SNAP-050 to SNAP-052). |
| SNAP-077 | While the hook runs, each location change must be paired with the cursor position returned by the last mouse movement. Windows puts the window at that cursor position minus the grip (the cursor's offset from the window's top-left corner), so the difference is the grip. When two location changes in a row give the same grip, each axis that is not held must take it for the cursor positions that follow. Nothing is moved. |
| SNAP-078 | When two location changes in a row show a held axis off its target, that axis must take the grip they give and the cursor must be put where Windows places the window on the target, while the hook still runs. The axis must not correct again until a location change shows the window on the target, because reports from before the correction show the old position. When the location changes stop, the window position must be read once more after 50 ms, so a window that landed off its target and stands still is still seen twice. Nothing is corrected after the button release. |
| SNAP-079 | The grip must start from the window's frame and the cursor read together when the drag starts, before a slow window can fall behind the cursor. When the cursor cannot be read then, both must be read when the hook starts. |
| SNAP-080 | While the cursor moves, a report may change the grip on an axis by at most `max(breakaway / 2, 2)` px, with the breakaway distance after DPI scaling, so a window that lags behind the cursor does not teach its lag. A larger change must count only when a moved window changed size (Windows rescaled it for another monitor's DPI), or, on an axis that is not held, when the cursor stood still on that axis since the report before. A held axis must never take a larger change. |
| SNAP-081 | When two reports in a row show the window more than `max(2 * breakaway, 16)` px off the grip, with the breakaway distance after DPI scaling, beyond the distance the cursor went since the report before, the window does not follow the cursor. A report of a moved window that changed size does not count (SNAP-080), and neither does the report that classified the drag as a move. From then on the drag must hold nothing and learn no grip: the cursor goes where the mouse sends it. |
| SNAP-082 | When a drag with the hook ends, and the window did not follow the cursor (SNAP-081) or an edge was held at the end, the window's final frame must be put through a new attraction, with no speed and no history, as if the drag had just reached it. When that moves the window onto a line within the pull-in distance, the window must be moved there once. A window already on its line is not moved. |

## Logging

| ID | Rule |
|---|---|
| SNAP-060 | The log must record when an edge starts being held (edge, line, target kind, speed) and when it is released (edge, line, reason). Each move drag also writes a `move start` line and a `move end` line with the number of snaps, marked `pointer` when the mouse hook held the cursor or `applied` when the held position was applied at the end. A `pointer` move adds `lag` when the window did not follow the cursor (SNAP-081) and `dropped` when the window was put on a line at the end (SNAP-082). |

## Resizing

| ID | Rule |
|---|---|
| SNAP-090 | During a resize, each grabbed edge (at most one per axis, RESIZE-017) that has no seam must be attracted like the edges of a moved window, with the same settings, targets, distances, speed, breakaway, and guard (SNAP-010 to SNAP-044). An edge with a seam is left to Magnetic coupling (RESIZE-027). Only the grabbed edges move when an edge is held; the other edges stay where they are. Attraction applies to a resize when Magnetic coupling is off, too. |
| SNAP-091 | A resize must hold the cursor with the pointer hook (SNAP-070 to SNAP-082) from the location change that classifies the drag. Windows keeps a grabbed edge at a fixed offset from the cursor, so the grip is measured from the grabbed edges instead of the top-left corner. On an axis without a grabbed edge the cursor must move freely. |
| SNAP-092 | A line within the pull-in distance of a grabbed edge when the resize starts must not hold that edge until the edge has moved more than the pull-in distance from it, as after a release (SNAP-042). An edge can always be dragged off the line it starts on. |
| SNAP-093 | A line that would leave the window narrower or shorter than its minimum size, including a learned minimum (RESIZE-037), must not hold. |
| SNAP-094 | When the pointer hook cannot be installed, a resize must not be attracted. |

## Grab And Move

PowerToys Grab And Move moves a window when it is dragged anywhere with Alt and the left mouse button, and resizes it from the nearest edge or corner with Alt and the right button. It moves the window itself with `SetWindowPos` every 16 ms and runs no move/size loop, so Windows sends no `EVENT_SYSTEM_MOVESIZESTART`. It places the window from its own mouse hook, not from the cursor, so the cursor hold (SNAP-070) cannot hold the window. While its drag lasts, it shows an overlay window over the window it moves: class `GrabAndMove_Overlay` for a move, `GrabAndMove_ResizeFill` and `GrabAndMove_ResizeBorder` for a resize. It hides the overlay at the button release. A button held still sends nothing at all, so a pause cannot be told from the end by the window alone.

| ID | Rule |
|---|---|
| SNAP-100 | When `attraction.grab_and_move` is true and Magnetic attraction is active (SNAP-001), a Grab And Move drag must start when one of its overlays is shown. The dragged window must be the first visible, not minimized, uncloaked top-level window in z-order, other than an overlay, whose window rectangle or visual frame equals the overlay's rectangle, or, when none does, the first one that contains the cursor. It must be eligible (SNAP-003). The targets, the work area, and the window's minimum size are read when the drag starts. |
| SNAP-101 | Nothing may be held or moved during a Grab And Move drag. The drag must end only when the overlay is hidden. A first hidden overlay ends it; a resize hides two. |
| SNAP-102 | After the end, once the window has sent no location change for 50 ms, its frame must be put through a new attraction with no speed and no history, as in SNAP-082. When the window's size is the same as at the start, all four edges follow (a move). Otherwise only the edges that moved follow, at most one per axis (SNAP-090), and SNAP-093 applies. When that puts an edge on a line within the pull-in distance, the window must be moved there once. An overlay shown again over the same window before then continues the drag. |
| SNAP-103 | A drag that begins with `EVENT_SYSTEM_MOVESIZESTART` must end a Grab And Move drag without moving anything, and no Grab And Move drag may start while it lasts. |
| SNAP-104 | A Grab And Move drag must write `grab and move start id=<id>` when it starts, a `snap hold` line (SNAP-060) for each edge put on a line, and `grab and move end id=<id> snaps=<n>`, followed by ` dropped` when the window was moved. |

Grab And Move overlays do not count as covering other windows (SNAP-038): each one stands over the window being dragged.

??? note "Edge cases"
    - A window of an elevated app, while Magnetic Borders is not elevated, does not follow the held cursor, and the move of SNAP-082 fails with access denied, which excludes the window (RESIZE-008). Such a window is not attracted. Other windows are still attracted to its edges.

## Test cases

The `attract-` fixtures in `tests/fixtures/` (fixtures 12 to 23, [Fixtures](fixtures.md#attraction-fixtures)) run both engines' attraction step by step and check where it holds the window: snapping, sliding, breakaway and its guard, the speed limit, aligned and covered targets, screen edges, resizing, the minimum size, the release snap, and a pull-in distance of 0.

Grab And Move ignores injected input, so no automated test can drive it. The Application tests (`GrabAndMoveTests`) stand in for it with the window rig: an overlay of its window class, the window moved every 16 ms with `SetWindowPos`, a held pause, and the overlay hidden at the release. A hand test checks the real Grab And Move ([Tests](../how-it-works/tests.md#hand-tests)).

The snap trap (SNAP-044): two windows leave a slot exactly as wide as the dragged window, for example two windows at the left and right thirds of the screen and a third window as wide as the middle third. Drag the third window into the slot so it snaps to both sides, then keep dragging it left or right. It must move with the mouse and leave the slot. It must never jump back into the slot or shake. A slot a few pixels wider than the window must behave the same. The unit tests `AWindowThatFitsASlotCanBeDraggedOut` (C++) and `a_window_that_fits_a_slot_can_be_dragged_out` (Rust), and their narrower-window and per-axis variants, run this case in CI.
