# Parity

The C++ and Rust engines must behave identically. Shared `.layout` fixtures define the geometry, the layer layout is the same in both, and a comparison measures what differs: memory, speed, and clarity. A behavior change lands in both engines in the same change.

## Why two engines

Magnetic Borders is built as the same engine in two languages to compare them for clarity, memory use, and responsiveness. C++ is the main engine and the PowerToys candidate, since FancyZones and the PowerToys module interface are C++. Rust is the comparison build (D-020).

## Behavior

| ID | Rule |
|---|---|
| PAR-001 | Both engines must pass every fixture in `tests/fixtures/`. |
| PAR-002 | A behavior change must land in both engines in the same change, with a fixture when it is geometric. |
| PAR-003 | Both engines must implement the same [contract](contract.md), so the settings app works with each. |
| PAR-004 | Both engines must log the same events with the same shape (the log lines in the [engine spec](engine.md)). |
| PAR-005 | Both engines must use the same mutex name, pipe name, and data directory. Neither engine touches the startup entry (D-019). |

## Structure

| ID | Rule |
|---|---|
| PAR-010 | Each engine must have the folders `core/`, `app/`, `win32/`, and `host/`, plus `fixture-runner/`. The C++ engine's tests must be in `tests/cpp/`; the Rust engine's unit tests must be in the files they test. |
| PAR-011 | Dependencies must point inward only: core, then app, then win32, then host. |
| PAR-012 | `core/` and `app/` must not use Win32 types. |
| PAR-013 | Ports must have the same names across languages, adapted to the language's casing. |
| PAR-014 | Each engine must have exactly one global slot for routing the hook callback. |

## Fixtures

| ID | Rule |
|---|---|
| PAR-020 | Each engine must ship a `fixture-runner` that accepts a file or a folder and prints `PASS <file>` or `FAIL <file>: <reason>`, and exits 1 on any failure. |
| PAR-021 | `fixture-runner --print <file>` must print the final frames as `id x,y WxH`, sorted by id, so the two outputs can be diffed. |
| PAR-022 | The comparison step must report any difference between the two engines' printed output for any fixture as a failure. |
| PAR-023 | A fixture's expected output must not change without updating the matching spec rule. |

## Quality gates

| ID | Rule |
|---|---|
| PAR-030 | C++ must build with `/W4` and no warnings. |
| PAR-031 | Rust must pass `cargo clippy` with no warnings. |
| PAR-032 | Retired. |
| PAR-033 | Each engine's unit tests must cover settings parsing, pipe request handling, and the controller with fake ports (trailing flush, Settle learning a minimum, Verify re-applying a snap-back). |

## Performance comparison

| ID | Rule |
|---|---|
| PAR-040 | Comparisons must run the same scripted workload on both engines. |
| PAR-041 | A comparison must report at least working set, handle and GDI counts, idle CPU, neighbor lag (p50, p95, max), startup time, and exe size. |
| PAR-042 | Neighbor lag should be under 20 ms at p95 for the test apps. |
| PAR-043 | Retired. |
