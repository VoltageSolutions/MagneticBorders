//! Tray icon, hidden message window, settings-file watcher, and named-pipe server.
//! The watcher and pipe threads only post messages to the hidden window; `AppHandler` runs on the UI thread.
use crate::Win32Error;
use std::cell::RefCell;
use std::fs::File;
use std::io::{Read, Write};
use std::os::windows::io::FromRawHandle;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{mpsc, Arc};
use std::time::Duration;
use windows::core::{w, PCWSTR, PWSTR};
use windows::Win32::Foundation::{
    CloseHandle, GetLastError, LocalFree, HANDLE, HLOCAL, HWND, LPARAM, LRESULT, POINT, WPARAM,
};
use windows::Win32::Security::Authorization::{
    ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows::Win32::Security::{
    GetTokenInformation, TokenUser, PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES, TOKEN_QUERY, TOKEN_USER,
};
use windows::Win32::Storage::FileSystem::*;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Pipes::*;
use windows::Win32::System::RemoteDesktop::ProcessIdToSessionId;
use windows::Win32::System::Threading::{
    CreateProcessW, GetCurrentProcess, GetCurrentProcessId, OpenProcessToken, PROCESS_CREATION_FLAGS,
    PROCESS_INFORMATION, STARTF_FORCEOFFFEEDBACK, STARTUPINFOW,
};
use windows::Win32::UI::Shell::*;
use windows::Win32::UI::WindowsAndMessaging::*;

/// Prefix of the engine's named pipe; `pipe_name` adds the user and the session (PIPE-001).
pub const PIPE_PREFIX: &str = r"\\.\pipe\MagneticBorders";
const WM_TRAY: u32 = WM_APP + 1;
const WM_SETTINGS: u32 = WM_APP + 2;
const WM_PIPE: u32 = WM_APP + 3;
/// Posted by the pipe thread once the reply to a quit request is written (PIPE-014).
const WM_PIPE_QUIT: u32 = WM_APP + 4;
/// Posted by the watcher and pipe threads with a warning to log; lParam carries a `Box<String>`.
const WM_WARNING: u32 = WM_APP + 5;
/// Most pipe clients served at the same time; more wait for a free instance.
const MAX_PIPE_CLIENTS: usize = 4;
/// How long the watcher waits before trying again to watch a folder it could not watch (CFG-030).
const WATCH_RETRY: Duration = Duration::from_secs(5);
const DEBOUNCE_TIMER: usize = 1;
const ID_ENABLED: usize = 1;
const ID_SETTINGS: usize = 2;
const ID_EXIT: usize = 3;
const TRAY_UID: u32 = 1;

/// Engine-side behaviour behind the window; called on the UI thread only.
pub trait AppHandler {
    /// Settings file changed (debounced) or a reload was requested.
    fn on_settings_changed(&mut self);
    /// One pipe request line -> (response line, quit requested).
    fn on_pipe(&mut self, line: &str) -> (String, bool);
    /// Whether the saved master switch (`enabled`) is on.
    fn is_enabled(&self) -> bool;
    /// Flips the saved master switch in `settings.json`; the settings watcher then applies it.
    fn toggle_enabled(&mut self);
    /// A problem worth a warning line, reported by the watcher or the pipe thread.
    fn on_warning(&mut self, message: &str);
}

/// Static facts the tray shows and the watcher needs.
pub struct AppInfo {
    /// e.g. "Magnetic Borders (Rust)"
    pub title: String,
    /// Version shown in the menu header.
    pub version: String,
    /// Folder holding `settings.json`; watched for changes.
    pub data_dir: PathBuf,
}

thread_local! {
    static HANDLER: RefCell<Option<Box<dyn AppHandler>>> = const { RefCell::new(None) };
    static INFO: RefCell<Option<AppInfo>> = const { RefCell::new(None) };
    static TASKBAR_CREATED: std::cell::Cell<u32> = const { std::cell::Cell::new(0) };
}

struct PipeReq {
    line: String,
    /// The response line, and whether the request asked the engine to quit.
    reply: mpsc::Sender<(String, bool)>,
}

/// Owns the hidden window and tray icon; dropping it removes both and clears the handler slot.
pub struct Tray {
    hwnd: HWND,
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}

/// A path as a null-terminated wide string, without a round trip through UTF-8.
fn wide_os(s: &std::ffi::OsStr) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;
    s.encode_wide().chain(Some(0)).collect()
}

fn with_handler<R>(f: impl FnOnce(&mut dyn AppHandler) -> R) -> Option<R> {
    HANDLER.with(|h| h.try_borrow_mut().ok().and_then(|mut g| g.as_mut().map(|b| f(b.as_mut()))))
}

fn title() -> String {
    INFO.with(|i| i.borrow().as_ref().map_or_default(|i| i.title.clone()))
}

fn nid(hwnd: HWND) -> NOTIFYICONDATAW {
    let mut n: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
    n.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    n.hWnd = hwnd;
    n.uID = TRAY_UID;
    n
}

fn tip_text() -> String {
    let enabled = with_handler(|h| h.is_enabled()).unwrap_or(true);
    if enabled {
        title()
    } else {
        format!("{} \u{2013} disabled", title())
    }
}

fn set_tip(n: &mut NOTIFYICONDATAW) {
    let t: Vec<u16> = tip_text().encode_utf16().take(127).collect();
    n.szTip = [0; 128];
    n.szTip[..t.len()].copy_from_slice(&t);
}

fn load_icon() -> HICON {
    unsafe {
        let hinst = GetModuleHandleW(None).unwrap_or_default();
        let (cx, cy) = (GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON));
        match LoadImageW(
            Some(hinst.into()),
            // MAKEINTRESOURCEW(1): the icon's resource ID 1, passed in place of a name pointer.
            // Not `ptr::dangling()`: that is the type's alignment (2 for u16), so it loads resource 2.
            PCWSTR(std::ptr::without_provenance::<u16>(1)),
            IMAGE_ICON,
            cx,
            cy,
            LR_DEFAULTCOLOR | LR_SHARED,
        ) {
            Ok(h) => HICON(h.0),
            Err(_) => LoadIconW(None, IDI_APPLICATION).unwrap_or_default(),
        }
    }
}

fn add_icon(hwnd: HWND) {
    unsafe {
        let mut n = nid(hwnd);
        n.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        n.uCallbackMessage = WM_TRAY;
        n.hIcon = load_icon();
        set_tip(&mut n);
        let _ = Shell_NotifyIconW(NIM_ADD, &raw const n);
        n.Anonymous.uVersion = NOTIFYICON_VERSION_4;
        let _ = Shell_NotifyIconW(NIM_SETVERSION, &raw const n);
    }
}

fn refresh_tip(hwnd: HWND) {
    unsafe {
        let mut n = nid(hwnd);
        n.uFlags = NIF_TIP;
        set_tip(&mut n);
        let _ = Shell_NotifyIconW(NIM_MODIFY, &raw const n);
    }
}

/// `MagneticBorders.Settings.exe` next to the app, else in `settings\` (release zip and tester build),
/// `..\settings\` (`artifacts\local\<arch>\`) or `..\..\settings\<arch>\` (`artifacts\<build>\<arch>\`).
fn find_settings_app() -> Option<PathBuf> {
    const EXE: &str = "MagneticBorders.Settings.exe";
    let dir = std::env::current_exe().ok()?.parent()?.to_path_buf();
    let mut candidates = vec![dir.join(EXE), dir.join("settings").join(EXE), dir.join("..").join("settings").join(EXE)];
    if let Some(arch) = dir.file_name() {
        candidates.push(dir.join("..").join("..").join("settings").join(arch).join(EXE));
    }
    candidates.into_iter().find(|p| p.is_file())
}

/// Starts the settings app with `--flyout` or as a full window.
fn launch_settings(flyout: bool) -> bool {
    launch_settings_with(if flyout { "--flyout" } else { "" })
}

/// Starts the settings app with the command-line arguments `args` (none when empty). Uses `CreateProcessW` with
/// `STARTF_FORCEOFFFEEDBACK` so Windows does not show the "app starting" busy cursor while the new process creates
/// its first window.
pub(crate) fn launch_settings_with(args: &str) -> bool {
    let Some(exe) = find_settings_app() else { return false };
    let tail = if args.is_empty() { String::new() } else { format!(" {args}") };
    let mut cmd = wide(&format!("\"{}\"{tail}", exe.display()));
    let dir = exe.parent().map(|d| wide(&d.display().to_string()));
    let app = wide(&exe.display().to_string());
    let si =
        STARTUPINFOW { cb: size_of::<STARTUPINFOW>() as u32, dwFlags: STARTF_FORCEOFFFEEDBACK, ..Default::default() };
    let mut pi = PROCESS_INFORMATION::default();
    unsafe {
        let started = CreateProcessW(
            PCWSTR(app.as_ptr()),
            Some(PWSTR(cmd.as_mut_ptr())),
            None,
            None,
            false,
            PROCESS_CREATION_FLAGS(0),
            None,
            dir.as_ref().map_or(PCWSTR::null(), |d| PCWSTR(d.as_ptr())),
            &raw const si,
            &raw mut pi,
        )
        .is_ok();
        if started {
            let _ = CloseHandle(pi.hThread);
            let _ = CloseHandle(pi.hProcess);
        }
        started
    }
}

unsafe fn show_menu(hwnd: HWND) {
    unsafe {
        let Ok(menu) = CreatePopupMenu() else { return };
        let enabled = with_handler(|h| h.is_enabled()).unwrap_or(true);
        let version = INFO.with(|i| i.borrow().as_ref().map_or_default(|i| i.version.clone()));
        let header = wide(&format!("{} {}", title(), version));
        let _ = AppendMenuW(menu, MF_STRING | MF_DISABLED, 0, PCWSTR(header.as_ptr()));
        let _ = AppendMenuW(menu, if enabled { MF_STRING | MF_CHECKED } else { MF_STRING }, ID_ENABLED, w!("Enabled"));
        let _ = AppendMenuW(menu, MF_STRING, ID_SETTINGS, w!("Settings\u{2026}"));
        let _ = AppendMenuW(menu, MF_SEPARATOR, 0, PCWSTR::null());
        let _ = AppendMenuW(menu, MF_STRING, ID_EXIT, w!("Exit"));
        let mut pt = POINT::default();
        let _ = GetCursorPos(&raw mut pt);
        let _ = SetForegroundWindow(hwnd);
        let cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.x, pt.y, None, hwnd, None);
        let _ = PostMessageW(Some(hwnd), WM_NULL, WPARAM(0), LPARAM(0));
        let _ = DestroyMenu(menu);
        match cmd.0 as usize {
            ID_ENABLED => {
                with_handler(|h| h.toggle_enabled());
            }
            ID_SETTINGS => {
                launch_settings(false);
            }
            ID_EXIT => PostQuitMessage(0),
            _ => {}
        }
    }
}

unsafe extern "system" fn wndproc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    unsafe {
        if msg != 0 && msg == TASKBAR_CREATED.with(std::cell::Cell::get) {
            add_icon(hwnd);
            return LRESULT(0);
        }
        match msg {
            WM_TRAY => {
                match (lp.0 as u32) & 0xFFFF {
                    WM_LBUTTONUP => {
                        if !launch_settings(true) {
                            show_menu(hwnd);
                        }
                    }
                    WM_RBUTTONUP | WM_CONTEXTMENU => show_menu(hwnd),
                    _ => {}
                }
                LRESULT(0)
            }
            WM_SETTINGS => {
                SetTimer(Some(hwnd), DEBOUNCE_TIMER, 100, None);
                LRESULT(0)
            }
            WM_TIMER if wp.0 == DEBOUNCE_TIMER => {
                let _ = KillTimer(Some(hwnd), DEBOUNCE_TIMER);
                with_handler(|h| h.on_settings_changed());
                refresh_tip(hwnd);
                LRESULT(0)
            }
            WM_PIPE => {
                let req = Box::from_raw(lp.0 as *mut PipeReq);
                let reply = with_handler(|h| h.on_pipe(&req.line))
                    .unwrap_or_else(|| (r#"{"ok":false,"error":"busy"}"#.to_string(), false));
                let _ = req.reply.send(reply);
                refresh_tip(hwnd);
                LRESULT(0)
            }
            // The pipe thread has written the reply to a quit request, so the engine can exit at once (PIPE-014).
            WM_PIPE_QUIT => {
                PostQuitMessage(0);
                LRESULT(0)
            }
            WM_WARNING => {
                let message = Box::from_raw(lp.0 as *mut String);
                with_handler(|h| h.on_warning(&message));
                LRESULT(0)
            }
            _ => DefWindowProcW(hwnd, msg, wp, lp),
        }
    }
}

/// Where the watcher and pipe threads send their work: the hidden window in the engine, a recorder in tests.
trait Sink: Send + Sync {
    /// Hands a request line to the UI thread and waits up to 500 ms for the reply and whether it asked to quit.
    fn request(&self, line: String) -> (String, bool);
    /// Tells the UI thread to exit, after the reply to `quit` was written (PIPE-014).
    fn quit(&self);
    /// Reports a change in the data folder; false when nobody listens any more, which ends the watcher.
    fn settings_changed(&self) -> bool;
    /// A problem worth a warning line.
    fn warn(&self, message: String);
}

/// The engine's sink: posts messages to the hidden window, whose wndproc runs on the UI thread.
struct WindowSink(usize);

impl WindowSink {
    fn hwnd(&self) -> HWND {
        HWND(self.0 as *mut _)
    }
}

impl Sink for WindowSink {
    fn request(&self, line: String) -> (String, bool) {
        let (tx, rx) = mpsc::channel();
        let boxed = Box::into_raw(Box::new(PipeReq { line, reply: tx }));
        if unsafe { PostMessageW(Some(self.hwnd()), WM_PIPE, WPARAM(0), LPARAM(boxed as isize)) }.is_err() {
            unsafe { drop(Box::from_raw(boxed)) };
            return (r#"{"ok":false,"error":"engine busy"}"#.to_string(), false);
        }
        rx.recv_timeout(Duration::from_millis(500))
            .unwrap_or_else(|_| (r#"{"ok":false,"error":"timeout"}"#.to_string(), false))
    }

    fn quit(&self) {
        unsafe {
            let _ = PostMessageW(Some(self.hwnd()), WM_PIPE_QUIT, WPARAM(0), LPARAM(0));
        }
    }

    fn settings_changed(&self) -> bool {
        unsafe { PostMessageW(Some(self.hwnd()), WM_SETTINGS, WPARAM(0), LPARAM(0)).is_ok() }
    }

    fn warn(&self, message: String) {
        let boxed = Box::into_raw(Box::new(message));
        if unsafe { PostMessageW(Some(self.hwnd()), WM_WARNING, WPARAM(0), LPARAM(boxed as isize)) }.is_err() {
            drop(unsafe { Box::from_raw(boxed) });
        }
    }
}

/// Watches the data folder and reports each change. When the folder cannot be watched it warns once and tries again
/// after `retry` (5 seconds in the engine, CFG-030). Returns when the sink stops listening.
fn watch_thread(dir: &Path, sink: &dyn Sink, retry: Duration) {
    let d = wide_os(dir.as_os_str());
    let mut warned = false;
    loop {
        let opened = unsafe {
            CreateFileW(
                PCWSTR(d.as_ptr()),
                FILE_LIST_DIRECTORY.0,
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                None,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS,
                None,
            )
        };
        let h = match opened {
            Ok(h) => h,
            Err(e) => {
                if !warned {
                    sink.warn(format!(
                        "settings: could not watch the data folder (error {}); retrying every 5 s",
                        e.code().0 & 0xFFFF
                    ));
                }
                warned = true;
                std::thread::sleep(retry);
                continue;
            }
        };
        if warned {
            sink.warn("settings: watching the data folder".to_string());
            warned = false;
            if !sink.settings_changed() {
                return; // changes made while it was not watched
            }
        }
        let mut buf = [0u32; 2048];
        loop {
            let mut got = 0u32;
            let r = unsafe {
                ReadDirectoryChangesW(
                    h,
                    buf.as_mut_ptr().cast(),
                    (buf.len() * 4) as u32,
                    false,
                    FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_SIZE,
                    Some(&raw mut got),
                    None,
                    None,
                )
            };
            if r.is_err() {
                break;
            }
            if !sink.settings_changed() {
                unsafe {
                    let _ = CloseHandle(h);
                }
                return;
            }
        }
        // The watch failed: start a new one after the retry delay.
        unsafe {
            let _ = CloseHandle(h);
        }
        std::thread::sleep(retry);
    }
}

/// Reads one line (without the line break) from `pending` and the pipe. `None` when the client closed the pipe
/// or sent more than 1 MiB without a line break.
fn read_line(r: &mut &File, pending: &mut Vec<u8>) -> Option<String> {
    let mut b = [0u8; 4096];
    loop {
        if let Some(nl) = pending.iter().position(|&c| c == b'\n') {
            let mut line: Vec<u8> = pending.drain(..=nl).collect();
            line.pop();
            if line.last() == Some(&b'\r') {
                line.pop();
            }
            return Some(String::from_utf8_lossy(&line).into_owned());
        }
        match r.read(&mut b) {
            Ok(0) | Err(_) => return None,
            Ok(n) => pending.extend_from_slice(&b[..n]),
        }
        if pending.len() > 1 << 20 {
            return None;
        }
    }
}

/// Answers request lines until the client closes the pipe (PIPE-001).
fn serve_client(f: &File, sink: &dyn Sink) {
    let mut r = f;
    let mut pending = Vec::new();
    while let Some(line) = read_line(&mut r, &mut pending) {
        let (resp, quit) = sink.request(line);
        let mut w = f;
        let written = w.write_all(format!("{resp}\n").as_bytes()).is_ok();
        if written {
            let _ = w.sync_all_pipe();
        }
        // PIPE-014: the reply is written and flushed before the engine is told to exit, so it needs no wait.
        if quit {
            sink.quit();
            break;
        }
        if !written {
            break;
        }
    }
}

trait SyncPipe {
    fn sync_all_pipe(&mut self) -> std::io::Result<()>;
}
impl SyncPipe for &File {
    fn sync_all_pipe(&mut self) -> std::io::Result<()> {
        File::sync_all(self)
    }
}

/// The current user's SID as a string (S-1-5-21-...), or `None` when it cannot be read.
pub fn current_user_sid() -> Option<String> {
    unsafe {
        let mut token = HANDLE::default();
        OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw mut token).ok()?;
        let mut size = 0u32;
        let _ = GetTokenInformation(token, TokenUser, None, 0, &raw mut size);
        // u64 elements keep the buffer aligned for TOKEN_USER, which holds pointers.
        let mut buf = vec![0u64; (size as usize).div_ceil(8)];
        let read = GetTokenInformation(token, TokenUser, Some(buf.as_mut_ptr().cast()), size, &raw mut size);
        let _ = CloseHandle(token);
        read.ok()?;
        let user = &*buf.as_ptr().cast::<TOKEN_USER>();
        let mut text = PWSTR::null();
        ConvertSidToStringSidW(user.User.Sid, &raw mut text).ok()?;
        let sid = text.to_string().ok();
        let _ = LocalFree(Some(HLOCAL(text.0.cast())));
        sid
    }
}

/// Full name of the control pipe for this user and session: `\\.\pipe\MagneticBorders-<user SID>-<session id>`
/// (PIPE-001). One engine runs per session, like the instance lock.
pub fn pipe_name() -> String {
    let mut session = 0u32;
    unsafe {
        let _ = ProcessIdToSessionId(GetCurrentProcessId(), &raw mut session);
    }
    format!("{PIPE_PREFIX}-{}-{session}", current_user_sid().unwrap_or_default())
}

/// Owner and DACL of the pipe: owned by the current user and open to the current user only (PIPE-002). The owner is
/// set explicitly, because an elevated engine would otherwise make the Administrators group the owner, and the
/// settings app checks that the pipe's owner is its own user. The descriptor is never freed: the pipe thread uses it
/// for the life of the process.
fn user_only_descriptor() -> Option<PSECURITY_DESCRIPTOR> {
    let sid = current_user_sid()?;
    let sddl = wide(&format!("O:{sid}D:P(A;;GA;;;{sid})"));
    let mut sd = PSECURITY_DESCRIPTOR::default();
    unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(PCWSTR(sddl.as_ptr()), SDDL_REVISION_1, &raw mut sd, None)
            .ok()?;
    }
    Some(sd)
}

/// Accepts clients on the control pipe, serving each on a thread of its own, at most `MAX_PIPE_CLIENTS` at a time.
/// When the pipe cannot be created it warns once and tries again every 200 ms. When `descriptor` cannot build the
/// user-only security descriptor it warns and returns: the pipe stays off rather than open to others (PIPE-002).
fn pipe_thread(name: &str, sink: &Arc<dyn Sink>, descriptor: fn() -> Option<PSECURITY_DESCRIPTOR>) {
    let name = wide(name);
    let Some(sd) = descriptor() else {
        sink.warn("pipe: could not build the user-only security descriptor; the control pipe is off".to_string());
        return;
    };
    let sa = SECURITY_ATTRIBUTES {
        nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: sd.0,
        bInheritHandle: false.into(),
    };
    let active = Arc::new(AtomicUsize::new(0));
    let mut first = true;
    let mut warned = false;
    loop {
        if active.load(Ordering::Acquire) >= MAX_PIPE_CLIENTS {
            std::thread::sleep(Duration::from_millis(20));
            continue;
        }
        let flags = if first { PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE } else { PIPE_ACCESS_DUPLEX };
        let h = unsafe {
            CreateNamedPipeW(
                PCWSTR(name.as_ptr()),
                flags,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                PIPE_UNLIMITED_INSTANCES,
                65536,
                65536,
                0,
                Some(std::ptr::from_ref(&sa)),
            )
        };
        if h.is_invalid() {
            if !warned {
                let code = unsafe { GetLastError() }.0;
                sink.warn(format!("pipe: could not create the control pipe (error {code}); retrying"));
            }
            warned = true;
            std::thread::sleep(Duration::from_millis(200));
            continue;
        }
        if warned {
            sink.warn("pipe: created the control pipe".to_string());
        }
        warned = false;
        first = false;
        // ERROR_PIPE_CONNECTED (the client raced the server) also counts as connected.
        let _ = unsafe { ConnectNamedPipe(h, None) };
        active.fetch_add(1, Ordering::AcqRel);
        let active = Arc::clone(&active);
        let sink = Arc::clone(sink);
        let raw = h.0 as usize;
        std::thread::spawn(move || {
            let pipe = HANDLE(raw as *mut _);
            // The File owns the handle and closes it when the client is done.
            let file = unsafe { File::from_raw_handle(pipe.0) };
            serve_client(&file, sink.as_ref());
            unsafe {
                let _ = DisconnectNamedPipe(pipe);
            }
            drop(file);
            active.fetch_sub(1, Ordering::AcqRel);
        });
    }
}

impl Tray {
    /// Creates the hidden window + tray icon and starts the watcher and pipe threads.
    /// Call on the UI thread, before the message loop.
    pub fn create(info: AppInfo, handler: Box<dyn AppHandler>) -> Result<Tray, Win32Error> {
        let data_dir = info.data_dir.clone();
        INFO.with(|i| *i.borrow_mut() = Some(info));
        HANDLER.with(|h| *h.borrow_mut() = Some(handler));
        unsafe {
            TASKBAR_CREATED.with(|t| t.set(RegisterWindowMessageW(w!("TaskbarCreated"))));
            let hinst = GetModuleHandleW(None)?;
            let class = w!("MagneticBordersHost");
            let wc = WNDCLASSW {
                lpfnWndProc: Some(wndproc),
                hInstance: hinst.into(),
                lpszClassName: class,
                ..Default::default()
            };
            RegisterClassW(&raw const wc);
            let hwnd = CreateWindowExW(
                WINDOW_EX_STYLE(0),
                class,
                w!("Magnetic Borders"),
                WINDOW_STYLE(0),
                0,
                0,
                0,
                0,
                None,
                None,
                Some(hinst.into()),
                None,
            )?;
            add_icon(hwnd);
            let raw = hwnd.0 as usize;
            std::thread::spawn(move || watch_thread(&data_dir, &WindowSink(raw), WATCH_RETRY));
            std::thread::spawn(move || {
                pipe_thread(&pipe_name(), &(Arc::new(WindowSink(raw)) as Arc<dyn Sink>), user_only_descriptor);
            });
            Ok(Tray { hwnd })
        }
    }
}

impl Drop for Tray {
    fn drop(&mut self) {
        unsafe {
            let n = nid(self.hwnd);
            let _ = Shell_NotifyIconW(NIM_DELETE, &raw const n);
            let _ = DestroyWindow(self.hwnd);
        }
        HANDLER.with(|h| *h.borrow_mut() = None);
    }
}

/// Client side: send one request line to the running engine, return the response line.
pub fn pipe_request(line: &str) -> Option<String> {
    pipe_request_to(&pipe_name(), line)
}

/// Sends one request line to the pipe `name` and returns the response line.
fn pipe_request_to(name: &str, line: &str) -> Option<String> {
    let mut f = std::fs::OpenOptions::new().read(true).write(true).open(name).ok()?;
    f.write_all(format!("{line}\n").as_bytes()).ok()?;
    let mut out = Vec::new();
    let mut b = [0u8; 1024];
    while !out.contains(&b'\n') {
        match f.read(&mut b) {
            Ok(0) | Err(_) => break,
            Ok(n) => out.extend_from_slice(&b[..n]),
        }
    }
    Some(String::from_utf8_lossy(&out).trim().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::AtomicBool;
    use std::sync::Mutex;

    /// Answers each request with `echo:<line>`, treats `quit` as a quit, and records what the threads report.
    #[derive(Default)]
    struct Recorder {
        quits: AtomicUsize,
        changes: AtomicUsize,
        warnings: Mutex<Vec<String>>,
        stopped: AtomicBool,
    }

    impl Sink for Recorder {
        fn request(&self, line: String) -> (String, bool) {
            let quit = line == "quit";
            (format!("echo:{line}"), quit)
        }
        fn quit(&self) {
            self.quits.fetch_add(1, Ordering::SeqCst);
        }
        fn settings_changed(&self) -> bool {
            self.changes.fetch_add(1, Ordering::SeqCst);
            !self.stopped.load(Ordering::SeqCst)
        }
        fn warn(&self, message: String) {
            self.warnings.lock().unwrap().push(message);
        }
    }

    impl Recorder {
        fn warned(&self, start: &str) -> usize {
            self.warnings.lock().unwrap().iter().filter(|w| w.starts_with(start)).count()
        }
    }

    /// Waits up to 5 s for `done`.
    fn eventually(done: impl Fn() -> bool) -> bool {
        for _ in 0..250 {
            if done() {
                return true;
            }
            std::thread::sleep(Duration::from_millis(20));
        }
        done()
    }

    /// A pipe name of its own for each test, so a running engine or another test cannot answer.
    fn test_pipe(tag: &str) -> String {
        format!(r"\\.\pipe\MagneticBordersTest-{}-{tag}", std::process::id())
    }

    fn start_pipe(name: &str) -> Arc<Recorder> {
        let recorder = Arc::new(Recorder::default());
        let sink: Arc<dyn Sink> = recorder.clone();
        let name = name.to_string();
        std::thread::spawn(move || pipe_thread(&name, &sink, user_only_descriptor));
        recorder
    }

    fn ask(name: &str, line: &str) -> Option<String> {
        let mut reply = None;
        for _ in 0..100 {
            reply = pipe_request_to(name, line);
            if reply.is_some() {
                break;
            }
            std::thread::sleep(Duration::from_millis(20));
        }
        reply
    }

    #[test]
    fn the_pipe_answers_each_request_line() {
        let name = test_pipe("answer");
        let _recorder = start_pipe(&name);
        assert_eq!(ask(&name, "status").as_deref(), Some("echo:status"));
        assert_eq!(ask(&name, "reload").as_deref(), Some("echo:reload"));
    }

    #[test]
    fn quit_is_reported_after_the_reply_is_written() {
        // PIPE-014
        let name = test_pipe("quit");
        let recorder = start_pipe(&name);
        assert_eq!(ask(&name, "quit").as_deref(), Some("echo:quit"));
        assert!(eventually(|| recorder.quits.load(Ordering::SeqCst) == 1));
    }

    #[test]
    fn a_client_that_never_reads_does_not_stall_the_pipe() {
        // R-01: each client has a thread of its own.
        let name = test_pipe("stall");
        let _recorder = start_pipe(&name);
        assert!(ask(&name, "ready").is_some());
        let mut idle = std::fs::OpenOptions::new().read(true).write(true).open(&name).expect("idle client");
        idle.write_all(b"status\n").expect("write");
        assert_eq!(ask(&name, "status").as_deref(), Some("echo:status"));
    }

    #[test]
    fn a_second_server_on_the_same_name_warns_once_and_keeps_trying() {
        let name = test_pipe("second");
        let _first = start_pipe(&name);
        assert!(ask(&name, "ready").is_some());
        let second = start_pipe(&name);
        assert!(eventually(|| second.warned("pipe: could not create the control pipe") == 1));
        std::thread::sleep(Duration::from_millis(500));
        assert_eq!(second.warned("pipe: could not create the control pipe"), 1);
    }

    #[test]
    fn without_a_user_only_descriptor_the_pipe_stays_off() {
        // PIPE-002: a pipe with the default DACL would be open to others, so there is none.
        let name = test_pipe("no-descriptor");
        let recorder = Arc::new(Recorder::default());
        let sink: Arc<dyn Sink> = recorder.clone();
        let thread_name = name.clone();
        let thread = std::thread::spawn(move || pipe_thread(&thread_name, &sink, || None));
        assert!(eventually(|| thread.is_finished()));
        assert_eq!(recorder.warned("pipe: could not build the user-only security descriptor"), 1);
        assert_eq!(pipe_request_to(&name, "status"), None);
    }

    #[test]
    fn the_watcher_reports_changes_and_retries_a_missing_folder() {
        // CFG-030
        let dir = std::env::temp_dir().join(format!("mb-watch-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        let recorder = Arc::new(Recorder::default());
        let sink = Arc::clone(&recorder);
        let path = dir.clone();
        let watcher = std::thread::spawn(move || watch_thread(&path, sink.as_ref(), Duration::from_millis(50)));
        assert!(eventually(|| recorder.warned("settings: could not watch the data folder") == 1));
        std::fs::create_dir_all(&dir).expect("create the folder");
        // Watching again reports once for changes made meanwhile.
        assert!(eventually(|| recorder.warned("settings: watching the data folder") == 1));
        assert!(eventually(|| recorder.changes.load(Ordering::SeqCst) >= 1));
        let before = recorder.changes.load(Ordering::SeqCst);
        std::fs::write(dir.join("settings.json"), "{}").expect("write");
        assert!(eventually(|| recorder.changes.load(Ordering::SeqCst) > before));
        // A change after the sink stops listening ends the watcher.
        recorder.stopped.store(true, Ordering::SeqCst);
        std::fs::write(dir.join("settings.json"), "{\"schema\":1}").expect("write");
        assert!(eventually(|| watcher.is_finished()));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn the_pipe_name_is_per_user_and_session() {
        // PIPE-001
        let sid = current_user_sid().expect("the current user's SID");
        assert!(sid.starts_with("S-1-"), "{sid}");
        let mut session = 0u32;
        unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &raw mut session) }.expect("session id");
        assert_eq!(pipe_name(), format!(r"\\.\pipe\MagneticBorders-{sid}-{session}"));
    }

    #[test]
    fn the_pipe_is_owned_by_and_open_to_the_current_user_only() {
        // PIPE-002: compared as SIDs, since SDDL text may print a well-known account as an alias (the runner's
        // built-in Administrator is "LA"). The owner stays the user on the elevated CI runner too.
        use std::os::windows::fs::OpenOptionsExt;
        use std::os::windows::io::AsRawHandle;
        use windows::Win32::Security::Authorization::{ConvertStringSidToSidW, GetSecurityInfo, SE_KERNEL_OBJECT};
        use windows::Win32::Security::{
            EqualSid, GetAce, GetSecurityDescriptorControl, ACCESS_ALLOWED_ACE, ACL, DACL_SECURITY_INFORMATION,
            OWNER_SECURITY_INFORMATION, PSID, SE_DACL_PROTECTED,
        };
        const READ_WRITE_AND_READ_CONTROL: u32 = 0x8000_0000 | 0x4000_0000 | 0x0002_0000;
        let name = test_pipe("acl");
        let _recorder = start_pipe(&name);
        assert!(ask(&name, "ready").is_some());
        let client = std::fs::OpenOptions::new()
            .read(true)
            .write(true)
            .access_mode(READ_WRITE_AND_READ_CONTROL)
            .open(&name)
            .expect("client");
        let sid = wide(&current_user_sid().expect("the current user's SID"));
        unsafe {
            let mut owner = PSID::default();
            let mut dacl: *mut ACL = std::ptr::null_mut();
            let mut sd = PSECURITY_DESCRIPTOR::default();
            let err = GetSecurityInfo(
                HANDLE(client.as_raw_handle()),
                SE_KERNEL_OBJECT,
                OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION,
                Some(&raw mut owner),
                None,
                Some(&raw mut dacl),
                None,
                Some(&raw mut sd),
            );
            assert!(err.is_ok(), "{err:?}");
            let mut me = PSID::default();
            ConvertStringSidToSidW(PCWSTR(sid.as_ptr()), &raw mut me).expect("the user's SID");
            assert!(EqualSid(owner, me).is_ok(), "the owner is the user");
            // One allow entry (type 0), for the user, and nothing inherited.
            assert!(!dacl.is_null());
            assert_eq!((*dacl).AceCount, 1);
            let mut ace: *mut core::ffi::c_void = std::ptr::null_mut();
            GetAce(dacl, 0, &raw mut ace).expect("the entry");
            let allowed = ace.cast::<ACCESS_ALLOWED_ACE>();
            assert_eq!((*allowed).Header.AceType, 0);
            assert!(EqualSid(PSID((&raw mut (*allowed).SidStart).cast()), me).is_ok(), "the entry is for the user");
            let (mut control, mut revision) = (0u16, 0u32);
            GetSecurityDescriptorControl(sd, &raw mut control, &raw mut revision).expect("control");
            assert_ne!(control & SE_DACL_PROTECTED.0, 0);
            let _ = LocalFree(Some(HLOCAL(me.0)));
            let _ = LocalFree(Some(HLOCAL(sd.0)));
        }
    }

    #[test]
    fn a_path_becomes_a_null_terminated_wide_string() {
        assert_eq!(wide_os(std::ffi::OsStr::new("ab")), vec![u16::from(b'a'), u16::from(b'b'), 0]);
    }
}
