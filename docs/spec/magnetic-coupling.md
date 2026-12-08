# Magnetic coupling

When a window is resized by its edge, every window with an edge on the same line resizes with it. Magnetic coupling is detected from geometry only, uses visual frames in physical pixels, clamps at learned minimum sizes, and snaps the dragged window back on release if it went past the clamp.

The rule IDs use the `RESIZE` prefix, and the settings keys are under `coupling`.

## Which windows take part

A window is eligible when all of these hold.

| ID | Rule |
|---|---|
| RESIZE-001 | An eligible window must be visible, not minimized and not maximized. |
| RESIZE-002 | An eligible window must not be cloaked (`DWMWA_CLOAKED` is zero). |
| RESIZE-003 | An eligible window must have a resizable frame (`WS_THICKFRAME`) and no `WS_EX_TOOLWINDOW`. |
| RESIZE-004 | An eligible window must have no owner and a non-empty title. |
| RESIZE-005 | A window of the engine's own process must not be eligible. |
| RESIZE-006 | A window whose executable name is in `excluded_apps` must not be eligible. |
| RESIZE-007 | Only windows on the same monitor as the dragged window may take part. |
| RESIZE-008 | A window that failed to move (for example access denied for an elevated window) must be excluded until Magnetic Borders restarts. |
| RESIZE-009 | A window that `IsHungAppWindow` reports must be skipped when moving. |

## Geometry

| ID | Rule |
|---|---|
| RESIZE-010 | All geometry must use the visual frame (`DWMWA_EXTENDED_FRAME_BOUNDS`) in physical pixels. |
| RESIZE-011 | Rects must be `{left, top, right, bottom}` with right and bottom exclusive. |
| RESIZE-012 | The mover must convert a frame to a window rect with the border offsets cached at snapshot time. |
| RESIZE-013 | The process must be Per-Monitor DPI aware V2. |
| RESIZE-014 | The tolerance must be `round(coupling.tolerance_px * dpi / 96)`, where `dpi` is the effective DPI of the dragged window's monitor, not the DPI the window reports. |

## Classifying a drag

| ID | Rule |
|---|---|
| RESIZE-015 | Only drags that begin with `EVENT_SYSTEM_MOVESIZESTART` may be handled. |
| RESIZE-016 | A drag whose first location change leaves width and height unchanged must be treated as a move and ignored. |
| RESIZE-017 | For a resize, the grabbed edges must be the sides whose coordinate changed: at most one horizontal and one vertical edge. |
| RESIZE-018 | A drag of an ineligible window must be ignored. |
| RESIZE-019 | When Magnetic coupling is not active, no drag may be handled. It is active only when `enabled` is true and `coupling.enabled` is true. |

## Seams

| ID | Rule |
|---|---|
| RESIZE-020 | A grabbed edge within the tolerance of the work-area edge on the same side must not build a seam. |
| RESIZE-021 | A same-side member must have its edge of the dragged edge's kind within the tolerance of the dragged edge. |
| RESIZE-022 | An opposite member must have its opposite edge within the tolerance of the dragged edge. |
| RESIZE-023 | A window matching both must count as opposite. |
| RESIZE-024 | A candidate must join when the gap between its perpendicular span and the seam span is at most the tolerance. Overlap counts as gap 0. |
| RESIZE-025 | The seam span must grow to include each joined member, and joining must repeat until nothing changes. |
| RESIZE-026 | Each member must store its signed offset from the dragged edge, and the offset must be kept during propagation. |
| RESIZE-027 | A seam with no members must not exist. A grabbed edge without a seam is left to Windows, or to Magnetic attraction (SNAP-090), and a drag where no grabbed edge has a seam must be ignored by Magnetic coupling. |
| RESIZE-028 | A corner drag must build one independent seam per grabbed edge. |
| RESIZE-029 | Seams must be built from the frames at drag start. |

## Propagation and clamping

| ID | Rule |
|---|---|
| RESIZE-030 | A member's new edge must be the new dragged position plus its offset. |
| RESIZE-031 | The new position must be clamped so every member keeps at least its minimum width (vertical seam) or height (horizontal seam). |
| RESIZE-032 | If the clamp bounds cross, the clamped position must be the drag-start position. |
| RESIZE-033 | The dragged window must not appear in the list of moves. |
| RESIZE-034 | All members of all seams must be applied in one batch per update, except slow windows (RESIZE-048). |
| RESIZE-035 | Every window outside the seams must be left unchanged. |
| RESIZE-036 | A window's minimum must start at the system minimum track size. |
| RESIZE-037 | If a member's applied size is larger than requested, its minimum must be set to the applied size until Magnetic Borders restarts. A slow window (RESIZE-048) is not read back after a move, so only Settle and Verify learn its minimum. |

## Timing

| ID | Rule |
|---|---|
| RESIZE-040 | The controller must apply at most one batch per 8 ms, measured from the start of the previous batch, so a slow batch does not delay the next one. |
| RESIZE-041 | An update skipped by the throttle must be kept as pending and applied by the Flush timer when the throttle window ends. |
| RESIZE-042 | A pending frame must never stay unapplied while the mouse is still. |
| RESIZE-043 | After each location change in Resizing, the Settle timer must be armed at 150 ms. |
| RESIZE-044 | When Settle fires, the controller must re-read every member that is not busy (RESIZE-049), learn minimums for members whose size differs from the last request, re-plan with the dragged window's current frame, and apply the plan only when a member's size differed or a member is busy. |
| RESIZE-045 | On `MOVESIZEEND` in Resizing, the controller must cancel the timers, apply the final frame, and move the dragged edge to the clamp if it passed it. When that batch teaches a minimum that tightens the clamp (RESIZE-037), the controller must apply once more with the new clamp. |
| RESIZE-046 | After the final apply, the Verify timer must be armed at 60 ms. |
| RESIZE-047 | When Verify fires, the controller must re-apply once if the dragged edge is not at the clamp or the frame of a member that is not busy (RESIZE-049) mismatches, then drop the seams. |
| RESIZE-048 | A batch that takes longer than 16 ms must mark every window in it slow. The mover must move a slow window on its own with `SWP_ASYNCWINDOWPOS`, so it never holds up the other members. A slow window whose move lands within 20 ms is fast again. |
| RESIZE-049 | A slow window must have at most one move in flight. A move lands when the window's rect is the request, when the rect changes, or after 250 ms. While a move is in flight, an update during the drag keeps only the newest request, and the window is busy. A final apply (end of drag, Settle, and Verify) sends the newest request at once. |

## Logging

| ID | Rule |
|---|---|
| RESIZE-050 | Every log line must start with the build name and the milliseconds since drag start. |
| RESIZE-051 | A built seam must log one line with the grabbed edges and the member ids. |
| RESIZE-052 | A Settle that re-plans must log one `settled` line with the dragged position, the clamp, the gap, and each mismatching member's requested and actual size. |
| RESIZE-053 | Verify must log `end +<ms> ok` or `end +<ms> fixed` with details. |
| RESIZE-054 | With verbose logging on (ENG-008), every apply must log its position, clamp, and member count. |

## Input

| ID | Rule |
|---|---|
| RESIZE-060 | The engine must never read modifier-key state. |
| RESIZE-061 | The engine must never register a hotkey by default. |
| RESIZE-062 | The engine must not inject code into other processes. |

??? note "Edge cases"
    - Elevated windows fail the first move with access denied and are then excluded (RESIZE-008). The seam continues with the other members. When Magnetic Borders runs elevated, the moves succeed and elevated windows are coupled like any other.
    - Apps that refuse a size are handled by learned minimums (RESIZE-037). A window that refuses is not dropped from the seam.
    - A window that closes during a drag fails its move and is excluded until Magnetic Borders restarts.
