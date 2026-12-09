# Benchmarks

The same engine exists in C++ and Rust. The benchmark harness runs both through one scripted workload, so the choice of which build to keep can rest on numbers instead of impressions. The harness lives in `tests/bench/`.

## What is measured

Every run starts one engine, waits until the named pipe answers `{"cmd":"status"}`, runs the scenarios, and ends the engine with `{"cmd":"quit"}`. Engines take turns in a rotating order (cpp, rust; then rust, cpp; and so on), so drift in the machine, such as thermal throttling or a background update, does not favor one build. The first run is a warm-up and is left out of the summary.

| Scenario | What it records | Why it matters |
|---|---|---|
| Startup | Milliseconds from process start until the pipe answers. Private bytes, working set, handles, and threads two seconds later. | The engine starts at sign-in, so a slow or heavy start is felt on every boot. |
| Idle | CPU time, private bytes, working set, handles, threads, GDI objects, and USER objects, sampled every second (five minutes by default). | The engine is always running. Idle cost is the cost most people pay. |
| Drag | Scripted drags of the border between test windows, sent with `SendInput`. Engine CPU time per drag, and the gap in pixels between the dragged edge and the edges that must follow it. | Lag during a drag is what people see. |
| Attract | Magnetic attraction drags with real mouse input: a window moved to another window, a window moved to a side of the screen, and a border resized to another window. The share of drags whose edge ends in the right place, how often and how far a held edge leaves the line, and engine CPU time per drag. | Attraction is felt in every move. A held edge that shakes or ends off the line is what people notice. |
| Slow neighbor | Drags in the `grid` layout where one window on the dragged line is slow to move. The gap of the other windows and the gap of the slow window, reported apart, and the median drag duration. | A busy app, such as File Explorer, can take tens of milliseconds to accept a move. This shows whether one slow window holds up every other window on the line. |
| Soak | Thousands of short drags. The slope of private bytes, handles, GDI objects, and USER objects per 1,000 drags. | A leak that is invisible in one drag shows up here. |
| Size | Exe size and folder size on disk. | Download size and the footprint of the shipped build. |

### How the gap is measured

The harness opens plain top-level windows at exact visible rects (the extended frame bounds, as the engine uses). The `pair` layout has two windows side by side, `row3` has three in a row, and `grid` has four in a 2 by 2 block, where one border has three windows on its line. The harness presses on the resize border of the first window, moves the cursor out and back in steps of 4 px every 8 ms, and releases. While the button is down, a separate thread reads the visible rects of every window as fast as it can. At each reading, the gap is the largest distance between the dragged edge and an edge that should share its line. A gap of 0 means the windows move as one. Reported values are the mean, median (p50), p95, p99, and maximum of all readings, and the share of readings with a gap.

When Windows does not deliver injected mouse input, as on some hosted CI runners, the harness simulates the drag instead (`-DragInput simulated` forces this). It raises the same two window events that Windows raises at the start and the end of a border drag (`EVENT_SYSTEM_MOVESIZESTART` and `EVENT_SYSTEM_MOVESIZEEND`) and resizes the dragged window with `SetWindowPos` in between. The engine sees the same event stream, but Windows' own resize loop does not run. The summary names the input that was used.

The same drags are counted by the engine. The `coupled_drags` field of the pipe status proves the engine engaged: the table shows the share of drags that it coupled.

The gap includes the time the window system needs to apply a move, which is the same for every engine. Compare engines to each other. Do not read the absolute gap as engine latency.

### How a slow window is simulated

In the slow neighbor scenario, the last window on the dragged line of the `grid` layout runs on its own thread with its own message loop, like a window of another app. Before each change that moves or sizes it, its window procedure waits `-SlowMs` milliseconds (50 by default) in `WM_WINDOWPOSCHANGING`. Any call that moves it waits that long for it. The other windows answer at once. The table reports the worst gap of the other windows and the gap of the slow window separately. A fast gap close to the one in the plain `grid` drag means the slow window does not hold up the rest of the line.

### How attraction is checked

The `apart` layout has two windows 120 px apart, farther than the coupling tolerance and the pull-in distance. The `edge` layout has one window 120 px from a side of the work area that no other monitor shares, tried in the order left, right, bottom, top. For each kind of drag, the harness presses on the title bar (a move) or the right border (a resize) of the first window and moves the mouse toward the line in relative steps of 4 px every 8 ms, about 500 px per second, slower than the snapping speed.

Each kind runs two ways. A held drag goes past the line by half the breakaway distance, so the edge must end on the line. A breakaway drag goes past it by twice the breakaway distance, so the edge must leave the line and end under the cursor, at the offset from the cursor it had at the press. While an edge is held, the cursor is held with it, so after a breakaway the cursor and the window are short of the mouse's own travel by about the breakaway distance (SNAP-073). A drag that ends more than 1 px off, or that moves the other window, is an error, and the harness exits with code 1.

Consecutive presses alternate between two points 40 px apart, because a press on the spot of the last release within the double-click time is a double-click, which does not start a resize. A press that does not start a resize is tried once more. The soak counts the drags that needed a second press and the drags that failed twice, and goes on. Distances are scaled by the window's DPI, like the engine scales them.

More cases drag windows of other kinds, each on its own thread like another app's window. The DPI cases create the dragged window as per-monitor aware, system aware, or DPI unaware. On a scaled display Windows scales a DPI-unaware window itself, as it does for Device Manager, so the window works in its own coordinates and its positions round to whole pixels of its own scale. On a display at 100 percent these cases behave like the first ones. The slow cases make the dragged window wait `-AttractSlowMs` milliseconds (50 by default) before each move, so it falls behind the cursor like a slow app. One case combines both. `-AttractCases` picks the cases to run, and the table shows the DPI Windows reports for each dragged window.

While a held drag is past the line, a separate thread reads the dragged edge as fast as it can. The table shows the share of readings with the edge off the line and the largest distance. A few readings off the line are a visible settle. A large distance is a jump.

Real mouse moves are relative, so pointer acceleration and the pointer speed would change how far each step goes. For each attraction drag the harness turns acceleration off and sets the speed to 1:1, for this session only, and puts both back after the drag. Some PCs still scale relative movement by the display scale, so before each drag the harness measures how far 100 units move the cursor and sizes its steps to match. The summary names the scale when it is not 1. Simulated drags cannot drive the pointer hook, so the attraction scenario is skipped when drags are simulated.

### What is not measured

Context switches and wake-ups are not recorded, because Windows does not expose them per process without an event trace. Idle CPU time and thread counts stand in for them. Time to the first tray icon is not recorded.

## Run it on your PC

Use a quiet machine. Close or minimize other apps, plug in the power, and leave the mouse alone: the drag scenarios take over the cursor, and the edges of other windows are attraction targets too.

1. Quit any running Magnetic Borders. The harness refuses to start when an engine is running, because the engines share one pipe name and one single-instance mutex.
2. Build and stage the two engines.

    ```powershell
    ./build.ps1 cpp,rust -Stage
    ```

3. Run the benchmark.

    ```powershell
    pwsh tests/bench/bench.ps1
    ```

    The defaults are five measured runs per engine, five minutes of idle, 20 drags in each layout, 10 attraction drags of each kind and way, and a soak of 2,000 drags. That takes about an hour and a half. For a quick check, use the short form, which the build watcher also runs for a `compare` request.

    ```powershell
    pwsh tests/bench/compare.ps1
    ```

The harness uses the builds in `artifacts/local/x64/` first and `artifacts/<target>/x64/` second. Pass `-CppExe` and `-RustExe` to name other files. Other useful parameters are `-Engines`, `-Runs`, `-Scenarios`, `-IdleSeconds`, `-Drags`, `-Layouts`, `-AttractDrags`, `-AttractCases`, `-AttractSlowMs`, `-SlowMs`, `-SoakDrags`, and `-OutDir`. To run only the attraction checks:

```powershell
pwsh tests/bench/bench.ps1 -Runs 1 -Warmups 0 -Scenarios attract -AttractDrags 5
```

To run only the slow neighbor drags:

```powershell
pwsh tests/bench/bench.ps1 -Runs 3 -Warmups 0 -Scenarios slow
```

For the length of the run, the harness replaces `%LOCALAPPDATA%\MagneticBorders\settings.json` with the default settings and puts the original back at the end. Pass `-KeepSettings` to leave the file alone.

Run the harness with `pwsh tests/bench/bench.ps1`, as above, so each run starts a new PowerShell session. A session keeps the rig (`tests/common/WindowRig.cs`) it compiled first, so the harness stops with an error when that file changed since then.

Results go to `artifacts/bench/`: `results.json` has every run and every metric, and `summary.md` has the table.

### On a virtual machine or a second PC

A second PC is a good second opinion, and a virtual machine is useful for repeatable runs, with caveats. Use a signed-in, unlocked desktop session. A locked session or a disconnected remote desktop session has no input desktop, and the harness falls back to simulated drags or, when it cannot create windows, reports `skipped: no interactive desktop`. Give the machine at least two cores and run it at 100 percent display scaling. Copy `tests/bench/`, `tests/common/WindowRig.cs` (to `tests/common/`), and the two published engine folders (`cpp` and `rust`), then pass the exe paths with `-CppExe` and `-RustExe`. PowerShell 7 is the only requirement. There are no packages to install.

## Run it in GitHub Actions

The **Benchmark** workflow (`.github/workflows/bench.yml`) builds the two engines for x64 and ARM64, runs the harness on a hosted x64 runner and on a Windows 11 on ARM runner, and puts the table on the run page. Start it from Actions with **Run workflow**, and pick the number of runs, the idle seconds, and the soak length.

Hosted runners are shared virtual machines, so absolute numbers are noisy. Use them for trends between commits and for leaks, which show up as a steady slope in handles, GDI objects, USER objects, or private bytes, whatever the speed of the machine. Use a quiet local machine for the numbers that decide anything. If a runner cannot create windows at all, the drag, attraction, and soak rows say `skipped: no interactive desktop`, and the rest of the table is still filled in.

## Reading the results

- Each cell is the median of the measured runs, with the lowest and highest run in brackets. A wide bracket means the machine was noisy: run again before drawing a conclusion.
- Lower is better, except where a row says higher is better. The attraction rows for drags that ended right must be 100 percent.
- Differences of a few percent in startup, memory, or CPU time are noise. Look for a factor of two.
- A soak slope close to zero is healthy. A steady positive slope in handles, GDI objects, or USER objects is a leak, even a small one, because the engine runs for weeks.
- A drag row with a gap of 0 at p95 and a maximum of a few pixels means the neighbors keep up. A large maximum with a small p95 is a single stall, such as a garbage collection or a busy window of another app.
- `coupled` below 100 percent means some drags were not coupled. Check the window layout and the engine log before trusting the lag numbers.

## Other factors in the decision

Speed and size are only part of the choice of which engine to keep. The numbers sit next to these questions.

- **Maintainability.** How easily can a new contributor read, change, and test the code? Which language will the maintainer still want to use in five years?
- **Memory safety.** Rust rules out whole classes of memory bugs by design. The C++ build relies on review, clang-tidy, and tests.
- **PowerToys candidacy.** PowerToys is a C++ and C# code base. A C++ engine fits the existing utilities and their conventions most directly. See [Architecture](architecture.md) for how the engine and the settings app are split.
- **Build complexity.** Toolchain installs, build time, lock files, and how reproducible the build is. See the [build scripts](https://github.com/VoltageSolutions/MagneticBorders/tree/main/eng).
- **CodeQL findings.** The number and severity of open alerts for each language, and how much the queries for each language can see.
