// Page Applications (port de Apps/ProcessScanner.cs, StartupService.cs, IconLoader.cs).
use crate::reg::{self, Data, HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use std::ffi::c_void;
use std::path::Path;
use std::sync::{LazyLock, Mutex};
use windows::core::{BOOL, GUID, HSTRING, PWSTR};
use windows::Win32::Foundation::{CloseHandle, E_ACCESSDENIED, FILETIME, HANDLE, HWND, LPARAM, SIZE, WPARAM};
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED};
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::Storage::FileSystem::{GetFileVersionInfoSizeW, GetFileVersionInfoW, VerQueryValueW};
use windows::Win32::System::Com::{CoInitializeEx, CoTaskMemFree, COINIT_APARTMENTTHREADED};
use windows::Win32::System::Environment::ExpandEnvironmentStringsW;
use windows::Win32::System::Threading::*;
use windows::Win32::UI::Shell::{IShellItemImageFactory, SHCreateItemFromParsingName, SHGetKnownFolderPath, KNOWN_FOLDER_FLAG, SIIGBF_ICONONLY};
use windows::Win32::UI::WindowsAndMessaging::*;

#[link(name = "ntdll")]
unsafe extern "system" {
    fn NtQuerySystemInformation(class: u32, buf: *mut c_void, len: u32, ret: *mut u32) -> i32;
}

// ================= Processus =================

struct Sys {
    pid: u32,
    parent: u32,
    session: u32,
    create: i64,
    private: i64,
}

/// Une seule lecture système : parent, session, date de création, mémoire privée (celle du Gestionnaire des tâches).
fn system_processes() -> Vec<Sys> {
    let mut size = 1usize << 20;
    loop {
        let mut buf = vec![0u64; size / 8];
        let mut needed = 0u32;
        let status = unsafe { NtQuerySystemInformation(5, buf.as_mut_ptr().cast(), (buf.len() * 8) as u32, &mut needed) };
        if status == 0xC000_0004u32 as i32 {
            size = (size * 2).max(needed as usize + (64 << 10));
            continue;
        }
        if status != 0 {
            return vec![];
        }
        // SYSTEM_PROCESS_INFORMATION (64 bits) : décalages fixes, documentés dans winternl/ntexapi.
        let bytes = unsafe { std::slice::from_raw_parts(buf.as_ptr() as *const u8, buf.len() * 8) };
        let (i64at, u32at) = (|o: usize| i64::from_le_bytes(bytes[o..o + 8].try_into().unwrap()), |o: usize| u32::from_le_bytes(bytes[o..o + 4].try_into().unwrap()));
        let (mut out, mut off) = (Vec::with_capacity(512), 0usize);
        loop {
            out.push(Sys { private: i64at(off + 8), create: i64at(off + 32), pid: i64at(off + 80) as u32, parent: i64at(off + 88) as u32, session: u32at(off + 100) });
            let next = u32at(off) as usize;
            if next == 0 {
                return out;
            }
            off += next;
        }
    }
}

fn open(pid: u32, access: PROCESS_ACCESS_RIGHTS) -> windows::core::Result<HANDLE> {
    unsafe { OpenProcess(access, false, pid) }
}

fn create_time(h: HANDLE) -> i64 {
    let (mut c, mut e, mut k, mut u) = (FILETIME::default(), FILETIME::default(), FILETIME::default(), FILETIME::default());
    if unsafe { GetProcessTimes(h, &mut c, &mut e, &mut k, &mut u) }.is_err() {
        return -1;
    }
    ((c.dwHighDateTime as i64) << 32) | c.dwLowDateTime as i64
}

pub fn query_path(pid: u32) -> Option<String> {
    let h = open(pid, PROCESS_QUERY_LIMITED_INFORMATION).ok()?;
    let mut buf = [0u16; 1024];
    let mut len = buf.len() as u32;
    let r = unsafe { QueryFullProcessImageNameW(h, PROCESS_NAME_WIN32, PWSTR(buf.as_mut_ptr()), &mut len) };
    unsafe { _ = CloseHandle(h) };
    r.ok().map(|_| String::from_utf16_lossy(&buf[..len as usize]))
}

/// Description du fichier (FileDescription, sinon ProductName, sinon nom du fichier) et éditeur.
fn version_info(exe: &str) -> (Option<String>, Option<String>, Option<String>) {
    let path = HSTRING::from(exe);
    unsafe {
        let size = GetFileVersionInfoSizeW(&path, None);
        if size == 0 {
            return (None, None, None);
        }
        let mut data = vec![0u8; size as usize];
        if GetFileVersionInfoW(&path, None, size, data.as_mut_ptr().cast()).is_err() {
            return (None, None, None);
        }
        let query = |sub: &str| -> Option<(*const u8, u32)> {
            let (mut p, mut len) = (std::ptr::null_mut(), 0u32);
            VerQueryValueW(data.as_ptr().cast(), &HSTRING::from(sub), &mut p, &mut len).as_bool().then_some((p as *const u8, len))
        };
        let lang = query(r"\VarFileInfo\Translation").filter(|(_, l)| *l >= 4).map(|(p, _)| {
            let w = std::slice::from_raw_parts(p as *const u16, 2);
            format!("{:04x}{:04x}", w[0], w[1])
        });
        let get = |field: &str| -> Option<String> {
            [lang.clone().unwrap_or_default(), "040904b0".into(), "040904e4".into(), "040c04b0".into()].iter().find_map(|l| {
                let (p, len) = query(&format!(r"\StringFileInfo\{l}\{field}"))?;
                let w = std::slice::from_raw_parts(p as *const u16, len as usize);
                // Certains fichiers ont des octets parasites après le zéro final.
                let s = String::from_utf16_lossy(&w[..w.iter().position(|&c| c == 0).unwrap_or(w.len())]);
                Some(s.trim_end_matches('\0').trim().to_string()).filter(|s| !s.is_empty())
            })
        };
        (get("FileDescription"), get("ProductName"), get("CompanyName"))
    }
}

static NAMES: LazyLock<Mutex<HashMap<String, String>>> = LazyLock::new(Default::default);

pub fn display_name(exe: &str) -> String {
    if let Some(n) = NAMES.lock().unwrap().get(&exe.to_lowercase()) {
        return n.clone();
    }
    let (d, p, _) = version_info(exe);
    let stem = Path::new(exe).file_stem().map(|s| s.to_string_lossy().into_owned()).unwrap_or_default();
    let name = d.or(p).unwrap_or(stem);
    NAMES.lock().unwrap().insert(exe.to_lowercase(), name.clone());
    name
}

/// Fenêtres « de la barre des tâches » : visibles, sans propriétaire, pas des palettes, pas masquées, avec un titre.
/// Les apps du Store tournent dans ApplicationFrameHost : la fenêtre est attribuée au processus de l'app.
fn visible_windows() -> Vec<(HWND, u32)> {
    unsafe extern "system" fn each(h: HWND, l: LPARAM) -> BOOL {
        let list = &mut *(l.0 as *mut Vec<(HWND, u32)>);
        if !IsWindowVisible(h).as_bool() || GetWindow(h, GW_OWNER).is_ok_and(|o| !o.0.is_null()) || GetWindowTextLengthW(h) == 0 {
            return true.into();
        }
        if GetWindowLongPtrW(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW.0 as isize != 0 {
            return true.into();
        }
        let mut cloaked = 0i32;
        if DwmGetWindowAttribute(h, DWMWA_CLOAKED, &mut cloaked as *mut i32 as _, 4).is_ok() && cloaked != 0 {
            return true.into();
        }
        let mut pid = 0u32;
        GetWindowThreadProcessId(h, Some(&mut pid));
        let mut class = [0u16; 64];
        let n = GetClassNameW(h, &mut class) as usize;
        let mut app = (pid, pid);
        if String::from_utf16_lossy(&class[..n]) == "ApplicationFrameWindow" {
            // La vraie app est une fenêtre enfant d'un autre processus. WM_CLOSE reste envoyé au cadre.
            unsafe extern "system" fn child(c: HWND, l: LPARAM) -> BOOL {
                let app = &mut *(l.0 as *mut (u32, u32));
                let mut p = 0u32;
                GetWindowThreadProcessId(c, Some(&mut p));
                if p == app.0 {
                    return true.into();
                }
                app.1 = p;
                false.into()
            }
            _ = EnumChildWindows(Some(h), Some(child), LPARAM(&mut app as *mut _ as isize));
        }
        list.push((h, app.1));
        true.into()
    }
    let mut list: Vec<(HWND, u32)> = vec![];
    unsafe { _ = EnumWindows(Some(each), LPARAM(&mut list as *mut _ as isize)) };
    list
}

/// Exécutables qui ont déjà mis une icône dans la zone de notification (HKCU\Control Panel\NotifyIconSettings).
fn tray_executables() -> HashSet<String> {
    const ROOT: &str = r"Control Panel\NotifyIconSettings";
    let mut set = HashSet::new();
    for name in reg::subkeys(HKEY_CURRENT_USER, ROOT) {
        let Some(raw) = reg::read(HKEY_CURRENT_USER, &format!(r"{ROOT}\{name}"), "ExecutablePath") else { continue };
        let path = resolve_known_folder(&raw).to_lowercase();
        if let Some(f) = Path::new(&path).file_name() {
            set.insert(f.to_string_lossy().into_owned());
        }
        set.insert(path);
    }
    set
}

// « {6D809377-…}\Everything\Everything.exe » : un dossier connu (Program Files…) suivi du reste.
fn resolve_known_folder(raw: &str) -> String {
    let Some(end) = raw.starts_with('{').then(|| raw.find('}')).flatten() else { return raw.into() };
    let Ok(id) = GUID::try_from(&raw[1..end]) else { return raw.into() };
    unsafe {
        let Ok(p) = SHGetKnownFolderPath(&id, KNOWN_FOLDER_FLAG(0), None) else { return raw.into() };
        let s = p.to_string().unwrap_or_default();
        CoTaskMemFree(Some(p.0 as _));
        s + &raw[end + 1..]
    }
}

// Chemin complet par (PID, date de création) : évite de rouvrir chaque processus toutes les 3 s.
static PATHS: LazyLock<Mutex<HashMap<(u32, i64), Option<String>>>> = LazyLock::new(Default::default);

pub fn scan() -> Value {
    let mut cache = PATHS.lock().unwrap(); // un balayage à la fois
    let me = std::process::id();
    let all = system_processes();
    let Some(session) = all.iter().find(|p| p.pid == me).map(|p| p.session) else { return json!([]) };
    let by_pid: HashMap<u32, &Sys> = all.iter().map(|p| (p.pid, p)).collect();
    let windir = std::env::var("WINDIR").unwrap_or(r"C:\Windows".into()).trim_end_matches('\\').to_lowercase() + "\\";

    // Seuls les programmes de l'utilisateur : même session, exécutable hors du dossier Windows.
    let mut live = HashSet::new();
    let mut cands: HashMap<u32, (&Sys, String)> = HashMap::new();
    for p in &all {
        if p.session != session || p.pid == me || p.pid <= 4 {
            continue;
        }
        live.insert((p.pid, p.create));
        let path = cache.entry((p.pid, p.create)).or_insert_with(|| query_path(p.pid)).clone();
        if let Some(path) = path.filter(|x| !x.to_lowercase().starts_with(&windir)) {
            cands.insert(p.pid, (p, path));
        }
    }
    cache.retain(|k, _| live.contains(k));
    let windowed: HashSet<u32> = visible_windows().into_iter().map(|w| w.1).collect();

    // Nos propres processus enfants (speedtest, désabonnement Steam…) ne sont pas listés.
    let from_self = |p: &Sys| {
        let mut parent = p.parent;
        for _ in 0..32 {
            if parent <= 4 {
                return false;
            }
            if parent == me {
                return true;
            }
            match by_pid.get(&parent) {
                Some(i) if i.create <= p.create => parent = i.parent,
                _ => return false,
            }
        }
        false
    };
    // Un processus sans fenêtre rejoint son parent (steamwebhelper → Steam) ; avec fenêtre, il garde sa ligne.
    let root_of = |mut pid: u32| {
        for _ in 0..32 {
            let (p, _) = cands[&pid];
            match cands.get(&p.parent) {
                Some((par, _)) if !windowed.contains(&pid) && par.create <= p.create && par.pid != pid => pid = par.pid,
                _ => break,
            }
        }
        pid
    };
    let tray = tray_executables();
    let mut groups: HashMap<String, (String, Vec<&Sys>, Vec<String>)> = HashMap::new();
    for (pid, (p, path)) in &cands {
        if from_self(p) {
            continue;
        }
        let root = cands[&root_of(*pid)].1.clone();
        let g = groups.entry(root.to_lowercase()).or_insert_with(|| (root, vec![], vec![]));
        g.1.push(p);
        g.2.push(path.to_lowercase());
    }
    let apps: Vec<Value> = groups.into_iter().map(|(key, (exe, procs, paths))| {
        let kind = if procs.iter().any(|p| windowed.contains(&p.pid)) {
            "window"
        } else if paths.iter().any(|p| tray.contains(p) || Path::new(p).file_name().is_some_and(|f| tray.contains(&*f.to_string_lossy()))) {
            "tray"
        } else {
            "background"
        };
        json!({
            "key": key, "exe": exe, "name": display_name(&exe), "kind": kind,
            // Date de création en texte : trop grande pour un nombre JS exact.
            "procs": procs.iter().map(|p| json!([p.pid, p.create.to_string()])).collect::<Vec<_>>(),
            "bytes": procs.iter().map(|p| p.private).sum::<i64>(),
        })
    }).collect();
    json!(apps)
}

/// [[pid, "date"]] venus de la page.
pub fn procs(v: Option<&Value>) -> Vec<(u32, i64)> {
    v.and_then(Value::as_array).into_iter().flatten()
        .filter_map(|p| Some((p.get(0)?.as_u64()? as u32, p.get(1)?.as_str()?.parse().ok()?))).collect()
}

/// Demande poliment : WM_CLOSE à chaque fenêtre visible (comme cliquer sur la croix).
pub fn request_close(list: &[(u32, i64)]) -> usize {
    let pids: HashSet<u32> = list.iter().map(|p| p.0).collect();
    visible_windows().into_iter().filter(|(h, pid)| pids.contains(pid) && unsafe { PostMessageW(Some(*h), WM_CLOSE, WPARAM(0), LPARAM(0)) }.is_ok()).count()
}

/// Termine les processus (Fin de tâche). Renvoie ceux refusés faute de droits.
pub fn terminate(list: &[(u32, i64)]) -> Vec<(u32, i64)> {
    let mut denied = vec![];
    for &(pid, create) in list {
        match open(pid, PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION) {
            Err(e) => {
                if e.code() == E_ACCESSDENIED && alive((pid, create)) {
                    denied.push((pid, create));
                }
            }
            Ok(h) => unsafe {
                if create_time(h) == create {
                    if let Err(e) = TerminateProcess(h, 1) {
                        if e.code() == E_ACCESSDENIED {
                            denied.push((pid, create));
                        }
                    }
                }
                _ = CloseHandle(h);
            },
        }
    }
    denied
}

pub fn alive((pid, create): (u32, i64)) -> bool {
    match open(pid, PROCESS_QUERY_LIMITED_INFORMATION) {
        Err(e) => e.code() == E_ACCESSDENIED, // existe mais protégé
        Ok(h) => unsafe {
            let mut code = 0u32;
            let r = create_time(h) == create && GetExitCodeProcess(h, &mut code).is_ok() && code == 259; // STILL_ACTIVE
            _ = CloseHandle(h);
            r
        },
    }
}

/// Processus lancés en administrateur : taskkill élevé (Windows affiche l'invite UAC).
pub fn terminate_elevated(list: &[(u32, i64)]) -> bool {
    let args: Vec<String> = list.iter().map(|p| format!("/PID {}", p.0)).collect();
    crate::optimize::elevate("taskkill.exe", &format!("/F {}", args.join(" ")), true).unwrap_or(false)
}

// ================= Icônes =================

/// Icône 64 px d'un fichier (exe, raccourci) ou logo PNG de paquet, en data URL.
pub fn icon(path: &str) -> Option<String> {
    if path.to_lowercase().ends_with(".png") {
        return Some(format!("data:image/png;base64,{}", base64(&std::fs::read(path).ok()?)));
    }
    unsafe {
        _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let f: IShellItemImageFactory = SHCreateItemFromParsingName(&HSTRING::from(path), None).ok()?;
        let hbm = f.GetImage(SIZE { cx: 64, cy: 64 }, SIIGBF_ICONONLY).ok()?;
        let mut bm = BITMAP::default();
        GetObjectW(hbm.into(), std::mem::size_of::<BITMAP>() as i32, Some(&mut bm as *mut _ as _));
        let (w, h) = (bm.bmWidth, bm.bmHeight);
        let mut info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER { biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32, biWidth: w, biHeight: -h, biPlanes: 1, biBitCount: 32, ..Default::default() },
            ..Default::default()
        };
        let mut px = vec![0u8; (w * h * 4) as usize];
        let dc = GetDC(None);
        let lines = GetDIBits(dc, hbm, 0, h as u32, Some(px.as_mut_ptr().cast()), &mut info, DIB_RGB_COLORS);
        ReleaseDC(None, dc);
        _ = DeleteObject(hbm.into());
        if lines == 0 || w <= 0 || h <= 0 {
            return None;
        }
        // BGRA prémultiplié → RGBA.
        for p in px.chunks_mut(4) {
            let a = p[3] as u32;
            let un = |c: u8| if a == 0 { 0 } else { ((c as u32 * 255 + a / 2) / a).min(255) as u8 };
            let (b, g, r) = (un(p[0]), un(p[1]), un(p[2]));
            p[0] = r;
            p[1] = g;
            p[2] = b;
        }
        Some(format!("data:image/png;base64,{}", base64(&png(w as u32, h as u32, &px))))
    }
}

/// PNG RGBA sans compression (blocs « stored ») : quelques Ko, aucune dépendance.
fn png(w: u32, h: u32, rgba: &[u8]) -> Vec<u8> {
    let crc_table: Vec<u32> = (0..256u32).map(|n| (0..8).fold(n, |c, _| if c & 1 != 0 { 0xEDB8_8320 ^ (c >> 1) } else { c >> 1 })).collect();
    let crc = |d: &[u8]| !d.iter().fold(!0u32, |c, &b| crc_table[((c ^ b as u32) & 0xFF) as usize] ^ (c >> 8));
    let chunk = |out: &mut Vec<u8>, kind: &[u8], data: &[u8]| {
        out.extend((data.len() as u32).to_be_bytes());
        let body: Vec<u8> = kind.iter().chain(data).copied().collect();
        out.extend(&body);
        out.extend(crc(&body).to_be_bytes());
    };
    let mut raw = Vec::with_capacity(rgba.len() + h as usize);
    for row in rgba.chunks(w as usize * 4) {
        raw.push(0); // filtre « aucun »
        raw.extend(row);
    }
    let mut z = vec![0x78, 0x01];
    let blocks: Vec<&[u8]> = raw.chunks(65535).collect();
    for (i, b) in blocks.iter().enumerate() {
        z.push((i == blocks.len() - 1) as u8);
        z.extend((b.len() as u16).to_le_bytes());
        z.extend((!(b.len() as u16)).to_le_bytes());
        z.extend(*b);
    }
    let (a, b) = raw.iter().fold((1u32, 0u32), |(a, b), &x| ((a + x as u32) % 65521, (b + (a + x as u32) % 65521) % 65521));
    z.extend(((b << 16) | a).to_be_bytes());
    let mut out = vec![0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A];
    let mut ihdr = w.to_be_bytes().to_vec();
    ihdr.extend(h.to_be_bytes());
    ihdr.extend([8, 6, 0, 0, 0]);
    chunk(&mut out, b"IHDR", &ihdr);
    chunk(&mut out, b"IDAT", &z);
    chunk(&mut out, b"IEND", &[]);
    out
}

fn base64(d: &[u8]) -> String {
    const T: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut s = String::with_capacity(d.len().div_ceil(3) * 4);
    for c in d.chunks(3) {
        let n = (c[0] as u32) << 16 | (*c.get(1).unwrap_or(&0) as u32) << 8 | *c.get(2).unwrap_or(&0) as u32;
        for i in 0..4 {
            s.push(if i <= c.len() { T[(n >> (18 - 6 * i) & 63) as usize] as char } else { '=' });
        }
    }
    s
}

// ================= Démarrage =================
// Comme le Gestionnaire des tâches, on ne supprime rien : l'état est écrit dans Explorer\StartupApproved
// (un octet impair = désactivé), l'entrée Run reste en place. HKLM passe par reg.exe en administrateur.

const RUN: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
const RUN32: &str = r"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
const APPROVED: &str = r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
const PACKAGES: &str = r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

struct Entry {
    id: String,
    name: String,
    publisher: String,
    source: &'static str,
    exe: Option<String>,
    icon: Option<String>,
    enabled: bool,
    missing: bool,
    locked: bool,
    approved: String,
    value: String,
}

impl Entry {
    fn admin(&self) -> bool {
        matches!(self.source, "MachineRegistry" | "MachineFolder")
    }
}

fn expand(s: &str) -> String {
    let src = HSTRING::from(s);
    let mut buf = vec![0u16; 4096];
    let n = unsafe { ExpandEnvironmentStringsW(&src, Some(&mut buf)) } as usize;
    if n == 0 || n > buf.len() { s.into() } else { String::from_utf16_lossy(&buf[..n - 1]) }
}

/// Exécutable d'une ligne de commande, avec ou sans guillemets (« C:\Riot Games\…\x.exe --arg »).
fn exe_from_command(command: &str) -> Option<String> {
    let text = expand(command.trim());
    if let Some(rest) = text.strip_prefix('"') {
        return rest.find('"').filter(|&e| e > 0).map(|e| rest[..e].to_string());
    }
    // Sans guillemets : le plus long préfixe qui désigne un fichier existant.
    let parts: Vec<&str> = text.split(' ').collect();
    for n in (1..=parts.len()).rev() {
        let c = parts[..n].join(" ");
        if Path::new(&c).is_file() {
            return Some(c);
        }
        if Path::new(&format!("{c}.exe")).is_file() {
            return Some(format!("{c}.exe"));
        }
    }
    parts[0].contains('\\').then(|| parts[0].to_string())
}

// 12 octets : un DWORD d'état (bit 0 à 1 = désactivé) puis la date de désactivation (FILETIME).
fn is_approved(root: HKEY, key: &str, name: &str) -> bool {
    reg::binary(root, key, name).filter(|d| !d.is_empty()).is_none_or(|d| d[0] & 1 == 0)
}

fn approved_value(current: Option<Vec<u8>>, enabled: bool) -> [u8; 12] {
    let mut d = [0u8; 12];
    // On garde la « famille » de valeur déjà présente (00/01, 02/03, 06/07) et on bascule seulement le bit 0.
    let flag = current.and_then(|c| c.first().copied()).unwrap_or(2);
    d[0] = if enabled { flag & !1 } else { flag | 1 };
    if !enabled {
        let since = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default();
        let ft = since.as_nanos() as u64 / 100 + 116_444_736_000_000_000;
        d[4..].copy_from_slice(&ft.to_le_bytes());
    }
    d
}

fn describe(exe: &str) -> (String, String) {
    (display_name(exe), version_info(exe).2.unwrap_or_default())
}

fn add_run(list: &mut Vec<Entry>, root: HKEY, key: &str, approved: &str, source: &'static str) {
    let approved = format!("{APPROVED}{approved}");
    for value in reg::value_names(root, key) {
        let Some(cmd) = reg::read(root, key, &value).filter(|c| !c.trim().is_empty()) else { continue };
        let exe = exe_from_command(&cmd);
        let missing = exe.as_deref().is_none_or(|e| !Path::new(e).is_file());
        let (name, publisher) = if missing { (value.clone(), String::new()) } else { describe(exe.as_deref().unwrap()) };
        list.push(Entry {
            id: format!("{source}|{key}|{value}"), name, publisher, source,
            exe: exe.clone().filter(|_| !missing), icon: exe.filter(|_| !missing),
            enabled: is_approved(root, &approved, &value), missing, locked: false, approved: approved.clone(), value,
        });
    }
}

fn add_folder(list: &mut Vec<Entry>, folder: &Path, root: HKEY, source: &'static str) {
    use std::os::windows::fs::MetadataExt;
    let approved = format!("{APPROVED}StartupFolder");
    for f in std::fs::read_dir(folder).into_iter().flatten().flatten() {
        let (path, file) = (f.path(), f.file_name().to_string_lossy().into_owned());
        if file.eq_ignore_ascii_case("desktop.ini") || f.metadata().is_ok_and(|m| m.file_attributes() & 2 != 0) || !path.is_file() {
            continue;
        }
        let p = path.to_string_lossy().into_owned();
        let is_exe = file.to_lowercase().ends_with(".exe");
        let (name, publisher) = if is_exe { describe(&p) } else { (path.file_stem().unwrap_or_default().to_string_lossy().into_owned(), String::new()) };
        list.push(Entry {
            id: format!("{source}|{p}"), name, publisher, source, exe: is_exe.then(|| p.clone()), icon: Some(p),
            enabled: is_approved(root, &approved, &file), missing: false, locked: false, approved: approved.clone(), value: file,
        });
    }
}

// Le manifeste dit « StoreLogo.png » ; sur disque, c'est souvent « StoreLogo.scale-200.png ».
fn resolve_logo(path: &Path) -> Option<String> {
    if path.is_file() {
        return Some(path.to_string_lossy().into_owned());
    }
    let (dir, stem, ext) = (path.parent()?, path.file_stem()?.to_string_lossy().to_lowercase(), path.extension()?.to_string_lossy().to_lowercase());
    let rank = |f: &str| if f.contains("scale-200") { 3 } else if f.contains("scale-150") { 2 } else if f.contains("scale-100") { 1 } else { 0 };
    std::fs::read_dir(dir).ok()?.flatten().map(|f| f.path().to_string_lossy().into_owned())
        .filter(|f| { let n = Path::new(f).file_name().unwrap().to_string_lossy().to_lowercase(); n.starts_with(&format!("{stem}.")) && n.ends_with(&format!(".{ext}")) })
        .max_by_key(|f| rank(f))
}

fn add_packages(list: &mut Vec<Entry>) {
    use windows::Management::Deployment::PackageManager;
    let Ok(manager) = PackageManager::new() else { return };
    for family in reg::subkeys(HKEY_CURRENT_USER, PACKAGES) {
        for task in reg::subkeys(HKEY_CURRENT_USER, &format!(r"{PACKAGES}\{family}")) {
            let key = format!(r"{PACKAGES}\{family}\{task}");
            let Some(state) = reg::read(HKEY_CURRENT_USER, &key, "State").and_then(|s| s.parse::<u32>().ok()) else { continue };
            // Paquet désinstallé : sa tâche ne se lance plus.
            let Some(pkg) = manager.FindPackagesByUserSecurityIdPackageFamilyName(&HSTRING::new(), &HSTRING::from(&family)).ok()
                .and_then(|it| it.First().ok()).and_then(|it| it.Current().ok()) else { continue };
            let short = family.split('_').next().unwrap_or(&family).to_string();
            let name = pkg.DisplayName().map(|s| s.to_string()).ok().filter(|s| !s.trim().is_empty()).unwrap_or(short);
            let publisher = pkg.PublisherDisplayName().map(|s| s.to_string()).unwrap_or_default();
            // RawUri : déjà un chemin local, ou une adresse file:///.
            let logo = pkg.Logo().ok().and_then(|u| u.RawUri().ok()).map(|u| u.to_string())
                .map(|u| url::Url::parse(&u).ok().filter(|x| x.scheme() == "file").and_then(|x| x.to_file_path().ok()).unwrap_or_else(|| u.into()))
                .and_then(|p| resolve_logo(&p));
            list.push(Entry {
                id: format!("package|{family}|{task}"), name, publisher, source: "Package", exe: None, icon: logo,
                enabled: matches!(state, 2 | 4), missing: false, locked: matches!(state, 3 | 4), // imposé par une stratégie
                approved: key, value: "State".into(),
            });
        }
    }
}

fn load() -> Vec<Entry> {
    let mut l = vec![];
    add_run(&mut l, HKEY_CURRENT_USER, RUN, "Run", "UserRegistry");
    add_run(&mut l, HKEY_LOCAL_MACHINE, RUN, "Run", "MachineRegistry");
    add_run(&mut l, HKEY_LOCAL_MACHINE, RUN32, "Run32", "MachineRegistry");
    let env = |k: &str| std::path::PathBuf::from(std::env::var(k).unwrap_or_default());
    add_folder(&mut l, &env("APPDATA").join(r"Microsoft\Windows\Start Menu\Programs\Startup"), HKEY_CURRENT_USER, "UserFolder");
    add_folder(&mut l, &env("ProgramData").join(r"Microsoft\Windows\Start Menu\Programs\StartUp"), HKEY_LOCAL_MACHINE, "MachineFolder");
    add_packages(&mut l);
    l.sort_by_key(|e| e.name.to_lowercase());
    l
}

pub fn startup() -> Value {
    json!(load().iter().map(|e| json!({
        "id": e.id, "name": e.name, "publisher": e.publisher, "source": e.source, "exe": e.exe, "icon": e.icon,
        "enabled": e.enabled, "missing": e.missing, "locked": e.locked, "admin": e.admin(),
    })).collect::<Vec<_>>())
}

/// Bascule une entrée retrouvée par son identifiant (jamais une clé venue de la page). true si l'état est bien écrit.
pub fn set_startup(id: &str, enabled: bool) -> Result<bool, String> {
    let e = load().into_iter().find(|e| e.id == id).ok_or("entrée introuvable")?;
    if e.locked {
        return Ok(false);
    }
    if e.source == "Package" {
        // État de la tâche de démarrage du paquet : 2 = activée, 1 = désactivée par l'utilisateur.
        return Ok(reg::set(HKEY_CURRENT_USER, &e.approved, "State", Data::Dword(if enabled { 2 } else { 1 })));
    }
    let root = if e.admin() { HKEY_LOCAL_MACHINE } else { HKEY_CURRENT_USER };
    let data = approved_value(reg::binary(root, &e.approved, &e.value), enabled);
    if !e.admin() {
        return Ok(reg::set(HKEY_CURRENT_USER, &e.approved, &e.value, Data::Binary(&data)));
    }
    let hex: String = data.iter().map(|b| format!("{b:02X}")).collect();
    let ok = crate::optimize::elevate("reg.exe", &format!(r#"add "HKLM\{}" /v "{}" /t REG_BINARY /d {hex} /f"#, e.approved, e.value.replace('"', "\\\"")), true)
        .unwrap_or(false);
    Ok(ok && is_approved(HKEY_LOCAL_MACHINE, &e.approved, &e.value) == enabled)
}

pub fn open_location(path: &str) -> Result<Value, String> {
    if !Path::new(path).is_file() {
        return Err("fichier introuvable".into());
    }
    use std::os::windows::process::CommandExt;
    std::process::Command::new("explorer.exe").raw_arg(format!("/select,\"{path}\"")).spawn().map_err(|e| e.to_string())?;
    Ok(json!(true))
}

#[cfg(test)]
mod tests {
    #[test]
    fn png_and_base64() {
        assert_eq!(super::base64(b"Man"), "TWFu");
        assert_eq!(super::base64(b"Ma"), "TWE=");
        assert_eq!(super::base64(b"M"), "TQ==");
        let p = super::png(1, 1, &[255, 0, 0, 255]);
        assert_eq!(&p[..8], &[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A]);
    }
}
