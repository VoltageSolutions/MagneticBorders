//! `WinEvent` hooks: MOVESIZESTART/END and SHOW/HIDE (Grab And Move overlays, SNAP-100) permanently, LOCATIONCHANGE
//! only for the dragged window's process. Callbacks reach the controller through a `thread_local` slot.

use crate::util::*;
use crate::Win32Error;
use mb_app::{DragEvents, EngineEvents, TimerKind};
use std::cell::{Cell, RefCell};
use windows::Win32::Foundation::{HWND, POINT};
use windows::Win32::UI::Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK};
use windows::Win32::UI::WindowsAndMessaging::{GetCursorPos, GetWindowThreadProcessId};

const EVENT_MOVESIZESTART: u32 = 0x000A;
const EVENT_MOVESIZEEND: u32 = 0x000B;
const EVENT_SHOW: u32 = 0x8002;
const EVENT_HIDE: u32 = 0x8003;
const EVENT_LOCATIONCHANGE: u32 = 0x800B;
const OUTOFCONTEXT_SKIPOWN: u32 = 0x0002;

thread_local! {
    // The single slot routing the C callbacks to the controller.
    static HANDLER: RefCell<Option<Box<dyn EngineEvents>>> = const { RefCell::new(None) };
    static LOC_HOOK: Cell<usize> = const { Cell::new(0) };
    static DRAGGED: Cell<u64> = const { Cell::new(0) };
    // The window of the Grab And Move drag while its overlay shows (SNAP-100).
    static TOOL_TARGET: Cell<u64> = const { Cell::new(0) };
    // The window of the last Grab And Move drag, watched until it stops moving (SNAP-102).
    static TOOL_WATCH: Cell<u64> = const { Cell::new(0) };
}

/// Runs `f` on the controller and returns its result; `None` when no controller is installed or it is already
/// running (re-entrancy guard).
pub(crate) fn with_engine<R>(f: impl FnOnce(&mut dyn EngineEvents) -> R) -> Option<R> {
    HANDLER.with(|h| {
        let mut g = h.try_borrow_mut().ok()?;
        let b = g.as_mut()?;
        Some(f(b.as_mut()))
    })
}

fn with_handler(f: impl FnOnce(&mut dyn EngineEvents)) {
    with_engine(f);
}

pub(crate) fn dispatch_timer(kind: TimerKind) {
    with_handler(|h| DragEvents::on_timer(h, kind));
}

fn remove_loc_hook() {
    let raw = LOC_HOOK.with(|c| c.replace(0));
    if raw != 0 {
        unsafe {
            let _ = UnhookWinEvent(HWINEVENTHOOK(raw as *mut _));
        }
    }
}

unsafe extern "system" fn loc_proc(_: HWINEVENTHOOK, _ev: u32, hwnd: HWND, obj: i32, child: i32, _: u32, _: u32) {
    let id = id_of(hwnd);
    if obj == 0 && child == 0 && id != 0 && (id == DRAGGED.get() || id == TOOL_WATCH.get()) {
        with_handler(|h| DragEvents::on_location_change(h, id));
    }
}

/// Watches location changes of `hwnd`'s process; replaces the previous location hook.
fn watch(hwnd: HWND) {
    remove_loc_hook();
    unsafe {
        let mut pid = 0u32;
        GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
        let hook = SetWinEventHook(
            EVENT_LOCATIONCHANGE,
            EVENT_LOCATIONCHANGE,
            None,
            Some(loc_proc),
            pid,
            0,
            OUTOFCONTEXT_SKIPOWN,
        );
        LOC_HOOK.with(|c| c.set(hook.0 as usize));
    }
}

/// A Grab And Move overlay was shown or hidden (SNAP-100, SNAP-101).
fn on_tool_overlay(overlay: HWND, shown: bool) {
    if !shown {
        // SNAP-101: the overlay is hidden at the button release. A resize hides two overlays; the first one ends it.
        let target = TOOL_TARGET.replace(0);
        if target != 0 {
            with_handler(|h| DragEvents::on_tool_drag_end(h, target));
        }
        return;
    }
    if DRAGGED.get() != 0 {
        return; // SNAP-103: a drag run by Windows is going on
    }
    if TOOL_TARGET.get() == 0 {
        let mut cursor = POINT::default();
        unsafe {
            let _ = GetCursorPos(&raw mut cursor);
        }
        let Some(target) = crate::tool::find_tool_target(overlay, cursor) else { return };
        let id = id_of(target);
        TOOL_TARGET.set(id);
        if id != TOOL_WATCH.get() || LOC_HOOK.get() == 0 {
            watch(target);
        }
        TOOL_WATCH.set(id);
    }
    let target = TOOL_TARGET.get();
    with_handler(|h| DragEvents::on_tool_drag_start(h, target));
}

unsafe extern "system" fn overlay_proc(_: HWINEVENTHOOK, ev: u32, hwnd: HWND, obj: i32, child: i32, _: u32, _: u32) {
    if obj == 0 && child == 0 && id_of(hwnd) != 0 && crate::tool::is_tool_overlay(hwnd) {
        on_tool_overlay(hwnd, ev == EVENT_SHOW);
    }
}

unsafe extern "system" fn move_size_proc(_: HWINEVENTHOOK, ev: u32, hwnd: HWND, _: i32, _: i32, _: u32, _: u32) {
    let id = id_of(hwnd);
    match ev {
        EVENT_MOVESIZESTART => {
            DRAGGED.with(|d| d.set(id));
            TOOL_TARGET.set(0);
            TOOL_WATCH.set(0);
            watch(hwnd);
            with_handler(|h| DragEvents::on_move_size_start(h, id));
        }
        EVENT_MOVESIZEEND => {
            if id == DRAGGED.with(std::cell::Cell::get) {
                with_handler(|h| DragEvents::on_move_size_end(h, id));
            }
            remove_loc_hook();
            DRAGGED.with(|d| d.set(0));
        }
        _ => {}
    }
}

/// Permanent MOVESIZESTART..END and SHOW..HIDE hooks; must live on the UI thread running the message loop.
pub struct EventSource {
    /// Handle of the permanent move/size hook; unhooked on drop.
    hook: HWINEVENTHOOK,
    /// Handle of the permanent hook that finds Grab And Move drags (SNAP-100), or null; unhooked on drop.
    overlay_hook: HWINEVENTHOOK,
}

impl EventSource {
    /// Stores `handler` in the thread-local slot and installs the hook. Fails when the hook cannot be set.
    pub fn install(handler: Box<dyn EngineEvents>) -> Result<Self, Win32Error> {
        HANDLER.with(|h| *h.borrow_mut() = Some(handler));
        let hook = unsafe {
            SetWinEventHook(
                EVENT_MOVESIZESTART,
                EVENT_MOVESIZEEND,
                None,
                Some(move_size_proc),
                0,
                0,
                OUTOFCONTEXT_SKIPOWN,
            )
        };
        if hook.0.is_null() {
            return Err(windows::core::Error::from_thread().into());
        }
        // SNAP-100: Grab And Move runs no move/size loop; its drag shows as an overlay window. Without this hook
        // Magnetic Borders only misses Grab And Move drags, so a failure is not fatal.
        let overlay_hook =
            unsafe { SetWinEventHook(EVENT_SHOW, EVENT_HIDE, None, Some(overlay_proc), 0, 0, OUTOFCONTEXT_SKIPOWN) };
        Ok(Self { hook, overlay_hook })
    }
}

impl Drop for EventSource {
    fn drop(&mut self) {
        remove_loc_hook();
        unsafe {
            let _ = UnhookWinEvent(self.hook);
            if !self.overlay_hook.0.is_null() {
                let _ = UnhookWinEvent(self.overlay_hook);
            }
        }
        HANDLER.with(|h| *h.borrow_mut() = None);
    }
}
