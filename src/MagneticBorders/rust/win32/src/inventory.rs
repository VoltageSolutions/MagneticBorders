//! `Win32Inventory`: window eligibility, monitor snapshot, and frame lookup via `EnumWindows` and DWM.

use crate::diagnostics::{candidate_line, move_result_line, Candidate};
use crate::misc::AppLog;
use crate::util::*;
use mb_app::{Log, Snapshot, WindowInventory};
use mb_core::{Rect, WinInfo};
use std::ffi::c_void;
use windows::core::{BOOL, PWSTR};
use windows::Win32::Foundation::{CloseHandle, HWND, LPARAM, RECT};
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED};
use windows::Win32::Graphics::Gdi::{
    EnumDisplayMonitors, GetMonitorInfoW, MonitorFromWindow, HDC, HMONITOR, MONITORINFO, MONITOR_DEFAULTTONEAREST,
};
use windows::Win32::System::Threading::{
    GetCurrentProcessId, OpenProcess, QueryFullProcessImageNameW, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows::Win32::UI::HiDpi::{GetDpiForMonitor, GetDpiForWindow, MDT_EFFECTIVE_DPI};
use windows::Win32::UI::WindowsAndMessaging::*;

/// `WindowInventory` over Win32. Shares `Shared` with the mover; UI thread only.
/// With a diagnostics log it also writes the `diag: window` and `diag: move result` lines described in
/// `docs/spec/engine.md`.
pub struct Win32Inventory {
    shared: Shared,
    diagnostics: Option<AppLog>,
    /// Reads the DPI of a monitor: `monitor_dpi` in the engine, a fixed value in tests.
    dpi: fn(HMONITOR) -> u32,
}

/// The effective DPI of a monitor (`MDT_EFFECTIVE_DPI`), or 0 when Windows cannot tell.
pub fn monitor_dpi(monitor: HMONITOR) -> u32 {
    let (mut dpi, mut dpi_y) = (0u32, 0u32);
    match unsafe { GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &raw mut dpi, &raw mut dpi_y) } {
        Ok(()) => dpi,
        Err(_) => 0,
    }
}

impl Win32Inventory {
    /// Creates the inventory and sets the excluded executable names.
    pub fn new(shared: Shared, excluded_apps: &[String]) -> Self {
        shared.set_excluded(excluded_apps);
        Self { shared, diagnostics: None, dpi: monitor_dpi }
    }

    /// Reads monitor DPI through `dpi` instead of Windows, so a test can give a monitor any DPI.
    #[cfg(test)]
    fn with_monitor_dpi(mut self, dpi: fn(HMONITOR) -> u32) -> Self {
        self.dpi = dpi;
        self
    }

    /// Writes the verbose `diag:` lines to `log`.
    #[must_use]
    pub fn with_diagnostics(mut self, log: AppLog) -> Self {
        self.diagnostics = Some(log);
        self
    }

    /// The log for the verbose `diag:` lines while its debug output is on (ENG-008).
    fn diag(&self) -> Option<&AppLog> {
        self.diagnostics.as_ref().filter(|l| l.debug_enabled())
    }

    /// File name of the executable of a process (for example `app.exe`), or `None` when it cannot be read.
    fn exe_file_name(pid: u32) -> Option<String> {
        unsafe {
            let h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?;
            let mut buf = [0u16; 520];
            let mut len = buf.len() as u32;
            let ok = QueryFullProcessImageNameW(h, PROCESS_NAME_WIN32, PWSTR(buf.as_mut_ptr()), &raw mut len).is_ok();
            let _ = CloseHandle(h);
            if !ok {
                return None;
            }
            let path = String::from_utf16_lossy(&buf[..len as usize]);
            Some(path.rsplit('\\').next().unwrap_or("").to_string())
        }
    }

    fn exe_excluded(&self, pid: u32) -> bool {
        if self.shared.excluded.borrow().is_empty() {
            return false;
        }
        let Some(name) = Self::exe_file_name(pid) else { return false };
        let name = name.to_lowercase();
        self.shared.excluded.borrow().contains(&name)
    }

    /// Window class name, or an empty string when it cannot be read.
    fn class_name(h: HWND) -> String {
        let mut buf = [0u16; 256];
        let len = unsafe { GetClassNameW(h, &mut buf) };
        String::from_utf16_lossy(&buf[..usize::try_from(len).unwrap_or(0)])
    }

    fn log_candidate(log: &AppLog, h: HWND, frame: Rect, rect: Rect, dragged: u64) {
        let mut pid = 0u32;
        unsafe { GetWindowThreadProcessId(h, Some(&raw mut pid)) };
        let exe = Self::exe_file_name(pid).unwrap_or_default();
        let window_class = Self::class_name(h);
        let id = id_of(h);
        let dpi = unsafe { GetDpiForWindow(h) };
        log.debug(&candidate_line(&Candidate {
            id,
            frame,
            rect,
            dpi,
            window_class: &window_class,
            exe: &exe,
            dragged: id == dragged,
        }));
    }

    /// True when a window hides what is below it: visible, not minimized, not cloaked, not click-through (overlays
    /// such as the `FancyZones` editor), not a Grab And Move drag overlay, which stands over the dragged window, and
    /// not this process's own window (SNAP-038).
    fn covers(h: HWND, own_pid: u32) -> bool {
        unsafe {
            if !IsWindowVisible(h).as_bool() || IsIconic(h).as_bool() || crate::tool::is_tool_overlay(h) {
                return false;
            }
            let mut cloaked = 0u32;
            let _ = DwmGetWindowAttribute(h, DWMWA_CLOAKED, (&raw mut cloaked).cast::<c_void>(), 4);
            if cloaked != 0 {
                return false;
            }
            let ex = GetWindowLongPtrW(h, GWL_EXSTYLE) as u32;
            if ex & WS_EX_TRANSPARENT.0 != 0 {
                return false;
            }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, Some(&raw mut pid));
            pid != own_pid
        }
    }

    fn eligible(&self, h: HWND, monitor: HMONITOR, own_pid: u32) -> bool {
        unsafe {
            if !IsWindowVisible(h).as_bool() || IsIconic(h).as_bool() || IsZoomed(h).as_bool() {
                return false;
            }
            let mut cloaked = 0u32;
            let _ = DwmGetWindowAttribute(h, DWMWA_CLOAKED, (&raw mut cloaked).cast::<c_void>(), 4);
            if cloaked != 0 {
                return false;
            }
            let style = GetWindowLongPtrW(h, GWL_STYLE) as u32;
            let ex = GetWindowLongPtrW(h, GWL_EXSTYLE) as u32;
            if style & WS_THICKFRAME.0 == 0 || ex & WS_EX_TOOLWINDOW.0 != 0 {
                return false;
            }
            if GetWindow(h, GW_OWNER).is_ok_and(|o| !o.is_invalid()) || GetWindowTextLengthW(h) == 0 {
                return false;
            }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, Some(&raw mut pid));
            if pid == own_pid || self.shared.banned.borrow().contains(&id_of(h)) || self.exe_excluded(pid) {
                return false;
            }
            MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST) == monitor
        }
    }
}

struct Ctx<'a> {
    inv: &'a Win32Inventory,
    monitor: HMONITOR,
    pid: u32,
    out: Vec<WinInfo>,
    /// Covering windows from the top of the z-order down, on any monitor.
    stack: Vec<(u64, Rect)>,
    min: (i32, i32),
    dragged: u64,
}

/// Collects the work area of every monitor into the `Vec<Rect>` behind `lp`.
unsafe extern "system" fn monitor_cb(monitor: HMONITOR, _: HDC, _: *mut RECT, lp: LPARAM) -> BOOL {
    unsafe {
        let areas = &mut *(lp.0 as *mut Vec<Rect>);
        let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, ..Default::default() };
        if GetMonitorInfoW(monitor, &raw mut mi).as_bool() {
            areas.push(from_rect(mi.rcWork));
        }
        BOOL(1)
    }
}

unsafe extern "system" fn enum_cb(h: HWND, lp: LPARAM) -> BOOL {
    unsafe {
        let ctx = &mut *(lp.0 as *mut Ctx);
        // EnumWindows walks the z-order from the top, so the stack comes out top first.
        if Win32Inventory::covers(h, ctx.pid) {
            if let Some(f) = frame_bounds(h).filter(|f| f.width() > 0 && f.height() > 0) {
                ctx.stack.push((id_of(h), f));
            }
        }
        if ctx.inv.eligible(h, ctx.monitor, ctx.pid) {
            let mut wr = RECT::default();
            if let (Some(frame), Ok(())) = (frame_bounds(h), GetWindowRect(h, &raw mut wr)) {
                let wr = from_rect(wr);
                let id = id_of(h);
                ctx.inv
                    .shared
                    .offsets
                    .borrow_mut()
                    .insert(id, Rect::new(wr.l - frame.l, wr.t - frame.t, wr.r - frame.r, wr.b - frame.b));
                ctx.out.push(WinInfo { id, frame, min_w: ctx.min.0, min_h: ctx.min.1 });
                if let Some(log) = ctx.inv.diag() {
                    Win32Inventory::log_candidate(log, h, frame, wr, ctx.dragged);
                }
            }
        }
        BOOL(1)
    }
}

impl WindowInventory for Win32Inventory {
    fn snapshot(&mut self, dragged_id: u64) -> Snapshot {
        let h = hwnd_of(dragged_id);
        unsafe {
            let monitor = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, ..Default::default() };
            let _ = GetMonitorInfoW(monitor, &raw mut mi);
            // The monitor's DPI, not the window's: a DPI-unaware or system-aware window reports 96 or the system
            // DPI wherever it is, while distances are scaled for the monitor it is on (RESIZE-014, SNAP-010).
            let dpi = (self.dpi)(monitor);
            let mut ctx = Ctx {
                inv: self,
                monitor,
                pid: GetCurrentProcessId(),
                out: Vec::new(),
                stack: Vec::new(),
                min: (GetSystemMetrics(SM_CXMINTRACK), GetSystemMetrics(SM_CYMINTRACK)),
                dragged: dragged_id,
            };
            let _ = EnumWindows(Some(enum_cb), LPARAM(&raw mut ctx as isize));
            let mut work_areas: Vec<Rect> = Vec::new();
            let _ = EnumDisplayMonitors(None, None, Some(monitor_cb), LPARAM(&raw mut work_areas as isize));
            Snapshot {
                windows: ctx.out,
                work_area: from_rect(mi.rcWork),
                work_areas,
                stack: ctx.stack,
                dpi_scale: if dpi == 0 { 1.0 } else { f64::from(dpi) / 96.0 },
            }
        }
    }

    fn frame_of(&mut self, id: u64) -> Option<Rect> {
        frame_bounds(hwnd_of(id))
    }

    fn report_move_result(&mut self, id: u64, held: Option<Rect>) {
        let Some(log) = self.diag() else { return };
        let h = hwnd_of(id);
        let mut wr = RECT::default();
        let rect = unsafe { GetWindowRect(h, &raw mut wr) }.ok().map(|()| from_rect(wr));
        log.debug(&move_result_line(id, frame_bounds(h), rect, held));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::core::w;
    use windows::Win32::System::LibraryLoader::GetModuleHandleW;
    use windows::Win32::UI::HiDpi::{
        SetThreadDpiAwarenessContext, DPI_AWARENESS_CONTEXT, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2,
        DPI_AWARENESS_CONTEXT_SYSTEM_AWARE, DPI_AWARENESS_CONTEXT_UNAWARE, DPI_AWARENESS_CONTEXT_UNAWARE_GDISCALED,
    };

    /// A visible top-level window created on this thread under a DPI awareness context, destroyed on drop.
    struct DpiWindow(HWND);

    impl DpiWindow {
        fn new(context: DPI_AWARENESS_CONTEXT) -> Self {
            unsafe {
                let previous = SetThreadDpiAwarenessContext(context);
                let h = CreateWindowExW(
                    WINDOW_EX_STYLE::default(),
                    w!("STATIC"),
                    w!("dpi test"),
                    WS_POPUP | WS_VISIBLE,
                    100,
                    100,
                    300,
                    200,
                    None,
                    None,
                    GetModuleHandleW(None).ok().map(Into::into),
                    None,
                )
                .expect("a test window");
                if !previous.0.is_null() {
                    let _ = SetThreadDpiAwarenessContext(previous);
                }
                Self(h)
            }
        }
    }

    impl Drop for DpiWindow {
        fn drop(&mut self) {
            unsafe {
                let _ = DestroyWindow(self.0);
            }
        }
    }

    #[test]
    fn the_dpi_scale_comes_from_the_monitor_not_the_window() {
        // X-02, RESIZE-014, SNAP-010: a DPI-unaware window reports 96 on any monitor. With its monitor at 144 dpi,
        // distances must scale by 1.5.
        let window = DpiWindow::new(DPI_AWARENESS_CONTEXT_UNAWARE);
        assert_eq!(unsafe { GetDpiForWindow(window.0) }, 96);
        let mut inventory = Win32Inventory::new(Shared::default(), &[]).with_monitor_dpi(|_| 144);
        let snap = inventory.snapshot(id_of(window.0));
        assert!((snap.dpi_scale - 1.5).abs() < 1e-9, "{}", snap.dpi_scale);
    }

    #[test]
    fn an_unknown_monitor_dpi_scales_by_one() {
        let window = DpiWindow::new(DPI_AWARENESS_CONTEXT_UNAWARE);
        let mut inventory = Win32Inventory::new(Shared::default(), &[]).with_monitor_dpi(|_| 0);
        assert!((inventory.snapshot(id_of(window.0)).dpi_scale - 1.0).abs() < 1e-9);
    }

    #[test]
    fn every_kind_of_window_gets_its_monitors_scale() {
        // X-02 on the real display. On a scaled display (125 percent: 120 dpi) this tells the monitor's DPI from the
        // window's: an unaware window reports 96 and a system-aware one the system DPI. At 96 dpi, as on CI runners,
        // all agree.
        let mut inventory = Win32Inventory::new(Shared::default(), &[]);
        for context in [
            DPI_AWARENESS_CONTEXT_UNAWARE,
            DPI_AWARENESS_CONTEXT_SYSTEM_AWARE,
            DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2,
            DPI_AWARENESS_CONTEXT_UNAWARE_GDISCALED,
        ] {
            let window = DpiWindow::new(context);
            let expected = monitor_dpi(unsafe { MonitorFromWindow(window.0, MONITOR_DEFAULTTONEAREST) });
            assert!(expected > 0);
            let scale = inventory.snapshot(id_of(window.0)).dpi_scale;
            assert!((scale - f64::from(expected) / 96.0).abs() < 1e-9, "{scale} against {expected}");
        }
    }
}
