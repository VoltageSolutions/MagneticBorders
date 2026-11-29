# Troubleshooting

## Which engine is your Magnetic Borders running?

If you grab one of the posted releases for Magnetic Borders, you're running the C++ (cpp) build of the application. You may however have chosen one of the alternative builds (an app engine). When asking for support, be sure to identify which build of the app you're using.

## Find the log

Magnetic Borders writes a log to `%LOCALAPPDATA%\MagneticBorders\logs\<engine>.log`. The `<engine>` part is `cpp` or `rust`. The engine trims the file at startup if it is over 1 MB. While it runs, a log that passes 8 MB moves to `<engine>.log.1` and a new one starts.

Each drag writes one line with the grabbed edges and the windows that joined. If you report a bug, attach the log and say which engine you ran.

To watch the log live, start the engine from a terminal with `--console`.

## Turn on detailed logging

Detailed (verbose) logging records every window Magnetic Borders considers, every move it makes, and every snap. Turn it on while you reproduce a problem, then turn it off again.

1. Open `%LOCALAPPDATA%\MagneticBorders\settings.json` in a text editor such as Notepad.
1. Add `"logging": { "verbose": true }` inside the outer braces, with a comma after the line before it. For example:

    ```json
    {
      "schema": 1,
      "enabled": true,
      "logging": { "verbose": true }
    }
    ```

1. Save the file. Magnetic Borders picks up the change within a moment, with no restart, and writes `verbose logging on` to its log.
1. Reproduce the problem.
1. Set `"verbose"` back to `false` and save.

You can also start the engine from a terminal with `--verbose`, for example `MagneticBorders.Cpp.exe --verbose`. That turns detailed logging on for that run only and leaves `settings.json` alone.

## Coupled windows flicker while I drag, or the flyout has a white border

Both can depend on the graphics hardware, the display scaling, and the Windows transparency and power settings, so the log records them. To capture one:

1. [Turn on detailed logging](#turn-on-detailed-logging).
1. Drag a shared border until the flicker shows, then open the flyout from the notification area icon until the white border shows.
1. Attach `%LOCALAPPDATA%\MagneticBorders\logs\<engine>.log` and `%LOCALAPPDATA%\MagneticBorders\logs\settings.log`.
1. Turn detailed logging off again.

The [engine spec](spec/engine.md#diagnostics) explains each line of the engine log, and the [settings app spec](spec/settings-app.md#diagnostics) explains each line of `settings.log`.

## Nothing happens when I drag

Magnetic Borders follows the location updates Windows sends while you drag. If this Windows option is off, Windows won't send update events until you let go. This prevents Magnetic Borders from working. MB will write a warning to its log at startup if this option is off.

You can reconfigure this in Advanced System Properties.

1. Open System properties, either from the Settings app or the keystroke Windows key + Pause.
1. Select **Advanced system settings**.
1. Select the **Advanced** tab, and in the **Performance** section, click on **Settings**.
1. On the **Visual Effects** tab, ensure to check **Show window contents while dragging**.

## Elevated administrative applications

Windows blocks a normal program from moving an application window elevated to administrator. Windows "refuses" Magnetic Borders from changing the app window's size. When this happens, MB selects this app as excluded until MB restarts. The other windows keep working.

To couple an elevated window, you must elevate Magnetic Borders. This is risky and I don't recommend it.

## A window snaps past an edge, or doesn't snap

Magnetic attraction only starts holding an edge while the window moves at the **Snapping speed** or slower, and it lets go once you pull past the **Breakaway distance**. On some machines a snap can land a few pixels off and then correct itself.

To report it, [turn on detailed logging](#turn-on-detailed-logging), move the window until it happens, and attach the log. To stop snapping, turn off **Magnetic attraction** in the flyout.

## A neighbor stops before my window does

The neighbor reached its minimum or maximum size.

## I can't start a second instance of Magnetic Borders

And you shouldn't! Only one at a time. If you're intending to test different engines, shut down the first instance of MB.
