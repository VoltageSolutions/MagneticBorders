// Test windows and mouse input for the benchmark (tests/bench/bench.ps1, which compiles it at run time with Add-Type) and
// the Application tests (tests/application, which compile it into the test project). It has no dependencies beyond
// the .NET runtime that PowerShell 7 ships with. It provides three things:
//   Rig   - plain top-level windows at exact visible rects, scripted border drags with SendInput, lag sampling, and
//           Magnetic attraction drags (Attract).
//   Pipe  - one request and one response line on the engine's named pipe.
//   Proc  - GDI and USER object counts of a process.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MagneticBorders.TestRig
{
    /// <summary>The desktop or the input path is not usable, for example in a session without an interactive desktop.</summary>
    public sealed class RigException : Exception
    {
        public RigException(string message) : base(message) { }
    }

    internal static class Native
    {
        internal delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public WndProc lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")]
        internal static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);

        [StructLayout(LayoutKind.Sequential)]
        internal struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool UnregisterClass(string name, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        internal static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);

        [DllImport("user32.dll")]
        internal static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll")]
        internal static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("user32.dll")]
        internal static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr GetModuleHandle(string name);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hwnd, int cmd);

        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        internal static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint SendInput(uint count, INPUT[] inputs, int size);

        [DllImport("user32.dll")]
        internal static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SystemParametersInfo(uint action, uint param, out RECT rect, uint flags);

        [DllImport("user32.dll")]
        internal static extern uint GetGuiResources(IntPtr process, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern void NotifyWinEvent(uint winEvent, IntPtr hwnd, int idObject, int idChild);

        [DllImport("user32.dll")]
        internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PhysicalToLogicalPointForPerMonitorDPI(IntPtr hwnd, ref POINT point);

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("shcore.dll")]
        internal static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);

        [DllImport("winmm.dll")]
        internal static extern uint timeBeginPeriod(uint ms);

        [DllImport("winmm.dll")]
        internal static extern uint timeEndPeriod(uint ms);
    }

    /// <summary>Summary of window-edge disagreement samples, in pixels.</summary>
    public sealed class Lag
    {
        public int Samples;
        public double Mean;
        public double P50;
        public double P95;
        public double P99;
        public int Max;
        public double DisagreePct;
    }

    /// <summary>The outcome of one scripted drag.</summary>
    public sealed class DragResult
    {
        public int Steps;
        public double DurationMs;
        public int MaxTravelPx;
        public int[] Gaps = new int[0];
        /// <summary>With a slow window: the worst gap of the other neighbors per sample.</summary>
        public int[] FastGaps = new int[0];
        /// <summary>With a slow window: the slow window's own gap per sample.</summary>
        public int[] SlowGaps = new int[0];
    }

    /// <summary>The outcome of one Magnetic attraction drag.</summary>
    public sealed class AttractResult
    {
        /// <summary>
        /// The dragged edge ended where it should: on the line when held; after a breakaway, off the line and at the same
        /// offset from the cursor as at the press (with the pointer hook, the cursor stays with the window, SNAP-073).
        /// </summary>
        public bool Ok;
        /// <summary>Where the dragged edge ended, minus where it should have ended, in pixels.</summary>
        public int ErrorPx;
        /// <summary>A window that is not dragged moved, which means Magnetic coupling took the drag.</summary>
        public bool OtherMoved;
        /// <summary>Samples taken while the edge should be on the line (held drags only).</summary>
        public int HoldSamples;
        /// <summary>Of those, samples with the edge off the line.</summary>
        public int HoldOff;
        /// <summary>The largest distance of the edge from the line while it should be on it.</summary>
        public int HoldMaxPx;
        public double DurationMs;
        /// <summary>Cursor pixels per unit of relative mouse movement, measured before the drag.</summary>
        public double PointerScale;
    }

    /// <summary>Open test windows at exact visible rects and drag the border between them.</summary>
    public sealed class Rig : IDisposable
    {
        private const uint WmQuit = 0x0012;
        private const uint WmNcHitTest = 0x0084;
        private const int HtRight = 11;
        private const int HtCaption = 2;
        private const uint SpiGetMouse = 0x0003;
        private const uint SpiSetMouse = 0x0004;
        private const uint SpiGetMouseSpeed = 0x0070;
        private const uint SpiSetMouseSpeed = 0x0071;
        private const int DwmaExtendedFrameBounds = 9;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint EventSystemMoveSizeStart = 0x000A;
        private const uint EventSystemMoveSizeEnd = 0x000B;
        private const uint MouseMove = 0x0001;
        private const uint MouseLeftDown = 0x0002;
        private const uint MouseLeftUp = 0x0004;
        private const uint MouseVirtualDesk = 0x4000;
        private const uint MouseAbsolute = 0x8000;

        private const uint WmWindowPosChanging = 0x0046;
        private static readonly Native.WndProc s_proc = DefProc;
        private static readonly Native.WndProc s_slowProc = SlowProc;
        private static int s_slowMs;
        private readonly string _layout;
        private static int s_count;
        private readonly string _className = "MbRigWindow" + Process.GetCurrentProcess().Id + "_" + Interlocked.Increment(ref s_count);
        private readonly List<IntPtr> _windows = new List<IntPtr>();
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private Native.RECT[] _targets = new Native.RECT[0];
        private Native.RECT[] _insets = new Native.RECT[0];
        private bool _dwm = true;
        private int[] _members = new int[0];
        private bool[] _memberLeft = new bool[0];
        private string _side = string.Empty;
        private int _presses;
        private Native.RECT _work;
        private Thread _thread;
        private uint _threadId;
        private readonly int _slowMs;
        private readonly string _draggedAwareness;
        private readonly int _draggedSlowMs;
        private int _slowIndex = -1;
        // The window that runs on its own thread, like another app's window, or -1.
        private int _ownIndex = -1;
        private Thread _slowThread;
        private uint _slowThreadId;
        private Exception _error;

        private Rig(string layout, int slowMs, string draggedAwareness, int draggedSlowMs)
        {
            _layout = layout;
            _slowMs = slowMs;
            _draggedAwareness = draggedAwareness;
            _draggedSlowMs = draggedSlowMs;
        }

        /// <summary>The index of the slow window, or -1 when no window is slow.</summary>
        public int SlowWindow { get { return _slowIndex; } }

        /// <summary>The DPI Windows reports for the dragged window: 96 for a window that does not support scaling.</summary>
        public int DraggedDpi { get { return (int)Native.GetDpiForWindow(_windows[0]); } }

        /// <summary>The effective DPI of the monitor a window is on (MDT_EFFECTIVE_DPI), or 96 when Windows cannot tell.</summary>
        private static uint MonitorDpi(IntPtr hwnd)
        {
            IntPtr monitor = Native.MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
            uint dpiX, dpiY;
            return Native.GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 && dpiX != 0 ? dpiX : 96;
        }

        /// <summary>
        /// When true, Drag does not use the mouse. It announces the start and the end of a resize with NotifyWinEvent
        /// (EVENT_SYSTEM_MOVESIZESTART and EVENT_SYSTEM_MOVESIZEEND, which Windows raises for a real border drag) and
        /// resizes the dragged window with SetWindowPos in between. Engines see the same events as in a real drag,
        /// but Windows' own resize loop does not run.
        /// </summary>
        public bool Simulated { get; set; }

        /// <summary>The number of windows in the layout.</summary>
        public int Count { get { return _windows.Count; } }

        /// <summary>The number of windows whose edge is on the dragged seam.</summary>
        public int MemberCount { get { return _members.Length; } }

        /// <summary>For the edge layout: the side of the work area the window is dragged to (left, right, top, or bottom).</summary>
        public string Side { get { return _side; } }

        /// <summary>Screen size and system DPI, for the report.</summary>
        public static string Describe()
        {
            TrySetDpiAware();
            return Native.GetSystemMetrics(0) + "x" + Native.GetSystemMetrics(1) + " at " + Native.GetDpiForSystem() + " dpi";
        }

        /// <summary>Creates the windows of a layout: pair, row3, grid, apart, or edge. Throws RigException when no window can be created.</summary>
        public static Rig Open(string layout)
        {
            return Open(layout, 0);
        }

        /// <summary>
        /// Like <see cref="Open(string)"/>, with the last window on the dragged seam made slow when <paramref name="slowMs"/>
        /// is above 0 and the seam has at least two other windows. The slow window runs on its own thread, like another
        /// app, and waits <paramref name="slowMs"/> milliseconds in WM_WINDOWPOSCHANGING before each move or resize, like
        /// a busy app such as Explorer. Anything that moves it waits that long for it.
        /// </summary>
        public static Rig Open(string layout, int slowMs)
        {
            return Start(new Rig(layout, Math.Max(0, slowMs), null, 0));
        }

        /// <summary>
        /// Like <see cref="Open(string)"/>, with the dragged window (window 0) on its own thread, like another app's
        /// window. <paramref name="awareness"/> is the DPI awareness it is created with: pmv2 (per monitor v2), pm
        /// (per monitor), system, unaware, or gdiscaled (unaware, scaled by GDI). Windows scales a window that is not
        /// per-monitor aware itself, as it does for apps such as Device Manager. With <paramref name="slowMs"/> above
        /// 0 the window waits that long in WM_WINDOWPOSCHANGING before each move or resize, so during a drag it falls
        /// behind the cursor.
        /// </summary>
        public static Rig OpenDragged(string layout, string awareness, int slowMs)
        {
            if (AwarenessContext(awareness) == IntPtr.Zero) { throw new ArgumentException("unknown DPI awareness: " + awareness); }
            return Start(new Rig(layout, 0, awareness, Math.Max(0, slowMs)));
        }

        private static IntPtr AwarenessContext(string awareness)
        {
            switch (awareness)
            {
                case "unaware": return new IntPtr(-1);
                case "system": return new IntPtr(-2);
                case "pm": return new IntPtr(-3);
                case "pmv2": return new IntPtr(-4);
                case "gdiscaled": return new IntPtr(-5);
                default: return IntPtr.Zero;
            }
        }

        private static Rig Start(Rig rig)
        {
            TrySetDpiAware();
            rig._thread = new Thread(rig.Run) { IsBackground = true, Name = "MbRigWindows" };
            rig._thread.Start();
            if (!rig._ready.Wait(15000))
            {
                throw new RigException("timed out creating the test windows");
            }
            if (rig._error != null)
            {
                throw new RigException("could not create the test windows: " + rig._error.Message);
            }
            return rig;
        }

        /// <summary>Closes the windows and ends the window thread.</summary>
        public void Dispose()
        {
            foreach (IntPtr h in _windows) { int ignored; s_minWidth.TryRemove(h, out ignored); }
            if (_slowThread != null && _slowThreadId != 0)
            {
                Native.PostThreadMessage(_slowThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
                _slowThread.Join(3000);
                _slowThread = null;
            }
            if (_thread != null && _threadId != 0)
            {
                Native.PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
                _thread.Join(3000);
                _thread = null;
            }
        }

        /// <summary>Visible frame (DWMWA_EXTENDED_FRAME_BOUNDS) of window <paramref name="index"/> as left, top, right, bottom.</summary>
        public int[] Frame(int index)
        {
            Native.RECT r = Visible(_windows[index]);
            return new[] { r.Left, r.Top, r.Right, r.Bottom };
        }

        /// <summary>
        /// Moves window <paramref name="index"/>'s layout rect right by <paramref name="dx"/> pixels (left when negative)
        /// and puts every window back at its layout rect, so a test can try a line at each pixel of a scaled window's
        /// rounding step.
        /// </summary>
        public void ShiftTarget(int index, int dx)
        {
            Native.RECT t = _targets[index];
            _targets[index] = Box(t.Left + dx, t.Top, t.Right + dx, t.Bottom);
            Reset();
        }

        /// <summary>Puts every window back at its layout rect.</summary>
        public void Reset()
        {
            for (int i = 0; i < _windows.Count; i++)
            {
                Native.RECT t = _targets[i];
                Native.RECT n = _insets[i];
                Native.SetWindowPos(_windows[i], IntPtr.Zero, t.Left - n.Left, t.Top - n.Top, (t.Right - n.Right) - (t.Left - n.Left), (t.Bottom - n.Bottom) - (t.Top - n.Top), SwpNoZOrder | SwpNoActivate);
            }
        }

        /// <summary>
        /// Drags the right border of the first window out by <paramref name="amplitudePx"/> and back, in steps of
        /// <paramref name="stepPx"/> every <paramref name="stepMs"/> milliseconds. While the button is down it samples, as fast
        /// as it can, the largest disagreement between the dragged edge and the edges of the windows on the same line.
        /// </summary>
        public DragResult Drag(int amplitudePx, int stepPx, int stepMs, int settleMs, bool recordLag)
        {
            try
            {
                return DragOnce(amplitudePx, stepPx, stepMs, settleMs, recordLag, true);
            }
            catch (RigException) when (!Simulated)
            {
                // One retry: a press that did not start a resize is reported only when it happens twice in a row.
                Retries++;
                Thread.Sleep(250);
                return DragOnce(amplitudePx, stepPx, stepMs, settleMs, recordLag, true);
            }
        }

        /// <summary>
        /// Drags the right border of the first window out by <paramref name="offsetPx"/> and lets go there, so the windows
        /// stay where the drag left them (read them with <see cref="Frame"/>). Same steps and retry as <see cref="Drag"/>.
        /// </summary>
        public DragResult DragOut(int offsetPx, int stepPx, int stepMs, int settleMs)
        {
            try
            {
                return DragOnce(offsetPx, stepPx, stepMs, settleMs, false, false);
            }
            catch (RigException) when (!Simulated)
            {
                Retries++;
                Thread.Sleep(250);
                return DragOnce(offsetPx, stepPx, stepMs, settleMs, false, false);
            }
        }

        /// <summary>
        /// Drags window <paramref name="index"/> by its title bar, from where it is now, until the cursor reaches
        /// (<paramref name="toX"/>, <paramref name="toY"/>) in paced steps, then lets go. With <paramref name="shift"/>,
        /// Shift is held from before the press until after the release, the way FancyZones drops a window into the zone
        /// under the cursor. Real input only.
        /// </summary>
        public void DragCaptionTo(int index, int toX, int toY, bool shift)
        {
            RequireRealInput();
            Native.POINT grab = Aim(true, index);
            PressAndDrag(grab, toX - grab.X, toY - grab.Y, shift);
        }

        /// <summary>
        /// Drags window <paramref name="index"/> by its title bar, from where it is now, by (<paramref name="dx"/>,
        /// <paramref name="dy"/>) pixels in paced steps, then lets go. Real input only.
        /// </summary>
        public void DragCaptionBy(int index, int dx, int dy)
        {
            RequireRealInput();
            Native.POINT grab = Aim(true, index);
            PressAndDrag(grab, dx, dy, false);
        }

        /// <summary>
        /// Drags the right border of window <paramref name="index"/>, from where it is now, by <paramref name="dx"/>
        /// pixels in paced steps, then lets go. Unlike <see cref="DragOut"/>, the windows stay where they are before
        /// the drag. Real input only.
        /// </summary>
        public void DragRightBorder(int index, int dx)
        {
            RequireRealInput();
            Native.POINT grab = Aim(false, index);
            PressAndDrag(grab, dx, 0, false);
        }

        /// <summary>Moves window <paramref name="index"/>'s visible frame to the given rectangle without a drag.</summary>
        public void Place(int index, int left, int top, int right, int bottom)
        {
            _targets[index] = Box(left, top, right, bottom);
            Reset();
        }

        /// <summary>
        /// Moves window <paramref name="index"/> by (<paramref name="dx"/>, <paramref name="dy"/>) the way PowerToys
        /// Grab And Move does, which no injected input can drive: an overlay window of Grab And Move's class shows over
        /// the window, the window moves with asynchronous SetWindowPos calls every 16 ms with no move/size loop, and
        /// the overlay follows it. Then nothing moves for <paramref name="holdMs"/> milliseconds, as when the mouse
        /// button is held still, and the overlay is hidden, as at the release. Returns the visible frame read at the
        /// end of the hold, before the release.
        /// </summary>
        public int[] MoveLikeGrabAndMove(int index, int dx, int dy, int holdMs)
        {
            return GrabAndMove(index, dx, dy, false, holdMs);
        }

        /// <summary>
        /// Like <see cref="MoveLikeGrabAndMove"/>, but resizes window <paramref name="index"/> from its right edge by
        /// <paramref name="dx"/> pixels, with Grab And Move's two resize overlays over its visible frame.
        /// </summary>
        public int[] ResizeRightLikeGrabAndMove(int index, int dx, int holdMs)
        {
            return GrabAndMove(index, dx, 0, true, holdMs);
        }

        private const uint SwpShowWindow = 0x0040;
        private const uint SwpAsyncWindowPos = 0x4000;
        private const int SwHide = 0;
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        // WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, as Grab And Move creates its overlays.
        private const uint OverlayExStyle = 0x00080000 | 0x00000008 | 0x00000080 | 0x08000000;
        private const uint WsPopup = 0x80000000;
        private static readonly object s_overlayGate = new object();
        private static bool s_overlayClasses;

        private static IntPtr CreateOverlay(string cls)
        {
            lock (s_overlayGate)
            {
                if (!s_overlayClasses)
                {
                    foreach (string name in new[] { "GrabAndMove_Overlay", "GrabAndMove_ResizeFill", "GrabAndMove_ResizeBorder" })
                    {
                        var wc = new Native.WNDCLASSEX
                        {
                            cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                            lpfnWndProc = s_proc,
                            hInstance = Native.GetModuleHandle(null),
                            lpszClassName = name,
                        };
                        Native.RegisterClassEx(ref wc); // 0 when the class exists, which is fine
                    }
                    s_overlayClasses = true;
                }
            }
            IntPtr h = Native.CreateWindowEx(OverlayExStyle, cls, string.Empty, WsPopup, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
            if (h == IntPtr.Zero) { throw new RigException("could not create a Grab And Move overlay (error " + Marshal.GetLastWin32Error() + ")"); }
            return h;
        }

        private static void PlaceOverlay(IntPtr overlay, Native.RECT r, bool show)
        {
            Native.SetWindowPos(overlay, HwndTopmost, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SwpNoActivate | (show ? SwpShowWindow : 0));
        }

        private int[] GrabAndMove(int index, int dx, int dy, bool resize, int holdMs)
        {
            const int steps = 30;
            // Above other windows, so the window it is dropped next to is not covered (SNAP-038).
            RaiseAll();
            Thread.Sleep(30);
            IntPtr target = _windows[index];
            Native.RECT start;
            Native.GetWindowRect(target, out start);
            Native.RECT frame = Visible(target);
            // A move shows one overlay over the window rectangle; a resize shows two over the visible frame.
            var overlays = resize
                ? new[] { CreateOverlay("GrabAndMove_ResizeFill"), CreateOverlay("GrabAndMove_ResizeBorder") }
                : new[] { CreateOverlay("GrabAndMove_Overlay") };
            try
            {
                Native.RECT shown = resize ? frame : start;
                foreach (IntPtr o in overlays) { PlaceOverlay(o, shown, true); }
                Thread.Sleep(30);
                for (int i = 1; i <= steps; i++)
                {
                    int mx = dx * i / steps, my = dy * i / steps;
                    if (resize)
                    {
                        Native.SetWindowPos(target, IntPtr.Zero, start.Left, start.Top, (start.Right + mx) - start.Left, start.Bottom - start.Top, SwpNoZOrder | SwpNoActivate | SwpAsyncWindowPos);
                        shown = Box(frame.Left, frame.Top, frame.Right + mx, frame.Bottom);
                    }
                    else
                    {
                        Native.SetWindowPos(target, IntPtr.Zero, start.Left + mx, start.Top + my, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpAsyncWindowPos);
                        shown = Box(start.Left + mx, start.Top + my, start.Right + mx, start.Bottom + my);
                    }
                    foreach (IntPtr o in overlays) { PlaceOverlay(o, shown, false); }
                    Thread.Sleep(16);
                }
                Thread.Sleep(Math.Max(holdMs, 50));
                Native.RECT held = Visible(target);
                foreach (IntPtr o in overlays) { Native.ShowWindow(o, SwHide); }
                Thread.Sleep(600);
                return new[] { held.Left, held.Top, held.Right, held.Bottom };
            }
            finally
            {
                foreach (IntPtr o in overlays) { Native.DestroyWindow(o); }
            }
        }

        private void RequireRealInput()
        {
            if (Simulated) { throw new InvalidOperationException("this drag needs real mouse input"); }
        }

        // Presses, moves the cursor by (dx, dy) in 30 steps 25 ms apart (as a hand does, about the pace the runner
        // probes used), waits, and releases. Shift, when asked for, is down from before the press until after the release.
        private static void PressAndDrag(Native.POINT grab, int dx, int dy, bool shift)
        {
            const int steps = 30;
            if (shift) { Key(VkShift, true); }
            try
            {
                Button(MouseLeftDown);
                Thread.Sleep(PressSettleMs);
                for (int i = 1; i <= steps; i++)
                {
                    MoveTo(grab.X + (dx * i / steps), grab.Y + (dy * i / steps));
                    Thread.Sleep(25);
                }
                Thread.Sleep(250);
            }
            finally
            {
                Button(MouseLeftUp);
                if (shift)
                {
                    Thread.Sleep(50);
                    Key(VkShift, false);
                }
            }
            Thread.Sleep(600);
        }

        private const byte VkShift = 0x10;

        private static void Key(byte vk, bool down)
        {
            Native.keybd_event(vk, 0, down ? 0u : 0x0002u, UIntPtr.Zero);
        }

        /// <summary>Drags that needed a second press because the first one did not start a resize.</summary>
        public int Retries { get; private set; }

        private DragResult DragOnce(int amplitudePx, int stepPx, int stepMs, int settleMs, bool recordLag, bool returnToStart)
        {
            Reset();
            Thread.Sleep(40);
            Native.POINT grab = new Native.POINT();
            if (!Simulated)
            {
                grab = Aim(false);
            }
            int startEdge = Visible(_windows[0]).Right;
            Native.RECT outer;
            Native.GetWindowRect(_windows[0], out outer);

            var gaps = new List<int>(4096);
            var fastGaps = new List<int>(4096);
            var slowGaps = new List<int>(4096);
            int maxTravel = 0;
            bool sampling = false;
            bool stop = false;
            var poller = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    if (Volatile.Read(ref sampling))
                    {
                        int dragged = Visible(_windows[0]).Right;
                        int travel = Math.Abs(dragged - startEdge);
                        if (travel > maxTravel) { maxTravel = travel; }
                        if (recordLag)
                        {
                            gaps.Add(WorstGap(dragged, -1));
                            if (_slowIndex >= 0)
                            {
                                fastGaps.Add(WorstGap(dragged, _slowIndex));
                                slowGaps.Add(GapOf(_slowIndex, dragged));
                            }
                        }
                    }
                    Thread.Sleep(recordLag ? 1 : 3);
                }
            }) { IsBackground = true, Name = "MbRigPoller" };
            poller.Start();

            var offsets = new List<int>();
            int steps = Math.Max(1, amplitudePx / stepPx);
            for (int i = 1; i <= steps; i++) { offsets.Add(i * stepPx); }
            if (returnToStart) { for (int i = steps - 1; i >= 0; i--) { offsets.Add(i * stepPx); } }

            string diagnostics = string.Empty;
            bool pressed = false;
            var clock = Stopwatch.StartNew();
            double durationMs = 0;
            try
            {
                if (Simulated)
                {
                    Native.NotifyWinEvent(EventSystemMoveSizeStart, _windows[0], 0, 0);
                }
                else
                {
                    Button(MouseLeftDown);
                    pressed = true;
                }
                Thread.Sleep(Simulated ? 30 : PressSettleMs);
                if (!Simulated) { diagnostics = Diagnose(grab); }
                Volatile.Write(ref sampling, true);
                double t0 = clock.Elapsed.TotalMilliseconds;
                for (int j = 0; j < offsets.Count; j++)
                {
                    double deadline = t0 + ((j + 1) * (double)stepMs);
                    while (clock.Elapsed.TotalMilliseconds < deadline)
                    {
                        if (deadline - clock.Elapsed.TotalMilliseconds > 1.0) { Thread.Sleep(1); } else { Thread.Yield(); }
                    }
                    if (Simulated)
                    {
                        Native.SetWindowPos(_windows[0], IntPtr.Zero, outer.Left, outer.Top, (outer.Right - outer.Left) + offsets[j], outer.Bottom - outer.Top, SwpNoZOrder | SwpNoActivate);
                    }
                    else
                    {
                        MoveTo(grab.X + offsets[j], grab.Y);
                    }
                }
                Thread.Sleep(stepMs);
            }
            finally
            {
                Volatile.Write(ref sampling, false);
                durationMs = clock.Elapsed.TotalMilliseconds;
                if (pressed) { Button(MouseLeftUp); }
                if (Simulated) { Native.NotifyWinEvent(EventSystemMoveSizeEnd, _windows[0], 0, 0); }
                Volatile.Write(ref stop, true);
                poller.Join(2000);
            }
            Thread.Sleep(settleMs);

            int minTravel = Math.Max(2, Math.Min(amplitudePx / 2, 20));
            if (maxTravel < minTravel)
            {
                throw new RigException("the dragged window did not follow the injected mouse input (moved " + maxTravel + " px; " + diagnostics + ")");
            }
            return new DragResult { Steps = offsets.Count, DurationMs = durationMs, MaxTravelPx = maxTravel, Gaps = gaps.ToArray(), FastGaps = fastGaps.ToArray(), SlowGaps = slowGaps.ToArray() };
        }

        /// <summary>
        /// One Magnetic attraction drag with real mouse input. <paramref name="kind"/> is "move" (the title bar of window 0) or
        /// "resize" (its right border). In the apart layout the target line is the left edge of window 1, to the right;
        /// in the edge layout it is the side of the work area named by <see cref="Side"/>. The mouse moves toward the line
        /// by the gap plus an overshoot, in relative steps of <paramref name="stepPx"/> every <paramref name="stepMs"/>
        /// milliseconds, then lets go. Windows can scale relative movement (by the display scale on some PCs, even with
        /// acceleration off), so the drag first measures how far 100 units move the cursor and sizes its steps to match.
        /// With <paramref name="hold"/> the overshoot stays inside the breakaway distance, so
        /// the edge must end on the line. Without it the overshoot is twice the breakaway distance, so the edge must end
        /// off the line, under the cursor: at the offset from the cursor it had at the press. Pointer acceleration is turned off and the pointer speed set to 1:1 for the drag (for this
        /// session only), so each step moves the cursor by exactly <paramref name="stepPx"/>.
        /// </summary>
        public AttractResult Attract(string kind, bool hold, int pullInPx, int breakawayPx, int stepPx, int stepMs, int settleMs)
        {
            if (Simulated) { throw new RigException("Magnetic attraction drags need real mouse input"); }
            if (_layout != "apart" && _layout != "edge") { throw new InvalidOperationException("Attract needs the apart or edge layout"); }
            bool resize = kind == "resize";
            if (resize && _layout != "apart") { throw new InvalidOperationException("a resize drag needs the apart layout"); }
            Reset();
            Thread.Sleep(60);

            // The engines scale distances by the DPI of the monitor the window is on, not the DPI the window reports
            // (RESIZE-014, SNAP-010): a DPI-unaware window reports 96 on a scaled display.
            double scale = Math.Max(1.0, MonitorDpi(_windows[0]) / 96.0);
            int breakaway = (int)Math.Round(Math.Max(breakawayPx, pullInPx) * scale);
            int over = hold ? Math.Max(2, breakaway / 2) : 2 * breakaway;

            // Which edge of window 0 is measured, which way the mouse goes, and where the line is.
            Native.RECT v = Visible(_windows[0]);
            string side = _layout == "apart" ? "right" : _side;
            int dir = (side == "right" || side == "bottom") ? 1 : -1;
            bool vertical = side == "top" || side == "bottom";
            int line = _layout == "apart" ? Visible(_windows[1]).Left : SideOf(_work, side);
            int start = SideOf(v, side);
            int gap = Math.Abs(line - start);
            int travel = gap + over;
            Native.RECT other = _windows.Count > 1 ? Visible(_windows[1]) : new Native.RECT();

            Native.POINT grab = Aim(!resize);
            int grip = start - (vertical ? grab.Y : grab.X);

            int[] mouse = new int[3];
            int speed = 10;
            bool saved = Native.SystemParametersInfo(SpiGetMouse, 0, mouse, 0) && Native.SystemParametersInfo(SpiGetMouseSpeed, 0, out speed, 0);
            if (!saved) { throw new RigException("could not read the pointer settings (error " + Marshal.GetLastWin32Error() + ")"); }
            var result = new AttractResult();
            int commanded = 0;
            bool sampling = false;
            bool stop = false;
            int holdSamples = 0, holdOff = 0, holdMax = 0;
            var poller = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    // From one step after the edge would reach the line, a held edge must be on it.
                    if (hold && Volatile.Read(ref sampling) && Volatile.Read(ref commanded) >= gap + stepPx)
                    {
                        int d = Math.Abs(SideOf(Visible(_windows[0]), side) - line);
                        holdSamples++;
                        if (d != 0) { holdOff++; }
                        if (d > holdMax) { holdMax = d; }
                    }
                    Thread.Sleep(1);
                }
            }) { IsBackground = true, Name = "MbRigAttractPoller" };

            var clock = Stopwatch.StartNew();
            bool pressed = false;
            try
            {
                Native.SystemParametersInfo(SpiSetMouse, 0, new[] { 0, 0, 0 }, 0);
                Native.SystemParametersInfo(SpiSetMouseSpeed, 0, new IntPtr(10), 0);
                double scale1 = MeasurePointerScale(grab, vertical);
                result.PointerScale = scale1;
                poller.Start();
                Button(MouseLeftDown);
                pressed = true;
                Thread.Sleep(PressSettleMs);
                Volatile.Write(ref sampling, true);
                double t0 = clock.Elapsed.TotalMilliseconds;
                int done = 0;
                int sent = 0;
                for (int j = 1; done < travel; j++)
                {
                    double deadline = t0 + (j * (double)stepMs);
                    while (clock.Elapsed.TotalMilliseconds < deadline)
                    {
                        if (deadline - clock.Elapsed.TotalMilliseconds > 1.0) { Thread.Sleep(1); } else { Thread.Yield(); }
                    }
                    done += Math.Min(stepPx, travel - done);
                    // Units so far, rounded from the pixels so far, so rounding does not add up over the drag.
                    int units = (int)Math.Round(done / scale1) - sent;
                    sent += units;
                    if (units != 0) { MoveBy(vertical ? 0 : dir * units, vertical ? dir * units : 0); }
                    Volatile.Write(ref commanded, done);
                }
                Thread.Sleep(Math.Max(stepMs, 40));
            }
            finally
            {
                Volatile.Write(ref sampling, false);
                result.DurationMs = clock.Elapsed.TotalMilliseconds;
                if (pressed) { Button(MouseLeftUp); }
                Native.SystemParametersInfo(SpiSetMouse, 0, mouse, 0);
                Native.SystemParametersInfo(SpiSetMouseSpeed, 0, new IntPtr(speed), 0);
                Volatile.Write(ref stop, true);
                if (poller.IsAlive) { poller.Join(2000); }
            }
            Thread.Sleep(settleMs);

            int end = SideOf(Visible(_windows[0]), side);
            if (end == start)
            {
                throw new RigException("the dragged window did not follow the injected mouse input (" + kind + " drag)");
            }
            Native.POINT cursor;
            Native.GetCursorPos(out cursor);
            int expected = hold ? line : (vertical ? cursor.Y : cursor.X) + grip;
            result.ErrorPx = end - expected;
            result.Ok = Math.Abs(result.ErrorPx) <= 1 && (hold || Math.Abs(end - line) > 1);
            if (_windows.Count > 1)
            {
                Native.RECT now = Visible(_windows[1]);
                result.OtherMoved = now.Left != other.Left || now.Top != other.Top || now.Right != other.Right || now.Bottom != other.Bottom;
                if (result.OtherMoved) { result.Ok = false; }
            }
            result.HoldSamples = holdSamples;
            result.HoldOff = holdOff;
            result.HoldMaxPx = holdMax;
            return result;
        }

        /// <summary>Mean, percentiles, maximum, and the share of samples that are not 0 px.</summary>
        public static Lag Summarize(int[] gaps)
        {
            var lag = new Lag();
            if (gaps == null || gaps.Length == 0) { return lag; }
            int[] sorted = (int[])gaps.Clone();
            Array.Sort(sorted);
            long sum = 0;
            int nonZero = 0;
            foreach (int g in sorted)
            {
                sum += g;
                if (g != 0) { nonZero++; }
            }
            lag.Samples = sorted.Length;
            lag.Mean = (double)sum / sorted.Length;
            lag.P50 = Percentile(sorted, 0.50);
            lag.P95 = Percentile(sorted, 0.95);
            lag.P99 = Percentile(sorted, 0.99);
            lag.Max = sorted[sorted.Length - 1];
            lag.DisagreePct = 100.0 * nonZero / sorted.Length;
            return lag;
        }

        private static double Percentile(int[] sorted, double p)
        {
            int rank = (int)Math.Ceiling(p * sorted.Length) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, rank))];
        }

        private static IntPtr DefProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // WM_GETMINMAXINFO: MINMAXINFO is five POINTs; ptMinTrackSize.x is at byte 24.
            int minWidth;
            if (msg == 0x0024 && lParam != IntPtr.Zero && s_minWidth.TryGetValue(hwnd, out minWidth))
            {
                IntPtr result = Native.DefWindowProc(hwnd, msg, wParam, lParam);
                Marshal.WriteInt32(lParam, 24, minWidth);
                return result;
            }
            return Native.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, int> s_minWidth = new System.Collections.Concurrent.ConcurrentDictionary<IntPtr, int>();

        /// <summary>
        /// Gives window <paramref name="index"/> a minimum width of <paramref name="px"/> pixels (its outer width, as
        /// WM_GETMINMAXINFO's minimum track size), like an app that cannot be made narrower. Not for the window that runs
        /// on its own thread.
        /// </summary>
        public void SetMinWidth(int index, int px)
        {
            if (index == _ownIndex) { throw new InvalidOperationException("the window on its own thread has no minimum width"); }
            s_minWidth[_windows[index]] = px;
        }

        /// <summary>The outer width of window <paramref name="index"/> (GetWindowRect), the size a minimum width applies to.</summary>
        public int OuterWidth(int index)
        {
            Native.RECT r;
            Native.GetWindowRect(_windows[index], out r);
            return r.Right - r.Left;
        }

        private static void TrySetDpiAware()
        {
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
        }

        // The largest gap between the dragged edge and a seam member's edge, leaving out window `skip` (-1 for none).
        private int WorstGap(int draggedEdge, int skip)
        {
            int worst = 0;
            for (int k = 0; k < _members.Length; k++)
            {
                if (_members[k] == skip) { continue; }
                int gap = GapOf(_members[k], draggedEdge);
                if (gap > worst) { worst = gap; }
            }
            return worst;
        }

        // The gap between the dragged edge and the seam edge of window `index`.
        private int GapOf(int index, int draggedEdge)
        {
            int k = Array.IndexOf(_members, index);
            Native.RECT r = Visible(_windows[index]);
            int edge = _memberLeft[k] ? r.Left : r.Right;
            return Math.Abs(edge - draggedEdge);
        }

        private static IntPtr SlowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // WINDOWPOS: hwnd, hwndInsertAfter, x, y, cx, cy, flags. Wait unless the change neither moves nor sizes.
            if (msg == WmWindowPosChanging && lParam != IntPtr.Zero)
            {
                int flags = Marshal.ReadInt32(lParam, (2 * IntPtr.Size) + 16);
                int ms = Volatile.Read(ref s_slowMs);
                if (ms > 0 && (flags & (int)(SwpNoMove | SwpNoSize)) != (int)(SwpNoMove | SwpNoSize))
                {
                    Thread.Sleep(ms);
                }
            }
            return Native.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        // Creates window `index` on its own thread with a message loop, so it behaves like another app's window. A
        // non-zero `awareness` is the DPI awareness context the window is created with.
        private IntPtr CreateSlowWindow(int index, Native.RECT t, IntPtr instance, IntPtr awareness)
        {
            IntPtr created = IntPtr.Zero;
            Exception failure = null;
            var ready = new ManualResetEventSlim(false);
            _slowThread = new Thread(() =>
            {
                _slowThreadId = Native.GetCurrentThreadId();
                if (awareness != IntPtr.Zero) { Native.SetThreadDpiAwarenessContext(awareness); }
                IntPtr h = Native.CreateWindowEx(0, _className + "Slow", "MB Rig " + (index + 1) + " (own thread)", 0x10CF0000, t.Left, t.Top, t.Right - t.Left, t.Bottom - t.Top, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                if (h == IntPtr.Zero)
                {
                    failure = new InvalidOperationException("CreateWindowEx failed for the slow window (error " + Marshal.GetLastWin32Error() + ")");
                    ready.Set();
                    return;
                }
                Native.ShowWindow(h, 4);
                created = h;
                ready.Set();
                Native.MSG msg;
                while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
                Native.DestroyWindow(h);
            }) { IsBackground = true, Name = "MbRigSlowWindow" };
            _slowThread.Start();
            if (!ready.Wait(15000)) { throw new InvalidOperationException("timed out creating the slow window"); }
            if (failure != null) { throw failure; }
            return created;
        }

        private Native.RECT Visible(IntPtr hwnd)
        {
            Native.RECT r;
            if (_dwm && Native.DwmGetWindowAttribute(hwnd, DwmaExtendedFrameBounds, out r, Marshal.SizeOf(typeof(Native.RECT))) == 0)
            {
                return r;
            }
            Native.GetWindowRect(hwnd, out r);
            return r;
        }

        // Finds a point on the right resize border of the first window that the system routes to that window.
        // Every other press is 40 px lower: a press on the same spot soon after the last release is a double-click,
        // which does not start a resize.
        private Native.POINT FindGrabPoint(int index = 0)
        {
            IntPtr hwnd = _windows[index];
            Native.RECT v = Visible(hwnd);
            int y = ((v.Top + v.Bottom) / 2) + ((_presses++ % 2) * 40);
            for (int x = v.Right - 3; x <= v.Right + 8; x++)
            {
                var p = new Native.POINT { X = x, Y = y };
                if (Native.WindowFromPoint(p) != hwnd) { continue; }
                if (Hits(hwnd, p, HtRight)) { return p; }
            }
            throw new RigException("no resize border point on test window " + index + " is reachable (the desktop may be locked or covered; " + HitReport(hwnd, new Native.POINT { X = v.Right + 2, Y = y }) + ")");
        }

        // Asks the window what is at screen point `p` with WM_NCHITTEST.
        private static long HitTest(IntPtr hwnd, Native.POINT p)
        {
            IntPtr lParam = new IntPtr((p.Y << 16) | (p.X & 0xFFFF));
            return Native.SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, lParam).ToInt64();
        }

        // The same point in the window's own coordinates. A window that Windows scales (one that is not per-monitor
        // aware, on a scaled display) works in them; for other windows it is the same point.
        private static Native.POINT Logical(IntPtr hwnd, Native.POINT p)
        {
            Native.POINT q = p;
            Native.PhysicalToLogicalPointForPerMonitorDPI(hwnd, ref q);
            return q;
        }

        // Whether the window answers `want` for screen point `p`, asked with the point as it is or in the window's own
        // coordinates, since whether Windows converts the point of a sent WM_NCHITTEST differs by window.
        private static bool Hits(IntPtr hwnd, Native.POINT p, long want)
        {
            return HitTest(hwnd, p) == want || HitTest(hwnd, Logical(hwnd, p)) == want;
        }

        // What the window answers at `p`, both ways, to explain a failed search.
        private static string HitReport(IntPtr hwnd, Native.POINT p)
        {
            Native.POINT q = Logical(hwnd, p);
            return "window dpi " + Native.GetDpiForWindow(hwnd) + ", hit test at " + p.X + "," + p.Y + " is " + HitTest(hwnd, p)
                + ", at " + q.X + "," + q.Y + " is " + HitTest(hwnd, q);
        }

        // Brings the first window to the front, puts the cursor on its right border (or its title bar), and checks
        // that the window under the cursor is still the first window. Another window can come to the front between
        // the check and the press, so this tries a few times.
        /// <summary>How long a real-input drag waits after the cursor reaches the grab point, and again after the press.</summary>
        private const int PressSettleMs = 120;

        /// <summary>
        /// Puts the test windows above every other normal window, window 0 on top, without activating them. Windows
        /// refuses SetForegroundWindow to a process that is not in the foreground (a test run started from a build
        /// loop or a terminal behind another app), so a full-screen app would otherwise cover the grab point. Making a
        /// window topmost and then not topmost leaves it at the top of the normal windows, and needs no foreground right.
        /// </summary>
        private void RaiseAll()
        {
            const uint flags = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
            for (int i = _windows.Count - 1; i >= 0; i--)
            {
                Native.SetWindowPos(_windows[i], new IntPtr(-1), 0, 0, 0, 0, flags);
                Native.SetWindowPos(_windows[i], new IntPtr(-2), 0, 0, 0, 0, flags);
            }
        }

        private Native.POINT Aim(bool caption, int index = 0)
        {
            const uint swpNoMoveNoSize = 0x0001 | 0x0002;
            for (int attempt = 0; ; attempt++)
            {
                RaiseAll();
                Native.SetWindowPos(_windows[index], IntPtr.Zero, 0, 0, 0, 0, swpNoMoveNoSize);
                Native.SetForegroundWindow(_windows[index]);
                Thread.Sleep(30);
                Native.POINT grab = caption ? FindCaptionPoint(index) : FindGrabPoint(index);
                if (!Native.SetCursorPos(grab.X, grab.Y))
                {
                    throw new RigException("SetCursorPos failed (error " + Marshal.GetLastWin32Error() + ")");
                }
                // Also move there through the input stream, as a real mouse would, and let the window see the cursor
                // arrive before the press: on some PCs (hosted CI runners among them) a press that follows SetCursorPos
                // alone does not start the move or size loop.
                MoveTo(grab.X, grab.Y);
                Thread.Sleep(PressSettleMs);
                if (Native.WindowFromPoint(grab) == _windows[index] || attempt >= 4) { return grab; }
            }
        }

        // Finds a point on the title bar of the first window that the system routes to that window.
        private Native.POINT FindCaptionPoint(int index = 0)
        {
            IntPtr hwnd = _windows[index];
            Native.RECT v = Visible(hwnd);
            int x = ((v.Left + v.Right) / 2) + ((_presses++ % 2) * 40);
            for (int y = v.Top + 2; y <= v.Top + 60; y++)
            {
                var p = new Native.POINT { X = x, Y = y };
                if (Native.WindowFromPoint(p) != hwnd) { continue; }
                if (Hits(hwnd, p, HtCaption)) { return p; }
            }
            throw new RigException("no title bar point on test window " + index + " is reachable (the desktop may be locked or covered; " + HitReport(hwnd, new Native.POINT { X = x, Y = v.Top + 12 }) + ")");
        }

        // Cursor pixels per unit of relative movement on one axis, measured with the button up, then the cursor goes
        // back to the grab point.
        private static double MeasurePointerScale(Native.POINT grab, bool vertical)
        {
            const int units = 100;
            Native.POINT before;
            Native.GetCursorPos(out before);
            int dir = vertical ? (before.Y > 200 ? -1 : 1) : (before.X > 200 ? -1 : 1);
            MoveBy(vertical ? 0 : dir * units, vertical ? dir * units : 0);
            Thread.Sleep(20);
            Native.POINT after;
            Native.GetCursorPos(out after);
            Native.SetCursorPos(grab.X, grab.Y);
            MoveTo(grab.X, grab.Y);
            Thread.Sleep(PressSettleMs);
            int moved = Math.Abs(vertical ? after.Y - before.Y : after.X - before.X);
            if (moved == 0) { throw new RigException("relative mouse movement did not move the cursor"); }
            return moved / (double)units;
        }

        private static int SideOf(Native.RECT r, string side)
        {
            switch (side)
            {
                case "left": return r.Left;
                case "top": return r.Top;
                case "right": return r.Right;
                default: return r.Bottom;
            }
        }

        // What the desktop reports right after the button press, to explain a drag that did not start.
        private string Diagnose(Native.POINT grab)
        {
            Native.POINT cursor;
            Native.GetCursorPos(out cursor);
            IntPtr under = Native.WindowFromPoint(cursor);
            bool buttonDown = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0;
            return "grab " + grab.X + "," + grab.Y + "; cursor " + cursor.X + "," + cursor.Y
                + "; window under cursor is test window " + _windows.IndexOf(under)
                + "; left button down " + buttonDown
                + "; foreground is test window " + _windows.IndexOf(Native.GetForegroundWindow());
        }

        private static void MoveTo(int x, int y)
        {
            int vx = Native.GetSystemMetrics(76);
            int vy = Native.GetSystemMetrics(77);
            int vw = Math.Max(2, Native.GetSystemMetrics(78));
            int vh = Math.Max(2, Native.GetSystemMetrics(79));
            var input = new Native.INPUT { type = 0 };
            input.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            input.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            input.mi.dwFlags = MouseMove | MouseAbsolute | MouseVirtualDesk;
            Send(input);
        }

        private static void MoveBy(int dx, int dy)
        {
            var input = new Native.INPUT { type = 0 };
            input.mi.dx = dx;
            input.mi.dy = dy;
            input.mi.dwFlags = MouseMove;
            Send(input);
        }

        private static void Button(uint flag)
        {
            var input = new Native.INPUT { type = 0 };
            input.mi.dwFlags = flag;
            Send(input);
        }

        private static void Send(Native.INPUT input)
        {
            if (Native.SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Native.INPUT))) != 1)
            {
                throw new RigException("SendInput failed (error " + Marshal.GetLastWin32Error() + ")");
            }
        }

        private void Run()
        {
            IntPtr instance = Native.GetModuleHandle(null);
            try
            {
                _threadId = Native.GetCurrentThreadId();
                var wc = new Native.WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                    lpfnWndProc = s_proc,
                    hInstance = instance,
                    hbrBackground = new IntPtr(6),
                    lpszClassName = _className,
                };
                if (Native.RegisterClassEx(ref wc) == 0)
                {
                    throw new InvalidOperationException("RegisterClassEx failed (error " + Marshal.GetLastWin32Error() + ")");
                }
                wc.lpfnWndProc = s_slowProc;
                wc.lpszClassName = _className + "Slow";
                if (Native.RegisterClassEx(ref wc) == 0)
                {
                    throw new InvalidOperationException("RegisterClassEx failed (error " + Marshal.GetLastWin32Error() + ")");
                }
                Native.RECT work;
                if (!Native.SystemParametersInfo(0x0030, 0, out work, 0))
                {
                    throw new InvalidOperationException("SystemParametersInfo failed (error " + Marshal.GetLastWin32Error() + ")");
                }
                BuildLayout(work);
                if (_draggedAwareness != null)
                {
                    _ownIndex = 0;
                    Volatile.Write(ref s_slowMs, _draggedSlowMs);
                }
                else if (_slowMs > 0 && _members.Length >= 2)
                {
                    _slowIndex = _members[_members.Length - 1];
                    _ownIndex = _slowIndex;
                    Volatile.Write(ref s_slowMs, _slowMs);
                }
                for (int i = 0; i < _targets.Length; i++)
                {
                    Native.RECT t = _targets[i];
                    if (i == _ownIndex)
                    {
                        _windows.Add(CreateSlowWindow(i, t, instance, _draggedAwareness == null ? IntPtr.Zero : AwarenessContext(_draggedAwareness)));
                        continue;
                    }
                    IntPtr h = Native.CreateWindowEx(0, _className, "MB Rig " + (i + 1), 0x10CF0000, t.Left, t.Top, t.Right - t.Left, t.Bottom - t.Top, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                    if (h == IntPtr.Zero)
                    {
                        throw new InvalidOperationException("CreateWindowEx failed (error " + Marshal.GetLastWin32Error() + ")");
                    }
                    _windows.Add(h);
                    Native.ShowWindow(h, 4);
                }
                MeasureInsets();
                Reset();
                // The dragged window is on top so its resize border wins where the frames overlap.
                Native.SetWindowPos(_windows[0], IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception e)
            {
                _error = e;
                _ready.Set();
                return;
            }
            _ready.Set();

            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
            for (int i = 0; i < _windows.Count; i++)
            {
                if (i != _ownIndex) { Native.DestroyWindow(_windows[i]); }
            }
            Native.UnregisterClass(_className, instance);
            Native.UnregisterClass(_className + "Slow", instance);
        }

        // Window rect minus visible frame, per side, so a visible rect can be turned into a SetWindowPos rect.
        private void MeasureInsets()
        {
            _insets = new Native.RECT[_windows.Count];
            for (int i = 0; i < _windows.Count; i++)
            {
                Native.RECT w;
                Native.RECT f;
                Native.GetWindowRect(_windows[i], out w);
                if (Native.DwmGetWindowAttribute(_windows[i], DwmaExtendedFrameBounds, out f, Marshal.SizeOf(typeof(Native.RECT))) != 0)
                {
                    _dwm = false;
                    _insets[i] = new Native.RECT();
                    continue;
                }
                _insets[i] = new Native.RECT { Left = f.Left - w.Left, Top = f.Top - w.Top, Right = f.Right - w.Right, Bottom = f.Bottom - w.Bottom };
            }
        }

        // Window 0 is the dragged window. _members lists the other windows with an edge on the dragged window's right border:
        // the left edge of a window across the border, or the right edge of a window stacked under the dragged one.
        private void BuildLayout(Native.RECT work)
        {
            int margin = 24;
            int w = Math.Min(work.Right - work.Left - (2 * margin), 1200);
            int h = Math.Min(work.Bottom - work.Top - (2 * margin), 640);
            if (w < 600 || h < 240)
            {
                throw new InvalidOperationException("the work area is too small for the test windows");
            }
            int x0 = work.Left + ((work.Right - work.Left - w) / 2);
            int y0 = work.Top + ((work.Bottom - work.Top - h) / 2);
            _work = work;
            int gap = 120;
            switch (_layout)
            {
                case "apart":
                    // Two windows with a gap wider than the coupling tolerance and the pull-in distance, kept well away
                    // from the sides of the work area. Window 1 is shorter, so no horizontal line is shared.
                    int aw = Math.Min(work.Right - work.Left - 400, 1200);
                    int ah = Math.Min(work.Bottom - work.Top - 200, 640);
                    if (aw < 600 || ah < 240)
                    {
                        throw new InvalidOperationException("the work area is too small for the test windows");
                    }
                    int ax = work.Left + ((work.Right - work.Left - aw) / 2);
                    int ay = work.Top + ((work.Bottom - work.Top - ah) / 2);
                    int left = (aw - gap) / 2;
                    _targets = new[] { Box(ax, ay, ax + left, ay + ah), Box(ax + left + gap, ay + (ah / 4), ax + aw, ay + ah - (ah / 4)) };
                    break;
                case "edge":
                    // One window, a gap away from a side of the work area that no other monitor shares.
                    _side = FreeSide(work);
                    int ew = w / 2;
                    int eh = h / 2;
                    int cx = work.Left + ((work.Right - work.Left - ew) / 2);
                    int cy = work.Top + ((work.Bottom - work.Top - eh) / 2);
                    switch (_side)
                    {
                        case "left": _targets = new[] { Box(work.Left + gap, cy, work.Left + gap + ew, cy + eh) }; break;
                        case "right": _targets = new[] { Box(work.Right - gap - ew, cy, work.Right - gap, cy + eh) }; break;
                        case "top": _targets = new[] { Box(cx, work.Top + gap, cx + ew, work.Top + gap + eh) }; break;
                        default: _targets = new[] { Box(cx, work.Bottom - gap - eh, cx + ew, work.Bottom - gap) }; break;
                    }
                    break;
                case "pair":
                    _targets = new[] { Box(x0, y0, x0 + (w / 2), y0 + h), Box(x0 + (w / 2), y0, x0 + w, y0 + h) };
                    _members = new[] { 1 };
                    _memberLeft = new[] { true };
                    break;
                case "row3":
                    int third = w / 3;
                    _targets = new[] { Box(x0, y0, x0 + third, y0 + h), Box(x0 + third, y0, x0 + (2 * third), y0 + h), Box(x0 + (2 * third), y0, x0 + w, y0 + h) };
                    _members = new[] { 1 };
                    _memberLeft = new[] { true };
                    break;
                case "grid":
                    int mx = x0 + (w / 2);
                    int my = y0 + (h / 2);
                    _targets = new[] { Box(x0, y0, mx, my), Box(mx, y0, x0 + w, my), Box(x0, my, mx, y0 + h), Box(mx, my, x0 + w, y0 + h) };
                    _members = new[] { 1, 2, 3 };
                    _memberLeft = new[] { true, false, true };
                    break;
                default:
                    throw new InvalidOperationException("unknown layout '" + _layout + "' (use pair, row3, grid, apart, or edge)");
            }
        }

        // The first side of the work area, in the order left, right, bottom, top, with no other monitor beyond it.
        // Magnetic attraction skips a side shared with another monitor (SNAP-030). The top comes last because a mouse that
        // reaches the top of the screen during a move starts Windows' own snap layouts.
        private static string FreeSide(Native.RECT work)
        {
            IntPtr own = Native.MonitorFromPoint(new Native.POINT { X = (work.Left + work.Right) / 2, Y = (work.Top + work.Bottom) / 2 }, 1);
            int my = (work.Top + work.Bottom) / 2;
            int mx = (work.Left + work.Right) / 2;
            var probes = new[]
            {
                new KeyValuePair<string, Native.POINT>("left", new Native.POINT { X = work.Left - 8, Y = my }),
                new KeyValuePair<string, Native.POINT>("right", new Native.POINT { X = work.Right + 8, Y = my }),
                new KeyValuePair<string, Native.POINT>("bottom", new Native.POINT { X = mx, Y = work.Bottom + 8 }),
                new KeyValuePair<string, Native.POINT>("top", new Native.POINT { X = mx, Y = work.Top - 8 }),
            };
            foreach (var probe in probes)
            {
                // Beyond a side is nothing, or the same monitor's taskbar.
                IntPtr beyond = Native.MonitorFromPoint(probe.Value, 0);
                if (beyond == IntPtr.Zero || beyond == own) { return probe.Key; }
            }
            throw new InvalidOperationException("every side of the primary work area touches another monitor");
        }

        private static Native.RECT Box(int l, int t, int r, int b)
        {
            return new Native.RECT { Left = l, Top = t, Right = r, Bottom = b };
        }
    }

    /// <summary>
    /// The display scale of the primary monitor (100, 125, 150, ... percent), read and set the way the Settings app
    /// does, without signing out. Windows has no documented API for this: DisplayConfigGetDeviceInfo and
    /// DisplayConfigSetDeviceInfo take the undocumented request types -3 (get) and -4 (set), with the scale as a step
    /// relative to the monitor's recommended scale.
    /// </summary>
    public static class DisplayScale
    {
        private static readonly int[] s_steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public int Type;
            public int Size;
            public uint AdapterLow;
            public int AdapterHigh;
            public uint Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScaleGet
        {
            public Header Header;
            public int MinRel;
            public int CurRel;
            public int MaxRel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScaleSet
        {
            public Header Header;
            public int Rel;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceName
        {
            public Header Header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string GdiName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public int Size;
            public Native.RECT Monitor;
            public Native.RECT Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathInfo, ref uint modes, byte[] modeInfo, IntPtr topology);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref ScaleGet request);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigSetDeviceInfo(ref ScaleSet request);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

        private const int PathSize = 72;
        private const int ModeSize = 64;

        /// <summary>The primary monitor's scale in percent.</summary>
        public static int Current
        {
            get
            {
                Header source = PrimarySource();
                ScaleGet get = Get(source);
                int recommended = -get.MinRel;
                int index = recommended + get.CurRel;
                if (index < 0 || index >= s_steps.Length) { throw new InvalidOperationException("the display scale step " + index + " is out of range"); }
                return s_steps[index];
            }
        }

        /// <summary>The scales the primary monitor allows, in percent.</summary>
        public static int[] Allowed
        {
            get
            {
                ScaleGet get = Get(PrimarySource());
                int recommended = -get.MinRel;
                var list = new List<int>();
                for (int rel = get.MinRel; rel <= get.MaxRel; rel++)
                {
                    int index = recommended + rel;
                    if (index >= 0 && index < s_steps.Length) { list.Add(s_steps[index]); }
                }
                return list.ToArray();
            }
        }

        /// <summary>
        /// Sets the primary monitor's scale to <paramref name="percent"/> and waits until the monitor reports the new
        /// DPI. Throws when the monitor does not allow that scale or the change does not take effect.
        /// </summary>
        public static void Set(int percent)
        {
            int index = Array.IndexOf(s_steps, percent);
            if (index < 0) { throw new ArgumentOutOfRangeException(nameof(percent), percent, "not a Windows display scale"); }
            Header source = PrimarySource();
            ScaleGet get = Get(source);
            int rel = index - (-get.MinRel);
            if (rel < get.MinRel || rel > get.MaxRel)
            {
                throw new InvalidOperationException("the primary monitor does not allow " + percent + "% (it allows " + string.Join(", ", Allowed) + ")");
            }
            if (rel != get.CurRel)
            {
                var set = new ScaleSet { Header = source, Rel = rel };
                set.Header.Type = -4;
                set.Header.Size = Marshal.SizeOf(typeof(ScaleSet));
                int error = DisplayConfigSetDeviceInfo(ref set);
                if (error != 0) { throw new InvalidOperationException("DisplayConfigSetDeviceInfo failed (error " + error + ")"); }
            }
            uint want = (uint)(96 * percent / 100);
            var clock = Stopwatch.StartNew();
            while (PrimaryDpi() != want)
            {
                if (clock.ElapsedMilliseconds > 10000)
                {
                    throw new InvalidOperationException("the primary monitor still reports " + PrimaryDpi() + " dpi, not " + want + ", 10 s after setting " + percent + "%");
                }
                Thread.Sleep(50);
            }
        }

        /// <summary>The primary monitor's DPI as Windows reports it now.</summary>
        public static uint PrimaryDpi()
        {
            IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = 0, Y = 0 }, 1);
            uint dpiX, dpiY;
            return Native.GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) == 0 ? dpiX : 0;
        }

        private static ScaleGet Get(Header source)
        {
            var get = new ScaleGet { Header = source };
            get.Header.Type = -3;
            get.Header.Size = Marshal.SizeOf(typeof(ScaleGet));
            int error = DisplayConfigGetDeviceInfo(ref get);
            if (error != 0) { throw new InvalidOperationException("DisplayConfigGetDeviceInfo failed (error " + error + ")"); }
            return get;
        }

        // The display configuration source (adapter and source id) that drives the primary monitor, matched by its GDI
        // device name.
        private static Header PrimarySource()
        {
            IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = 0, Y = 0 }, 1);
            var info = new MonitorInfoEx { Size = Marshal.SizeOf(typeof(MonitorInfoEx)) };
            if (!GetMonitorInfo(monitor, ref info)) { throw new InvalidOperationException("GetMonitorInfo failed for the primary monitor"); }

            const uint onlyActive = 2;
            uint pathCount, modeCount;
            int error = GetDisplayConfigBufferSizes(onlyActive, out pathCount, out modeCount);
            if (error != 0) { throw new InvalidOperationException("GetDisplayConfigBufferSizes failed (error " + error + ")"); }
            var paths = new byte[pathCount * PathSize];
            var modes = new byte[modeCount * ModeSize];
            error = QueryDisplayConfig(onlyActive, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (error != 0) { throw new InvalidOperationException("QueryDisplayConfig failed (error " + error + ")"); }
            var seen = new List<string>();
            for (int i = 0; i < pathCount; i++)
            {
                // DISPLAYCONFIG_PATH_INFO starts with sourceInfo: LUID adapterId, then UINT32 id.
                var source = new Header
                {
                    AdapterLow = BitConverter.ToUInt32(paths, i * PathSize),
                    AdapterHigh = BitConverter.ToInt32(paths, (i * PathSize) + 4),
                    Id = BitConverter.ToUInt32(paths, (i * PathSize) + 8),
                };
                var name = new SourceName { Header = source };
                name.Header.Type = 1; // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                name.Header.Size = Marshal.SizeOf(typeof(SourceName));
                if (DisplayConfigGetDeviceInfo(ref name) != 0) { continue; }
                if (string.Equals(name.GdiName, info.Device, StringComparison.OrdinalIgnoreCase)) { return source; }
                seen.Add(name.GdiName);
            }
            throw new InvalidOperationException("no active display path drives the primary monitor " + info.Device + " (found " + string.Join(", ", seen) + ")");
        }
    }

    /// <summary>One request line and one response line on the engine's pipe for this user and session.</summary>
    public static class Pipe
    {
        /// <summary>MagneticBorders-&lt;user SID&gt;-&lt;session id&gt; (PIPE-001).</summary>
        public static string Name()
        {
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            using (var self = Process.GetCurrentProcess())
            {
                return "MagneticBorders-" + sid + "-" + self.SessionId;
            }
        }

        /// <summary>Returns the response line, or null when the pipe is missing, busy, or silent.</summary>
        public static string Request(string json, int connectTimeoutMs, int readTimeoutMs)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", Name(), PipeDirection.InOut))
                {
                    client.Connect(connectTimeoutMs);
                    byte[] request = new UTF8Encoding(false).GetBytes(json + "\n");
                    client.Write(request, 0, request.Length);
                    client.Flush();
                    var response = new StringBuilder();
                    var buffer = new byte[1024];
                    var decoder = new UTF8Encoding(false).GetDecoder();
                    var chars = new char[1024];
                    var deadline = Stopwatch.StartNew();
                    while (deadline.ElapsedMilliseconds < readTimeoutMs)
                    {
                        var read = client.ReadAsync(buffer, 0, buffer.Length);
                        if (!read.Wait(Math.Max(1, readTimeoutMs - (int)deadline.ElapsedMilliseconds))) { return null; }
                        if (read.Result == 0) { break; }
                        int n = decoder.GetChars(buffer, 0, read.Result, chars, 0);
                        response.Append(chars, 0, n);
                        int eol = response.ToString().IndexOf('\n');
                        if (eol >= 0) { return response.ToString(0, eol).TrimEnd('\r'); }
                    }
                    return response.Length > 0 ? response.ToString().TrimEnd('\r', '\n') : null;
                }
            }
            catch (Exception e) when (e is TimeoutException || e is System.IO.IOException || e is UnauthorizedAccessException || e is AggregateException || e is ObjectDisposedException)
            {
                return null;
            }
        }
    }

    /// <summary>Per-process counters that System.Diagnostics.Process does not expose.</summary>
    public static class Proc
    {
        /// <summary>GDI objects of the process behind <paramref name="handle"/>.</summary>
        public static int Gdi(IntPtr handle) { return (int)Native.GetGuiResources(handle, 0); }

        /// <summary>USER objects of the process behind <paramref name="handle"/>.</summary>
        public static int User(IntPtr handle) { return (int)Native.GetGuiResources(handle, 1); }

        /// <summary>Asks Windows for a 1 ms timer resolution so sleeps are short and steady.</summary>
        public static void BeginHighResolutionTimer() { Native.timeBeginPeriod(1); }

        /// <summary>Undoes <see cref="BeginHighResolutionTimer"/>.</summary>
        public static void EndHighResolutionTimer() { Native.timeEndPeriod(1); }

        /// <summary>
        /// Turns on "Show window contents while dragging" for this session and returns whether it was on. With it off,
        /// Windows drags an outline and moves the window only at the release, so live Magnetic coupling and attraction
        /// have nothing to follow. Hosted CI runners have it off.
        /// </summary>
        public static bool BeginFullWindowDrag()
        {
            bool was = Native.SystemParametersInfo(SpiGetDragFullWindows, 0, out int on, 0) && on != 0;
            if (!was) { Native.SystemParametersInfo(SpiSetDragFullWindows, 1, IntPtr.Zero, SpifSendChange); }
            return was;
        }

        /// <summary>Puts "Show window contents while dragging" back as <see cref="BeginFullWindowDrag"/> found it.</summary>
        public static void EndFullWindowDrag(bool was)
        {
            if (!was) { Native.SystemParametersInfo(SpiSetDragFullWindows, 0, IntPtr.Zero, SpifSendChange); }
        }

        private const uint SpiGetDragFullWindows = 0x0026;
        private const uint SpiSetDragFullWindows = 0x0025;
        private const uint SpifSendChange = 0x0002;
    }
}
