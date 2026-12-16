//! `PowerToys` Grab And Move drags (SNAP-100): its drag overlays, found by window class, and the window an overlay
//! stands for.

use crate::util::*;
use std::ffi::c_void;
use windows::core::BOOL;
use windows::Win32::Foundation::{HWND, LPARAM, POINT, RECT};
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED};
use windows::Win32::UI::WindowsAndMessaging::{EnumWindows, GetClassNameW, GetWindowRect, IsIconic, IsWindowVisible};

/// The window classes of the overlays Grab And Move shows during a drag: one for a move, two for a resize.
const OVERLAY_CLASSES: [&str; 3] = ["GrabAndMove_Overlay", "GrabAndMove_ResizeFill", "GrabAndMove_ResizeBorder"];

/// True when `h` is one of the drag overlays that Grab And Move shows over the window it moves or resizes, found by
/// its window class (SNAP-100).
pub fn is_tool_overlay(h: HWND) -> bool {
    let mut buf = [0u16; 64];
    let len = unsafe { GetClassNameW(h, &mut buf) };
    let Ok(len) = usize::try_from(len) else { return false };
    if len == 0 {
        return false;
    }
    let class = String::from_utf16_lossy(&buf[..len]);
    OVERLAY_CLASSES.contains(&class.as_str())
}

struct Search {
    overlay: RECT,
    cursor: POINT,
    found: Option<HWND>,
    under_cursor: Option<HWND>,
}

unsafe extern "system" fn search_cb(h: HWND, lp: LPARAM) -> BOOL {
    unsafe {
        let search = &mut *(lp.0 as *mut Search);
        if !IsWindowVisible(h).as_bool() || IsIconic(h).as_bool() || is_tool_overlay(h) {
            return BOOL(1);
        }
        let mut cloaked = 0u32;
        let _ = DwmGetWindowAttribute(h, DWMWA_CLOAKED, (&raw mut cloaked).cast::<c_void>(), 4);
        if cloaked != 0 {
            return BOOL(1);
        }
        let mut rect = RECT::default();
        if GetWindowRect(h, &raw mut rect).is_err() {
            return BOOL(1);
        }
        let overlay = from_rect(search.overlay);
        if from_rect(rect) == overlay || frame_bounds(h) == Some(overlay) {
            search.found = Some(h);
            return BOOL(0);
        }
        let (x, y) = (search.cursor.x, search.cursor.y);
        if search.under_cursor.is_none() && x >= rect.left && x < rect.right && y >= rect.top && y < rect.bottom {
            search.under_cursor = Some(h);
        }
        BOOL(1)
    }
}

/// The window a Grab And Move drag overlay stands for (SNAP-100): the first visible, not minimized, uncloaked
/// top-level window in z-order, other than an overlay, whose window rectangle or visual frame equals the overlay's
/// rectangle; when none does, the first one that contains `cursor`. `None` when there is none.
pub fn find_tool_target(overlay: HWND, cursor: POINT) -> Option<HWND> {
    let mut search = Search { overlay: RECT::default(), cursor, found: None, under_cursor: None };
    unsafe {
        GetWindowRect(overlay, &raw mut search.overlay).ok()?;
        let _ = EnumWindows(Some(search_cb), LPARAM((&raw mut search) as isize));
    }
    search.found.or(search.under_cursor)
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::core::PCWSTR;
    use windows::Win32::Foundation::{HINSTANCE, LRESULT, WPARAM};
    use windows::Win32::System::LibraryLoader::GetModuleHandleW;
    use windows::Win32::UI::WindowsAndMessaging::{
        CreateWindowExW, DefWindowProcW, DestroyWindow, RegisterClassExW, SetWindowPos, HWND_TOPMOST, SWP_NOACTIVATE,
        SWP_NOMOVE, SWP_NOSIZE, WINDOW_EX_STYLE, WNDCLASSEXW, WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
        WS_EX_TOPMOST, WS_POPUP, WS_VISIBLE,
    };

    unsafe extern "system" fn popup_proc(h: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
        unsafe { DefWindowProcW(h, msg, wp, lp) }
    }

    /// A visible top-level popup of window class `class` (registered on first use) at `r`, destroyed on drop.
    struct Popup(HWND);

    impl Popup {
        fn new(class: &str, r: RECT, ex: WINDOW_EX_STYLE) -> Self {
            let name: Vec<u16> = class.encode_utf16().chain(std::iter::once(0)).collect();
            unsafe {
                let instance: HINSTANCE = GetModuleHandleW(None).unwrap().into();
                let wc = WNDCLASSEXW {
                    cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
                    lpfnWndProc: Some(popup_proc),
                    hInstance: instance,
                    lpszClassName: PCWSTR(name.as_ptr()),
                    ..Default::default()
                };
                let _ = RegisterClassExW(&raw const wc); // fails harmlessly when the class exists
                let h = CreateWindowExW(
                    ex,
                    PCWSTR(name.as_ptr()),
                    windows::core::w!("MB tool overlay test"),
                    WS_POPUP | WS_VISIBLE,
                    r.left,
                    r.top,
                    r.right - r.left,
                    r.bottom - r.top,
                    None,
                    None,
                    Some(instance),
                    None,
                )
                .unwrap();
                Self(h)
            }
        }
    }

    impl Drop for Popup {
        fn drop(&mut self) {
            unsafe {
                let _ = DestroyWindow(self.0);
            }
        }
    }

    fn overlay_style() -> WINDOW_EX_STYLE {
        WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
    }

    #[test]
    fn only_the_grab_and_move_overlay_classes_are_overlays() {
        // SNAP-100
        let r = RECT { left: 120, top: 140, right: 420, bottom: 340 };
        let moved = Popup::new("GrabAndMove_Overlay", r, overlay_style());
        let fill = Popup::new("GrabAndMove_ResizeFill", r, overlay_style());
        let border = Popup::new("GrabAndMove_ResizeBorder", r, overlay_style());
        let other = Popup::new("GrabAndMove_MsgWnd", r, WINDOW_EX_STYLE(0));
        assert!(is_tool_overlay(moved.0) && is_tool_overlay(fill.0) && is_tool_overlay(border.0));
        assert!(!is_tool_overlay(other.0));
        assert!(!is_tool_overlay(HWND::default()));
    }

    #[test]
    fn the_target_is_the_window_under_the_overlay() {
        // SNAP-100: the cursor is far away, and the window whose rectangle equals the overlay's wins.
        let r = RECT { left: 131, top: 151, right: 431, bottom: 351 };
        let target = Popup::new("MbToolTarget", r, WINDOW_EX_STYLE(0));
        let overlay = Popup::new("GrabAndMove_Overlay", r, overlay_style());
        assert_eq!(find_tool_target(overlay.0, POINT { x: -30000, y: -30000 }), Some(target.0));
    }

    #[test]
    fn without_a_matching_window_the_target_is_the_window_under_the_cursor() {
        // SNAP-100
        let target =
            Popup::new("MbToolTarget", RECT { left: 143, top: 163, right: 443, bottom: 363 }, WINDOW_EX_STYLE(0));
        let overlay =
            Popup::new("GrabAndMove_Overlay", RECT { left: 150, top: 170, right: 460, bottom: 380 }, overlay_style());
        // Topmost, so no other window on the desktop is above it at the cursor.
        unsafe {
            let _ = SetWindowPos(target.0, Some(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        assert_eq!(find_tool_target(overlay.0, POINT { x: 300, y: 300 }), Some(target.0));
        assert_eq!(find_tool_target(HWND::default(), POINT { x: 300, y: 300 }), None);
    }
}
