//! `Win32Elevation`: elevation of this process and of other windows' processes, the notice's dismissal time in the
//! registry, and the request to the settings app to show the notice (ENG-110 to ENG-115).

use crate::util::hwnd_of;
use std::ffi::c_void;
use windows::core::PCWSTR;
use windows::Win32::Foundation::{CloseHandle, HANDLE, HWND};
use windows::Win32::Security::{GetTokenInformation, TokenElevation, TOKEN_ELEVATION, TOKEN_QUERY};
use windows::Win32::System::Registry::{RegGetValueW, HKEY_CURRENT_USER, RRF_RT_REG_QWORD};
use windows::Win32::System::Threading::{
    GetCurrentProcess, OpenProcess, OpenProcessToken, PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows::Win32::UI::WindowsAndMessaging::GetWindowThreadProcessId;

/// Registry key (under `HKEY_CURRENT_USER`) whose default value holds when the user chose Don't show again on the
/// notice, as a `REG_QWORD` of seconds since 1970. The settings app writes it (UI-072); the engine reads it (ENG-113).
pub const ELEVATED_NOTICE_KEY: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\{69557e3a-943d-47b2-862f-fd9a57010d88}";

/// True when `process` runs elevated (`TokenElevation`). False when its token cannot be read.
pub fn process_elevated(process: HANDLE) -> bool {
    unsafe {
        let mut token = HANDLE::default();
        // Not `is_invalid`: the pseudo handle of the current process is -1, which `is_invalid` rejects.
        if process.0.is_null() || OpenProcessToken(process, TOKEN_QUERY, &raw mut token).is_err() {
            return false;
        }
        let mut elevation = TOKEN_ELEVATION::default();
        let mut size = 0u32;
        let read = GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elevation).cast::<c_void>()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut size,
        );
        let _ = CloseHandle(token);
        read.is_ok() && elevation.TokenIsElevated != 0
    }
}

/// True when the process of `hwnd` runs elevated. False when that cannot be read.
pub fn window_elevated(hwnd: HWND) -> bool {
    unsafe {
        let mut pid = 0u32;
        GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
        if pid == 0 {
            return false;
        }
        let Ok(process) = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) else { return false };
        let elevated = process_elevated(process);
        let _ = CloseHandle(process);
        elevated
    }
}

/// The `Elevation` port on Win32.
pub struct Win32Elevation {
    key: Vec<u16>,
}

impl Win32Elevation {
    /// Reads the dismissal time from `key` under `HKEY_CURRENT_USER` (`ELEVATED_NOTICE_KEY` outside tests).
    pub fn new(key: &str) -> Self {
        Self { key: key.encode_utf16().chain(std::iter::once(0)).collect() }
    }
}

impl Default for Win32Elevation {
    fn default() -> Self {
        Self::new(ELEVATED_NOTICE_KEY)
    }
}

impl mb_app::Elevation for Win32Elevation {
    fn self_elevated(&self) -> bool {
        process_elevated(unsafe { GetCurrentProcess() })
    }

    fn is_elevated(&self, id: u64) -> bool {
        window_elevated(hwnd_of(id))
    }

    fn notice_dismissed_at(&self) -> Option<i64> {
        let mut value = 0u64;
        let mut size = u32::try_from(size_of::<u64>()).unwrap_or(0);
        let error = unsafe {
            RegGetValueW(
                HKEY_CURRENT_USER,
                PCWSTR(self.key.as_ptr()),
                PCWSTR::null(),
                RRF_RT_REG_QWORD,
                None,
                Some((&raw mut value).cast::<c_void>()),
                Some(&raw mut size),
            )
        };
        if error.0 != 0 {
            return None;
        }
        i64::try_from(value).ok()
    }

    fn now_seconds(&self) -> i64 {
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_or(0, |d| i64::try_from(d.as_secs()).unwrap_or(i64::MAX))
    }

    /// Starts the settings app with `--elevated-notice` (ENG-114).
    fn show_notice(&self) -> bool {
        crate::app::launch_settings_with("--elevated-notice")
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_app::Elevation;
    use windows::core::w;
    use windows::Win32::System::LibraryLoader::GetModuleHandleW;
    use windows::Win32::System::Registry::{RegDeleteKeyW, RegSetKeyValueW, REG_QWORD};
    use windows::Win32::UI::WindowsAndMessaging::{CreateWindowExW, DestroyWindow, WINDOW_EX_STYLE, WS_POPUP};

    #[test]
    fn a_window_of_this_process_is_elevated_exactly_when_this_process_is() {
        // ENG-110, ENG-116
        let e = Win32Elevation::default();
        let own = unsafe {
            CreateWindowExW(
                WINDOW_EX_STYLE::default(),
                w!("STATIC"),
                w!("elevation test"),
                WS_POPUP,
                160,
                160,
                100,
                100,
                None,
                None,
                GetModuleHandleW(None).ok().map(Into::into),
                None,
            )
            .expect("a test window")
        };
        assert_eq!(e.is_elevated(crate::util::id_of(own)), e.self_elevated());
        assert_eq!(e.self_elevated(), process_elevated(unsafe { GetCurrentProcess() }));
        assert!(!window_elevated(HWND::default()));
        assert!(!process_elevated(HANDLE::default()));
        unsafe {
            let _ = DestroyWindow(own);
        }
    }

    #[test]
    fn reads_when_the_notice_was_dismissed() {
        // ENG-113: a leaf key next to the real one, so deleting it leaves nothing behind.
        let key =
            r"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DontShowMeThisDialogAgain\MagneticBorders.RustTest";
        let wkey: Vec<u16> = key.encode_utf16().chain(std::iter::once(0)).collect();
        unsafe {
            let _ = RegDeleteKeyW(HKEY_CURRENT_USER, PCWSTR(wkey.as_ptr()));
        }
        let e = Win32Elevation::new(key);
        assert_eq!(e.notice_dismissed_at(), None);
        let at = 1_700_000_000u64;
        let set = unsafe {
            RegSetKeyValueW(
                HKEY_CURRENT_USER,
                PCWSTR(wkey.as_ptr()),
                PCWSTR::null(),
                REG_QWORD.0,
                Some((&raw const at).cast::<c_void>()),
                u32::try_from(size_of::<u64>()).unwrap(),
            )
        };
        assert_eq!(set.0, 0);
        assert_eq!(e.notice_dismissed_at(), Some(1_700_000_000));
        assert!(e.now_seconds() > 1_700_000_000);
        unsafe {
            assert_eq!(RegDeleteKeyW(HKEY_CURRENT_USER, PCWSTR(wkey.as_ptr())).0, 0);
        }
    }
}
