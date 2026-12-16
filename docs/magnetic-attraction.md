# Magnetic attraction

Magnetic attraction snaps a window against the edge of the screen, the taskbar, or another window while you move or resize it. It works like window alignment on macOS.

!!! example "GIF: moving a window toward a screen edge and snapping against it"
    File: `assets/gifs/attraction-edge.gif`

## How to use it

Move a window slowly toward another window or the edge of the screen. When its edge comes within the **Pull-in distance** (16 pixels by default), it snaps flush and holds there.

- **Slide.** While an edge is held, keep moving along it. The window slides against the edge without letting go, so you can line it up exactly where you want. Your pointer stays on the edge too, like a detent, so small sideways movements don't shake the window.
- **Corners.** A window can be held on two edges at once, such as the side of another window and the top of the screen.
- **Line up.** When you stack one window above another, their left and right sides snap into line. Windows side by side line up their tops and bottoms.
- **Pull free.** Keep pushing past the edge. Once you have pushed past the **Breakaway distance** (24 pixels by default), the window lets go and moves with your pointer again. To snap to the same edge again, move away from it first.
- **Stop instead of snap.** Choose the **Stop at edges** style, or set the **Pull-in distance** to 0, and a window no longer jumps onto an edge. It stops when its edge reaches another edge, the way windows do on macOS, and pulls free after the breakaway distance as usual. At any setting, a window that jumps past an edge between two mouse updates still stops on it.
- **Move past.** A window moving faster than the **Snapping speed** never starts to snap, so a quick move across the screen doesn't catch on everything it passes.
- **Resize.** Drag a window's border toward another window or the edge of the screen, and the border snaps to it the same way, with the same settings. A border you start on an edge can always be dragged off it. A border coupled to a neighbor by [Magnetic coupling](magnetic-coupling.md) moves the neighbor instead.
- **Grab And Move.** Turn on **Work with Grab And Move** to snap windows you move or resize with PowerToys Grab And Move. It's off by default. Grab And Move moves the window itself, so nothing snaps while you drag. When you let go near an edge, within the **Pull-in distance**, the window snaps onto it. A resize snaps only the edge you dragged.

## Limits

- There is no key to skip snapping, because Shift, Ctrl, Alt, and Win belong to FancyZones, Windows, and Grab And Move. Move faster instead.
- Only the edges you can see attract. A window hidden behind others doesn't pull yours.
- A window only snaps to windows on the same monitor, and the border between two monitors is not an edge.
- While a window is held, your pointer is held with it. This keeps the window steady.
- If Windows Snap or FancyZones places the window when you let go, their placement wins.
- Grab And Move moves and resizes windows itself, so with **Work with Grab And Move** on, a window snaps only when you let go. It doesn't hold or slide along an edge during the drag, and Magnetic coupling doesn't resize its neighbors.
