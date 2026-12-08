// Page Écran (port de Display/*.cs) : modes, orientation, échelle, écran principal, HDR, DDC/CI, voile logiciel.
use serde_json::{json, Value};
use std::collections::HashMap;
use std::sync::Mutex;
use tauri::AppHandle;
use windows::core::{w, HSTRING, PCWSTR};
use windows::Win32::Devices::Display::*;
use windows::Win32::Foundation::{HWND, LPARAM, LUID, RECT, TRUE};
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::*;

// ---------- Énumération ----------

struct Info {
    gdi: String,
    name: String,
    primary: bool,
    monitor: HMONITOR,
    target: (LUID, u32),
    source: (LUID, u32),
}

fn monitors() -> HashMap<String, (HMONITOR, bool, RECT)> {
    unsafe extern "system" fn cb(m: HMONITOR, _: HDC, _: *mut RECT, l: LPARAM) -> windows::core::BOOL {
        let map = &mut *(l.0 as *mut HashMap<String, (HMONITOR, bool, RECT)>);
        let mut info = MONITORINFOEXW::default();
        info.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
        if GetMonitorInfoW(m, &mut info as *mut _ as *mut MONITORINFO).as_bool() {
            map.insert(wide(&info.szDevice).to_uppercase(), (m, info.monitorInfo.dwFlags & 1 != 0, info.monitorInfo.rcMonitor));
        }
        TRUE
    }
    let mut map = HashMap::new();
    unsafe { _ = EnumDisplayMonitors(None, None, Some(cb), LPARAM(&mut map as *mut _ as isize)) };
    map
}

fn wide(s: &[u16]) -> String {
    String::from_utf16_lossy(&s[..s.iter().position(|&c| c == 0).unwrap_or(s.len())])
}

fn header<T>(t: DISPLAYCONFIG_DEVICE_INFO_TYPE, (adapter, id): (LUID, u32)) -> DISPLAYCONFIG_DEVICE_INFO_HEADER {
    DISPLAYCONFIG_DEVICE_INFO_HEADER { r#type: t, size: std::mem::size_of::<T>() as u32, adapterId: adapter, id }
}

fn active_paths() -> Vec<DISPLAYCONFIG_PATH_INFO> {
    // La configuration peut changer entre les deux appels : on réessaie si le tampon est trop petit.
    for _ in 0..3 {
        let (mut np, mut nm) = (0u32, 0u32);
        if unsafe { GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut np, &mut nm) }.is_err() {
            return vec![];
        }
        let mut paths = vec![DISPLAYCONFIG_PATH_INFO::default(); np as usize];
        let mut modes = vec![DISPLAYCONFIG_MODE_INFO::default(); nm as usize];
        let r = unsafe { QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &mut np, paths.as_mut_ptr(), &mut nm, modes.as_mut_ptr(), None) };
        if r.is_ok() {
            paths.truncate(np as usize);
            return paths;
        }
        if r.0 != 122 {
            return vec![];
        }
    }
    vec![]
}

fn displays() -> Vec<Info> {
    let mons = monitors();
    let mut out: Vec<Info> = vec![];
    for p in active_paths() {
        let src = (p.sourceInfo.adapterId, p.sourceInfo.id);
        let tgt = (p.targetInfo.adapterId, p.targetInfo.id);
        let mut s = DISPLAYCONFIG_SOURCE_DEVICE_NAME {
            header: header::<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, src),
            ..Default::default()
        };
        if unsafe { DisplayConfigGetDeviceInfo(&mut s.header) } != 0 {
            continue;
        }
        let mut t = DISPLAYCONFIG_TARGET_DEVICE_NAME {
            header: header::<DISPLAYCONFIG_TARGET_DEVICE_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, tgt),
            ..Default::default()
        };
        let friendly = if unsafe { DisplayConfigGetDeviceInfo(&mut t.header) } == 0 { wide(&t.monitorFriendlyDeviceName) } else { String::new() };
        let gdi = wide(&s.viewGdiDeviceName);
        if out.iter().any(|d| d.gdi == gdi) {
            continue; // un écran cloné apparaît une fois
        }
        let (monitor, primary, _) = mons.get(&gdi.to_uppercase()).copied().unwrap_or_default();
        let name = if friendly.trim().is_empty() { format!("Écran {}", gdi.trim_start_matches(['\\', '.']).replace("DISPLAY", "")) } else { friendly };
        out.push(Info { gdi, name, primary, monitor, target: tgt, source: src });
    }
    // Écran principal d'abord, puis l'ordre de Windows.
    out.sort_by(|a, b| b.primary.cmp(&a.primary).then(a.gdi.cmp(&b.gdi)));
    out
}

fn find(gdi: &str) -> Result<Info, String> {
    displays().into_iter().find(|d| d.gdi.eq_ignore_ascii_case(gdi)).ok_or_else(|| "écran introuvable".into())
}

// ---------- Modes ----------

fn devmode() -> DEVMODEW {
    DEVMODEW { dmSize: std::mem::size_of::<DEVMODEW>() as u16, ..Default::default() }
}

fn current(gdi: &str) -> Option<DEVMODEW> {
    let mut m = devmode();
    unsafe { EnumDisplaySettingsW(&HSTRING::from(gdi), ENUM_CURRENT_SETTINGS, &mut m) }.as_bool().then_some(m)
}

fn modes(gdi: &str) -> Vec<(u32, u32, u32)> {
    let mut out = vec![];
    let name = HSTRING::from(gdi);
    let mut m = devmode();
    let mut i = 0;
    while unsafe { EnumDisplaySettingsW(&name, ENUM_DISPLAY_SETTINGS_MODE(i), &mut m) }.as_bool() {
        let k = (m.dmPelsWidth, m.dmPelsHeight, m.dmDisplayFrequency);
        if m.dmBitsPerPel == 32 && m.dmDisplayFrequency > 1 && !out.contains(&k) {
            out.push(k);
        }
        i += 1;
    }
    out
}

fn change(gdi: Option<&str>, m: Option<&DEVMODEW>, flags: CDS_TYPE) -> bool {
    let name = gdi.map(HSTRING::from);
    let p = name.as_ref().map_or(PCWSTR::null(), |n| PCWSTR(n.as_ptr()));
    let r = unsafe { ChangeDisplaySettingsExW(p, m.map(|m| m as *const _), None, flags, None) };
    r == DISP_CHANGE_SUCCESSFUL
}

pub fn set_mode(gdi: &str, w: u32, h: u32, hz: u32) -> bool {
    let Some(mut m) = current(gdi) else { return false };
    m.dmPelsWidth = w;
    m.dmPelsHeight = h;
    m.dmDisplayFrequency = hz;
    m.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
    change(Some(gdi), Some(&m), CDS_UPDATEREGISTRY)
}

fn orientation(m: &DEVMODEW) -> u32 {
    unsafe { m.Anonymous1.Anonymous2.dmDisplayOrientation.0 }
}

/// 0 paysage, 1 portrait, 2 paysage retourné, 3 portrait retourné (DMDO_*).
pub fn set_orientation(gdi: &str, o: u32) -> bool {
    let Some(mut m) = current(gdi) else { return false };
    // Passer de paysage à portrait (ou l'inverse) échange largeur et hauteur.
    if (orientation(&m) + o) % 2 == 1 {
        std::mem::swap(&mut m.dmPelsWidth, &mut m.dmPelsHeight);
    }
    m.Anonymous1.Anonymous2.dmDisplayOrientation = DEVMODE_DISPLAY_ORIENTATION(o);
    m.dmFields = DM_DISPLAYORIENTATION | DM_PELSWIDTH | DM_PELSHEIGHT;
    change(Some(gdi), Some(&m), CDS_UPDATEREGISTRY)
}

/// Fait de cet écran le principal : il passe en (0, 0) et les autres se décalent d'autant. Tout est appliqué d'un coup.
pub fn set_primary(gdi: &str) -> bool {
    let Some(t) = current(gdi) else { return false };
    let (dx, dy) = unsafe { (t.Anonymous1.Anonymous2.dmPosition.x, t.Anonymous1.Anonymous2.dmPosition.y) };
    for d in displays() {
        let Some(mut m) = current(&d.gdi) else { return false };
        unsafe {
            m.Anonymous1.Anonymous2.dmPosition.x -= dx;
            m.Anonymous1.Anonymous2.dmPosition.y -= dy;
        }
        m.dmFields = DM_POSITION;
        let mut flags = CDS_UPDATEREGISTRY | CDS_NORESET;
        if d.gdi.eq_ignore_ascii_case(gdi) {
            flags |= CDS_SET_PRIMARY;
        }
        if !change(Some(&d.gdi), Some(&m), flags) {
            return false;
        }
    }
    change(None, None, CDS_TYPE(0))
}

// ---------- Échelle (types non documentés -3 / -4, comme Paramètres) ----------

const STEPS: [u32; 12] = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

#[repr(C)]
#[derive(Default)]
struct DpiGet {
    header: DISPLAYCONFIG_DEVICE_INFO_HEADER,
    min: i32,
    cur: i32,
    max: i32,
}
#[repr(C)]
struct DpiSet {
    header: DISPLAYCONFIG_DEVICE_INFO_HEADER,
    rel: i32,
}

/// (crans proposés, actuel, recommandé) en %.
fn scale(d: &Info) -> Option<(Vec<u32>, u32, u32)> {
    let mut g = DpiGet { header: header::<DpiGet>(DISPLAYCONFIG_DEVICE_INFO_TYPE(-3), d.source), ..Default::default() };
    if unsafe { DisplayConfigGetDeviceInfo(&mut g.header) } != 0 {
        return None;
    }
    let rec = -g.min;
    let max = (STEPS.len() as i32 - 1).min(rec + g.max);
    if rec < 0 || rec > max {
        return None;
    }
    let cur = (rec + g.cur).clamp(0, max);
    Some((STEPS[..=max as usize].to_vec(), STEPS[cur as usize], STEPS[rec as usize]))
}

pub fn set_scale(gdi: &str, percent: u32) -> Result<bool, String> {
    let d = find(gdi)?;
    let (Some(step), Some((_, _, rec))) = (STEPS.iter().position(|&s| s == percent), scale(&d)) else { return Ok(false) };
    let rec_i = STEPS.iter().position(|&s| s == rec).unwrap_or(0);
    let s = DpiSet { header: header::<DpiSet>(DISPLAYCONFIG_DEVICE_INFO_TYPE(-4), d.source), rel: step as i32 - rec_i as i32 };
    Ok(unsafe { DisplayConfigSetDeviceInfo(&s.header) } == 0)
}

// ---------- HDR ----------

fn hdr(d: &Info) -> (bool, bool) {
    let mut i = DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO {
        header: header::<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, d.target),
        ..Default::default()
    };
    if unsafe { DisplayConfigGetDeviceInfo(&mut i.header) } != 0 {
        return (false, false);
    }
    let v = unsafe { i.Anonymous.value };
    (v & 1 != 0, v & 2 != 0)
}

pub fn set_hdr(gdi: &str, on: bool) -> Result<bool, String> {
    let d = find(gdi)?;
    let mut s = DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE {
        header: header::<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>(DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE, d.target),
        ..Default::default()
    };
    s.Anonymous.value = on as u32;
    Ok(unsafe { DisplayConfigSetDeviceInfo(&s.header) } == 0)
}

// ---------- Liste complète (relue chaque seconde par la page) ----------

pub fn list() -> Value {
    let soft = DIM.lock().unwrap().iter().map(|(k, v)| (k.clone(), v.1)).collect::<HashMap<_, _>>();
    json!(displays()
        .iter()
        .map(|d| {
            let cur = current(&d.gdi);
            let mut ms = modes(&d.gdi);
            // Un mode réglé ailleurs (panneau NVIDIA) peut être actif sans figurer dans la liste de Windows : on l'y ajoute.
            if let Some(c) = &cur {
                let k = (c.dmPelsWidth, c.dmPelsHeight, c.dmDisplayFrequency);
                if !ms.contains(&k) {
                    ms.push(k);
                }
            }
            let (hs, he) = hdr(d);
            json!({
                "gdi": d.gdi, "name": d.name, "primary": d.primary,
                "bounds": cur.as_ref().map(|m| unsafe { [m.Anonymous1.Anonymous2.dmPosition.x, m.Anonymous1.Anonymous2.dmPosition.y, m.dmPelsWidth as i32, m.dmPelsHeight as i32] }),
                "current": cur.as_ref().map(|m| [m.dmPelsWidth, m.dmPelsHeight, m.dmDisplayFrequency]),
                "orientation": cur.as_ref().map_or(0, orientation),
                "modes": ms,
                "scale": scale(d).map(|(s, c, r)| json!({ "steps": s, "current": c, "recommended": r })),
                "hdr": { "supported": hs, "enabled": he },
                "soft": (soft.get(&d.gdi.to_uppercase()).copied().unwrap_or(1.0) * 100.0).round(),
            })
        })
        .collect::<Vec<_>>())
}

// ---------- DDC/CI (bus lent : un échange à la fois, dernières valeurs seulement) ----------

struct Ddc {
    handle: isize,
    max: [u32; 2],
}
static DDC: Mutex<Option<HashMap<String, Ddc>>> = Mutex::new(None);
static BUS: Mutex<()> = Mutex::new(());
static PENDING: Mutex<Option<HashMap<(String, u8), u32>>> = Mutex::new(None);
const VCP: [u8; 2] = [0x10, 0x12]; // luminosité, contraste

fn open_ddc(d: &Info) -> Option<isize> {
    if d.monitor.is_invalid() {
        return None;
    }
    let mut n = 0u32;
    unsafe { GetNumberOfPhysicalMonitorsFromHMONITOR(d.monitor, &mut n) }.ok()?;
    if n == 0 {
        return None;
    }
    let mut ph = vec![PHYSICAL_MONITOR::default(); n as usize];
    unsafe { GetPhysicalMonitorsFromHMONITOR(d.monitor, &mut ph) }.ok()?;
    // Un HMONITOR peut regrouper plusieurs écrans clonés : on pilote le premier, on libère les autres.
    for p in &ph[1..] {
        unsafe { _ = DestroyPhysicalMonitor(p.hPhysicalMonitor) };
    }
    Some(ph[0].hPhysicalMonitor.0 as isize)
}

fn read_vcp(h: isize, code: u8) -> Option<(u32, u32)> {
    let _bus = BUS.lock().unwrap();
    // Certains écrans ratent le premier échange : un second essai suffit souvent.
    for _ in 0..2 {
        let (mut cur, mut max) = (0u32, 0u32);
        if unsafe { GetVCPFeatureAndVCPFeatureReply(windows::Win32::Foundation::HANDLE(h as _), code, None, &mut cur, Some(&mut max)) } != 0 && max > 0 {
            return Some((cur, max));
        }
    }
    None
}

/// Luminosité et contraste en % ; null si l'écran ne répond pas (DDC/CI désactivé ou non géré).
pub fn ddc_read(gdi: &str) -> Result<Value, String> {
    let d = find(gdi)?;
    let key = d.gdi.to_uppercase();
    let h = {
        let mut map = DDC.lock().unwrap();
        let map = map.get_or_insert_with(HashMap::new);
        match map.get(&key) {
            Some(x) => Some(x.handle),
            None => open_ddc(&d).inspect(|&h| _ = map.insert(key.clone(), Ddc { handle: h, max: [100, 100] })),
        }
    };
    let Some(h) = h else { return Ok(Value::Null) };
    let Some(b) = read_vcp(h, VCP[0]) else { return Ok(Value::Null) };
    let c = read_vcp(h, VCP[1]);
    if let Some(x) = DDC.lock().unwrap().as_mut().and_then(|m| m.get_mut(&key)) {
        x.max = [b.1, c.map_or(100, |c| c.1)];
    }
    let pct = |(v, m): (u32, u32)| (100.0 * v as f64 / m as f64).round();
    Ok(json!({ "brightness": pct(b), "contrast": c.map(pct) }))
}

/// Demande une valeur (0–100) ; les demandes rapprochées sont fusionnées, un fil de fond les envoie.
pub fn ddc_write(gdi: &str, which: usize, percent: f64) {
    let key = gdi.to_uppercase();
    let start = {
        let mut p = PENDING.lock().unwrap();
        let p = p.get_or_insert_with(HashMap::new);
        let idle = p.is_empty();
        p.insert((key, VCP[which.min(1)]), percent.clamp(0.0, 100.0).round() as u32);
        idle
    };
    if !start {
        return;
    }
    std::thread::spawn(|| loop {
        let next = {
            let mut p = PENDING.lock().unwrap();
            let p = p.get_or_insert_with(HashMap::new);
            let k = p.keys().next().cloned();
            k.map(|k| (k.clone(), p.remove(&k).unwrap()))
        };
        let Some(((key, code), pct)) = next else { return };
        let target = DDC.lock().unwrap().as_ref().and_then(|m| m.get(&key)).map(|d| (d.handle, d.max[(code == VCP[1]) as usize]));
        if let Some((h, max)) = target {
            let _bus = BUS.lock().unwrap();
            unsafe { SetVCPFeature(windows::Win32::Foundation::HANDLE(h as _), code, (pct as f64 * max as f64 / 100.0).round() as u32) };
        }
    });
}

// ---------- Voile logiciel (repli sans DDC/CI) ----------
// Fenêtre noire semi-transparente au-dessus de tout, qui laisse passer la souris. Vit avec l'app.

static DIM: std::sync::LazyLock<Mutex<HashMap<String, (isize, f64)>>> = std::sync::LazyLock::new(Default::default);

pub fn set_soft(app: &AppHandle, gdi: &str, percent: f64) {
    let gdi = gdi.to_uppercase();
    let level = (percent / 100.0).clamp(0.10, 1.0); // jamais d'écran complètement noir
    // Les fenêtres vivent sur le fil de l'interface (sa boucle de messages).
    _ = app.run_on_main_thread(move || unsafe {
        let mut dim = DIM.lock().unwrap();
        let old = dim.get(&gdi).map(|x| HWND(x.0 as _));
        if level >= 0.995 {
            if let Some(w) = old {
                _ = DestroyWindow(w);
            }
            dim.remove(&gdi);
            return;
        }
        let Some((_, _, r)) = monitors().get(&gdi).copied() else { return };
        let (x, y, cw, ch) = (r.left, r.top, r.right - r.left, r.bottom - r.top);
        let win = match old {
            Some(w) => {
                // L'écran a pu changer de résolution ou de place : on recale le voile.
                _ = SetWindowPos(w, Some(HWND_TOPMOST), x, y, cw, ch, SWP_NOACTIVATE);
                w
            }
            None => {
                let inst = GetModuleHandleW(None).unwrap_or_default();
                let class = WNDCLASSEXW {
                    cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
                    lpfnWndProc: Some(wndproc),
                    hInstance: inst.into(),
                    hbrBackground: HBRUSH(GetStockObject(BLACK_BRUSH).0),
                    lpszClassName: w!("TrackAnything.ScreenDimmer"),
                    ..Default::default()
                };
                RegisterClassExW(&class); // déjà enregistrée : sans effet
                let Ok(w) = CreateWindowExW(
                    WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                    w!("TrackAnything.ScreenDimmer"), w!(""), WS_POPUP, x, y, cw, ch, None, None, Some(inst.into()), None,
                ) else {
                    return;
                };
                _ = ShowWindow(w, SW_SHOWNOACTIVATE);
                w
            }
        };
        _ = SetLayeredWindowAttributes(win, windows::Win32::Foundation::COLORREF(0), ((1.0 - level) * 255.0).round() as u8, LWA_ALPHA);
        dim.insert(gdi, (win.0 as isize, level));
    });
}

// Réglages qui font tout bouger : on recale les voiles après coup.
pub fn reapply_soft(app: &AppHandle) {
    let all: Vec<(String, f64)> = DIM.lock().unwrap().iter().map(|(k, v)| (k.clone(), v.1)).collect();
    for (g, l) in all {
        set_soft(app, &g, l * 100.0);
    }
}

unsafe extern "system" fn wndproc(h: HWND, m: u32, w: windows::Win32::Foundation::WPARAM, l: LPARAM) -> windows::Win32::Foundation::LRESULT {
    DefWindowProcW(h, m, w, l)
}
