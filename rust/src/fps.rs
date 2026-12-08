// Compteur de FPS (port de Optimization/FpsOverlay.cs).
// Images comptées par ETW (Present de DXGI et du noyau graphique DxgKrnl, comme PresentMon) : rien d'injecté dans le jeu.
// ETW temps réel exige l'admin : l'app se relance en admin (--fps-trace), qui écrit chaque 100 ms « pid fps » dans un fichier lu ici.
// Limite : un vrai plein écran exclusif peut passer devant.
use std::collections::{HashMap, VecDeque};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::sync::{LazyLock, Mutex};
use std::time::{Duration, Instant, SystemTime};
use tauri::AppHandle;
use windows::core::{w, GUID, HSTRING, PCWSTR, PWSTR};
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_EXTENDED_FRAME_BOUNDS};
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::System::Diagnostics::Etw::*;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Threading::{OpenProcess, WaitForSingleObject, PROCESS_SYNCHRONIZE};
use windows::Win32::UI::HiDpi::GetDpiForWindow;
use windows::Win32::UI::WindowsAndMessaging::*;

pub const HELPER_FLAG: &str = "--fps-trace";
const DXGI: GUID = GUID::from_u128(0xCA11C036_0102_4A2D_A6AD_F03CFED5D3C9);
const DXGI_PRESENT: u16 = 42;
const DXGKRNL: GUID = GUID::from_u128(0x802EC45A_1E99_4B83_9920_87C98277BA9D);
const KERNEL_PRESENT: u16 = 184;
const KERNEL_PRESENT_KEYWORD: u64 = 0x800_0000; // Mot-clé des Present : évite le flot des autres (≈ 10 000/s).

fn data_file() -> PathBuf {
    std::env::temp_dir().join("TrackAnything-fps.txt")
}
fn stop_file(data: &std::path::Path) -> PathBuf {
    PathBuf::from(format!("{}.stop", data.display()))
}

// ================= Côté app : la petite fenêtre =================

static RUNNING: AtomicBool = AtomicBool::new(false);
static WINDOW: AtomicIsize = AtomicIsize::new(0);
static TEXT: Mutex<String> = Mutex::new(String::new());
static LAST: Mutex<Option<u32>> = Mutex::new(None);

pub fn running() -> bool {
    RUNNING.load(Ordering::SeqCst)
}

/// Lance le comptage (invite UAC) et le compteur. false si l'invite a été refusée.
pub fn start(app: &AppHandle) -> bool {
    if running() {
        return true;
    }
    let data = data_file();
    _ = std::fs::remove_file(stop_file(&data));
    _ = std::fs::remove_file(&data);
    let exe = std::env::current_exe().unwrap_or_default();
    let args = format!("{HELPER_FLAG} {} \"{}\"", std::process::id(), data.display());
    if crate::optimize::elevate(&exe.to_string_lossy(), &args, false).is_err() {
        return false; // « Non » dans l'invite UAC
    }
    RUNNING.store(true, Ordering::SeqCst);
    *TEXT.lock().unwrap() = String::new();
    _ = app.run_on_main_thread(|| unsafe {
        let inst = GetModuleHandleW(None).unwrap_or_default();
        let class = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
            lpfnWndProc: Some(wndproc),
            hInstance: inst.into(),
            hbrBackground: CreateSolidBrush(windows::Win32::Foundation::COLORREF(0x141414)),
            lpszClassName: w!("TrackAnything.FpsOverlay"),
            ..Default::default()
        };
        RegisterClassExW(&class); // déjà enregistrée : sans effet
        if let Ok(h) = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            w!("TrackAnything.FpsOverlay"), w!(""), WS_POPUP, 0, 0, 0, 0, None, None, Some(inst.into()), None,
        ) {
            _ = SetLayeredWindowAttributes(h, windows::Win32::Foundation::COLORREF(0), 215, LWA_ALPHA);
            WINDOW.store(h.0 as isize, Ordering::SeqCst);
        }
    });
    std::thread::spawn(|| {
        while running() {
            std::thread::sleep(Duration::from_millis(100));
            update();
        }
    });
    true
}

pub fn stop(app: &AppHandle) {
    if !RUNNING.swap(false, Ordering::SeqCst) {
        return;
    }
    _ = std::fs::write(stop_file(&data_file()), ""); // L'assistant admin ne peut pas être tué d'ici : il lit ce signal.
    let h = WINDOW.swap(0, Ordering::SeqCst);
    _ = app.run_on_main_thread(move || unsafe {
        _ = DestroyWindow(HWND(h as _));
    });
}

fn update() {
    let w = HWND(WINDOW.load(Ordering::SeqCst) as _);
    if w.0.is_null() {
        return;
    }
    unsafe {
        let fg = GetForegroundWindow();
        let mut pid = 0u32;
        GetWindowThreadProcessId(fg, Some(&mut pid));
        let fps = if pid != std::process::id() { read_fps(pid) } else { None };
        let mut game = RECT::default();
        if fps.unwrap_or(0) == 0
            || DwmGetWindowAttribute(fg, DWMWA_EXTENDED_FRAME_BOUNDS, &mut game as *mut RECT as _, std::mem::size_of::<RECT>() as u32).is_err()
        {
            _ = ShowWindow(w, SW_HIDE);
            return;
        }
        let scale = GetDpiForWindow(fg) as f64 / 96.0;
        let (cw, ch, margin) = ((150.0 * scale) as i32, (48.0 * scale) as i32, (10.0 * scale) as i32);
        // Remis au premier plan à chaque passage : le jeu peut repasser devant en changeant de mode.
        _ = SetWindowPos(w, Some(HWND_TOPMOST), game.right - cw - margin, game.top + margin, cw, ch, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        let text = format!("{} FPS", fps.unwrap());
        let mut cur = TEXT.lock().unwrap();
        if *cur != text {
            *cur = text;
            _ = InvalidateRect(Some(w), None, true);
        }
    }
}

/// FPS du processus d'après le dernier relevé de l'assistant ; None si absent ou périmé.
fn read_fps(pid: u32) -> Option<u32> {
    let data = data_file();
    let fresh = std::fs::metadata(&data).and_then(|m| m.modified()).is_ok_and(|t| SystemTime::now().duration_since(t).unwrap_or_default() < Duration::from_secs(2));
    if !fresh {
        return None;
    }
    let mut last = LAST.lock().unwrap();
    // Fichier en cours de remplacement : on garde la dernière valeur au lieu de faire clignoter.
    if let Ok(text) = std::fs::read_to_string(&data) {
        *last = text.lines().filter_map(|l| l.split_once(' ')).find(|(p, _)| *p == pid.to_string()).and_then(|(_, f)| f.parse().ok());
    }
    *last
}

unsafe extern "system" fn wndproc(h: HWND, m: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    if m != WM_PAINT {
        return DefWindowProcW(h, m, wp, lp);
    }
    let mut ps = PAINTSTRUCT::default();
    let dc = BeginPaint(h, &mut ps);
    let mut r = RECT::default();
    _ = GetClientRect(h, &mut r);
    let bg = CreateSolidBrush(windows::Win32::Foundation::COLORREF(0x141414));
    FillRect(dc, &r, bg);
    _ = DeleteObject(bg.into());
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, windows::Win32::Foundation::COLORREF(0x7CFF5A)); // BGR : vert vif
    let font = CreateFontW(-((r.bottom as f64 * 0.6) as i32), 0, 0, 0, 700, 0, 0, 0, FONT_CHARSET(0), FONT_OUTPUT_PRECISION(0),
        FONT_CLIP_PRECISION(0), FONT_QUALITY(5), 0, w!("Segoe UI"));
    let old = SelectObject(dc, font.into());
    let mut text: Vec<u16> = TEXT.lock().unwrap().encode_utf16().collect();
    DrawTextW(dc, &mut text, &mut r, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
    SelectObject(dc, old);
    _ = DeleteObject(font.into());
    _ = EndPaint(h, &ps);
    LRESULT(0)
}

// ================= Côté assistant (admin, sans fenêtre) =================

// Heures des images de la dernière seconde, à part par source (true = noyau) :
// un jeu DirectX émet les deux, on garde le plus grand, sans additionner.
static FRAMES: LazyLock<Mutex<HashMap<(u32, bool), VecDeque<u128>>>> = LazyLock::new(Default::default);
static CLOCK: LazyLock<Instant> = LazyLock::new(Instant::now);
const SESSION: &str = "TrackAnything-FPS";

unsafe extern "system" fn on_event(r: *mut EVENT_RECORD) {
    let h = &(*r).EventHeader;
    let id = h.EventDescriptor.Id;
    let kernel = h.ProviderId == DXGKRNL && id == KERNEL_PRESENT;
    if kernel || (h.ProviderId == DXGI && id == DXGI_PRESENT) {
        FRAMES.lock().unwrap().entry((h.ProcessId, kernel)).or_default().push_back(CLOCK.elapsed().as_millis());
    }
}

/// EVENT_TRACE_PROPERTIES + place pour le nom de session (aligné sur 8).
fn props(buf: &mut [u64]) -> *mut EVENT_TRACE_PROPERTIES {
    buf.fill(0);
    let p = buf.as_mut_ptr() as *mut EVENT_TRACE_PROPERTIES;
    unsafe {
        (*p).Wnode.BufferSize = (buf.len() * 8) as u32;
        (*p).Wnode.Flags = WNODE_FLAG_TRACED_GUID;
        (*p).Wnode.ClientContext = 1;
        (*p).LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
        (*p).LoggerNameOffset = std::mem::size_of::<EVENT_TRACE_PROPERTIES>() as u32;
        (*p).FlushTimer = 1;
    }
    p
}

pub fn helper_main(args: &[String]) {
    let i = args.iter().position(|a| a == HELPER_FLAG).unwrap_or(0);
    let (Some(parent), Some(file)) = (args.get(i + 1).and_then(|p| p.parse::<u32>().ok()), args.get(i + 2).map(PathBuf::from)) else { return };
    let Ok(parent) = (unsafe { OpenProcess(PROCESS_SYNCHRONIZE, false, parent) }) else { return }; // l'app s'est fermée entre-temps
    let name = HSTRING::from(SESSION);
    let mut buf = vec![0u64; (std::mem::size_of::<EVENT_TRACE_PROPERTIES>() + 1024) / 8];
    let mut handle = CONTROLTRACE_HANDLE::default();
    unsafe {
        // Même nom : remplace une session restée ouverte.
        _ = ControlTraceW(CONTROLTRACE_HANDLE::default(), &name, props(&mut buf), EVENT_TRACE_CONTROL_STOP);
        if StartTraceW(&mut handle, &name, props(&mut buf)).is_err() {
            return;
        }
        _ = EnableTraceEx2(handle, &DXGI, EVENT_CONTROL_CODE_ENABLE_PROVIDER.0, TRACE_LEVEL_INFORMATION as u8, 0, 0, 0, None);
        _ = EnableTraceEx2(handle, &DXGKRNL, EVENT_CONTROL_CODE_ENABLE_PROVIDER.0, TRACE_LEVEL_VERBOSE as u8, KERNEL_PRESENT_KEYWORD, 0, 0, None);
        LazyLock::force(&CLOCK);

        let mut wname: Vec<u16> = SESSION.encode_utf16().chain([0]).collect();
        let mut log = EVENT_TRACE_LOGFILEW { LoggerName: PWSTR(wname.as_mut_ptr()), ..Default::default() };
        log.Anonymous1.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
        log.Anonymous2.EventRecordCallback = Some(on_event);
        let trace = OpenTraceW(&mut log);

        let parent_raw = parent.0 as isize;
        let file2 = file.clone();
        std::thread::spawn(move || {
            let parent = windows::Win32::Foundation::HANDLE(parent_raw as _);
            let name = HSTRING::from(SESSION);
            let mut fbuf = vec![0u64; (std::mem::size_of::<EVENT_TRACE_PROPERTIES>() + 1024) / 8];
            let (tmp, stop) = (PathBuf::from(format!("{}.tmp", file2.display())), stop_file(&file2));
            while WaitForSingleObject(parent, 0).0 != 0 && !stop.exists() {
                std::thread::sleep(Duration::from_millis(100));
                // Sinon ETW ne livre les événements qu'une fois par seconde, par paquets.
                _ = ControlTraceW(handle, PCWSTR::null(), props(&mut fbuf), EVENT_TRACE_CONTROL_FLUSH);
                let text = {
                    let mut f = FRAMES.lock().unwrap();
                    let old = CLOCK.elapsed().as_millis().saturating_sub(1000);
                    let mut best: HashMap<u32, usize> = HashMap::new();
                    for ((pid, _), times) in f.iter_mut() {
                        while times.front().is_some_and(|&t| t < old) {
                            times.pop_front();
                        }
                        if !times.is_empty() {
                            let b = best.entry(*pid).or_default();
                            *b = (*b).max(times.len());
                        }
                    }
                    best.iter().map(|(p, n)| format!("{p} {n}")).collect::<Vec<_>>().join("\n")
                };
                if std::fs::write(&tmp, text).is_ok() {
                    _ = std::fs::rename(&tmp, &file2);
                }
            }
            // Débloque ProcessTrace ci-dessous.
            _ = ControlTraceW(handle, &name, props(&mut fbuf), EVENT_TRACE_CONTROL_STOP);
        });
        _ = ProcessTrace(&[trace], None, None);
        _ = CloseTrace(trace);
    }
}
