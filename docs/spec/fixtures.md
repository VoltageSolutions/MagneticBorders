# Fixtures

A fixture is a tiny `.layout` text file that describes windows, one drag, and the expected result. Every engine's `fixture-runner` runs the same files in `tests/fixtures/`. They keep the two languages in agreement. The format covers Magnetic coupling only: Magnetic attraction is covered by unit tests in each engine, kept in step by hand.

## Format

```text
# comment
tolerance 12                     # optional, default 12
workarea 0,0 3440x1440           # optional, default -100000,-100000 200000x200000
win A 0,0 1272x1440              # id x,y WxH  [min WxH]  (default min 1x1)
win B 1280,0 1272x716 min 400x200
drag A right +100                # id edge signed-delta
expect A 0,0 1372x1440
expect B 1380,0 1172x716
expect clamp 1372                # optional
```

| Line | Meaning |
|---|---|
| `tolerance N` | The Magnetic coupling tolerance in pixels. |
| `workarea x,y WxH` | The monitor work area. Edges at its boundary never form seams. |
| `win id x,y WxH [min WxH]` | A window by id, with its visual frame and an optional minimum size. |
| `drag id edge delta` | Drag one edge of one window. `edge` is `left`, `right`, `top`, or `bottom`. `delta` is signed and applies to that edge's coordinate. |
| `expect id x,y WxH` | The expected final frame of a window. |
| `expect clamp N` | The expected clamped edge position. |

Rules for the runner:

1. The snapshot is the start frames.
2. Build the seam from the dragged window and edge. The new edge position is the start position plus the delta.
3. Propagate. The final dragged edge is the clamped position, or the unclamped one when there is no seam.
4. Apply the moves.
5. Every window not named in an `expect` line must be unchanged.

## Attraction fixtures

An attraction fixture runs each engine's core attraction (the one the drag controller builds at the start of a drag) step by step. It checks the geometry of [Magnetic attraction](magnetic-attraction.md): snapping, holding, sliding, breakaway, the speed limit, targets, and resizing. The cursor hold (SNAP-070 to SNAP-081) is not geometry and is left to the unit and Application tests.

```text
# comment
attraction distance 16 breakaway 24 speed 600   # optional; also: screen on|off, windows on|off
workarea 0,0 3440x1440
win A 0,0 1280x1440
win B 1340,200 800x600
move B                                           # or: resize B left [top]
step 0   1340,200 800x600 -> 1340,200 800x600    # t free -> held
step 150 1290,200 800x600 -> 1280,200 800x600
drop -> 1280,200 800x600                         # optional, with move only
```

| Line | Meaning |
|---|---|
| `attraction key value ...` | The tunables, in pixels and pixels per second: `distance` (`attraction.distance_px`), `breakaway`, and `speed` (`attraction.max_speed`), and the targets: `screen` and `windows`, each `on` or `off`. Any subset, in any order. The defaults are the settings defaults: 16, 24, 600, on, and on. |
| `move id` | The window is moved: all four edges follow and may be held. |
| `resize id edge [edge]` | The window is resized by its grabbed edges (at most one per axis). Only they move when held (SNAP-090), the window's minimum size applies (SNAP-093), and a line within the pull-in distance of a grabbed edge at the start does not hold it yet (SNAP-092). |
| `step t x,y WxH -> x,y WxH` | At `t` milliseconds since the drag started, Windows puts the window at the first frame (the free position). The second frame is the expected held position. |
| `drop -> x,y WxH` | The expected position after the release snap (SNAP-082): a new attraction, as at the start, given the last step's free frame once. With `move` only. |

Rules for the runner:

1. The windows other than the moved one are the targets. The order of the `win` lines is the z-order, top first: each target is covered by the windows listed before it, except the moved one (SNAP-038).
2. The work area is the only monitor, so all four of its sides are targets when `screen` is on (SNAP-030, SNAP-031).
3. Each step's free frame goes through the same attraction, in order, at its time. Speed comes from these times (SNAP-013), so a step 50 ms after the last one that moves 10 px moves at 200 px per second.
4. The held frame of every step, and the `drop` frame when there is one, must match.

`--print` writes one `step t x,y WxH` line per step with the held frame, and a `drop x,y WxH` line.

## Example: a clamp

```text
# Neighbour has a 1600px minimum: seam stops at 1840, dragged window snaps back to it
workarea 0,0 3440x1440
win A 0,0 1720x1440
win B 1720,0 1720x1440 min 1600x200
drag A right +300
expect A 0,0 1840x1440
expect B 1840,0 1600x1440
expect clamp 1840
```

## Example: something that must not couple

```text
# 40px gap is wider than the 12px tolerance: not coupled
workarea 0,0 3440x1440
win A 0,0 1700x1440
win B 1740,0 1700x1440
drag A right +20
expect A 0,0 1720x1440
```

B is not named in an `expect` line, so the runner checks that it did not move.

## The fixture set

| File | What it checks |
|---|---|
| `01-two-side-by-side` | Two windows, no gap. |
| `02-fancyzones-gaps` | Three columns, 8 px gaps, a split middle column. |
| `03-drag-left-edge-column` | Dragging a left edge. Stacked windows move together. |
| `04-min-width-clamp` | A neighbor's minimum stops the seam. |
| `05-screen-edge-not-a-seam` | The work-area boundary is never a seam. |
| `06-gap-too-wide` | A gap wider than the tolerance does not couple. |
| `07-horizontal-seam` | A top-to-bottom seam. |
| `08-quadrants` | Four windows on one center line. |
| `09-tolerance-override` | A wider tolerance keeps a 20 px gap. |
| `10-conflicting-minimums` | Two neighbors on one seam: the larger minimum stops the seam for both. |
| `11-min-height-clamp` | A neighbor's minimum height stops a horizontal seam. |
| `12-attract-snap-to-window-edge` | A moved window snaps edge to edge within the pull-in distance, then slides along the edge. |
| `13-attract-breakaway` | A held edge breaks away past the breakaway distance, and the guard keeps it from snapping back at once. |
| `14-attract-too-fast` | A window faster than the snapping speed passes the line, and snaps once it moves slowly. |
| `15-attract-aligned-corner` | Stacked windows: edge to edge on one axis and aligned on the other, both at once. |
| `16-attract-screen-edge` | Sides of the work area are targets. |
| `17-attract-targets-off` | With screen edges and windows off as targets, nothing snaps. |
| `18-attract-covered-edge` | Only the visible part of a covered edge attracts. |
| `19-attract-resize-edge` | A resize snaps only the grabbed edge. |
| `20-attract-resize-from-line` | An edge that starts on a line can be dragged off it. |
| `21-attract-resize-min-size` | A line that would leave the window below its minimum width does not hold. |
| `22-attract-drop` | A window dropped near a line, too fast to snap during the drag, is put on it at the release. |
| `23-attract-stop-at-edges` | With a pull-in distance of 0, an edge stops where it reaches a line. |

## Running them

Each engine has a `fixture-runner`:

```powershell
fixture-runner tests/fixtures              # PASS or FAIL per file, exit 1 on any failure
fixture-runner --print tests/fixtures/02-fancyzones-gaps.layout
```

`--print` writes the final frames as `id x,y WxH`, sorted by id, or the steps of an attraction fixture. Parity (`tests/parity/parity.ps1`) and the `compare` target of the build watcher diff the two engines' output.

## Adding a fixture

1. Pick the next number and a short name: `24-your-case.layout`. Attraction fixtures start with `attract-`.
2. Add a comment that says what it checks, with the spec rules it covers.
3. Write the layout, the drag or the steps, and the expected frames. Work the expected frames out from the spec, not from a runner's output.
4. Run both runners. A fixture that fails in one engine is a parity bug.

Never change a fixture's expected output without updating the matching spec rule ([Magnetic coupling](magnetic-coupling.md) or [Magnetic attraction](magnetic-attraction.md)) in the same change.
