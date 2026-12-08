// Page Optimisation (port de Optimization/Tweaks.cs, NvDrs.cs, Profiles/PowerPlans.cs, Apps/Elevation.cs).
// Un réglage = une valeur texte (None = absente). HKCU, effets Windows, NVIDIA : écrits par l'app.
// HKLM : lignes de script lancées ensemble sous une seule invite UAC.
use serde_json::{json, Value};
use std::ffi::c_void;
use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::Command;
use std::sync::LazyLock;
use windows::core::{w, HSTRING, PCWSTR};
use windows::Win32::Foundation::CloseHandle;
use crate::reg::{self, Data, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
use windows::Win32::System::Threading::{GetExitCodeProcess, WaitForSingleObject, INFINITE};
use windows::Win32::UI::Shell::{ShellExecuteExW, SEE_MASK_NOCLOSEPROCESS, SHELLEXECUTEINFOW};
use windows::Win32::UI::WindowsAndMessaging::*;

const NO_WINDOW: u32 = 0x0800_0000;
const HIGH_PERFORMANCE: &str = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
const NV_PSTATE: u32 = 0x1057_EB71; // Gestion de l'alimentation : 1 = performances maximales
const NV_PRERENDER: u32 = 0x007B_A09E; // Images pré-rendues max : 1 = faible latence

// ================= Élévation =================

/// Lance une commande en administrateur (invite UAC). wait : attend la fin et renvoie sa réussite.
/// Err si l'invite a été refusée.
pub fn elevate(exe: &str, args: &str, wait: bool) -> Result<bool, String> {
    let (exe, args) = (HSTRING::from(exe), HSTRING::from(args));
    let mut info = SHELLEXECUTEINFOW {
        cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
        fMask: SEE_MASK_NOCLOSEPROCESS,
        lpVerb: w!("runas"),
        lpFile: PCWSTR(exe.as_ptr()),
        lpParameters: PCWSTR(args.as_ptr()),
        nShow: SW_HIDE.0,
        ..Default::default()
    };
    unsafe {
        ShellExecuteExW(&mut info).map_err(|_| "refusé".to_string())?;
        if info.hProcess.is_invalid() {
            return Ok(true);
        }
        let mut code = 0u32;
        if wait {
            WaitForSingleObject(info.hProcess, INFINITE);
            _ = GetExitCodeProcess(info.hProcess, &mut code);
        }
        _ = CloseHandle(info.hProcess);
        Ok(code == 0)
    }
}

// ================= Modes d'alimentation (powercfg, sans admin) =================

/// GUID des modes installés et du mode actif.
pub fn power_plans() -> (Vec<String>, Option<String>) {
    let out = Command::new("powercfg").arg("/list").creation_flags(NO_WINDOW).output().map(|o| o.stdout).unwrap_or_default();
    let (mut plans, mut active) = (vec![], None);
    // « GUID du mode de gestion de l'alimentation : 381b…  (Utilisation normale) * » (toutes langues).
    for line in String::from_utf8_lossy(&out).lines() {
        let Some(guid) = line.split_whitespace().find(|t| t.len() == 36 && [8, 13, 18, 23].iter().all(|&i| t.as_bytes()[i] == b'-')) else { continue };
        let guid = guid.to_lowercase();
        if !line.contains('(') || plans.contains(&guid) {
            continue; // powercfg liste parfois un mode deux fois.
        }
        if line.trim_end().ends_with('*') {
            active = Some(guid.clone());
        }
        plans.push(guid);
    }
    (plans, active)
}

pub fn set_power_plan(guid: &str) -> bool {
    Command::new("powercfg").args(["/setactive", guid]).creation_flags(NO_WINDOW).status().is_ok_and(|s| s.success())
}

// ================= NVIDIA (DRS de nvapi64.dll) =================

type Init = unsafe extern "C" fn() -> i32;
type Sess = unsafe extern "C" fn(*mut c_void) -> i32;
type Create = unsafe extern "C" fn(*mut *mut c_void) -> i32;
type Base = unsafe extern "C" fn(*mut c_void, *mut *mut c_void) -> i32;
type GetS = unsafe extern "C" fn(*mut c_void, *mut c_void, u32, *mut u8) -> i32;
type SetS = unsafe extern "C" fn(*mut c_void, *mut c_void, *const u8) -> i32;
type DelS = unsafe extern "C" fn(*mut c_void, *mut c_void, u32) -> i32;

const NV_NOT_FOUND: i32 = -160;
const NV_SIZE: usize = 0x3020; // NVDRS_SETTING_V1
const NV_ID: usize = 4 + 4096; // version + settingName
const NV_LOCATION: usize = NV_ID + 8; // settingId, settingType
const NV_CURRENT: usize = 4120 + 4100; // 5 champs, union « predefined » (4100 o), puis « current »

static NV: LazyLock<Option<libloading::Library>> = LazyLock::new(|| unsafe { libloading::Library::new("nvapi64.dll").ok() });
static NV_OK: LazyLock<bool> = LazyLock::new(|| NV.is_some() && nv::<Init>(0x0150_E828).is_ok_and(|f| unsafe { f() } == 0));

fn nv<T: Copy>(id: u32) -> Result<T, String> {
    let lib = NV.as_ref().ok_or("NVAPI absente")?;
    unsafe {
        let qi: libloading::Symbol<unsafe extern "C" fn(u32) -> *const c_void> = lib.get(b"nvapi_QueryInterface\0").map_err(|e| e.to_string())?;
        let p = qi(id);
        if p.is_null() {
            return Err(format!("NVAPI 0x{id:08X} absente"));
        }
        Ok(std::mem::transmute_copy(&p))
    }
}

fn check(status: i32) -> Result<(), String> {
    if status == 0 { Ok(()) } else { Err(format!("NVAPI : erreur {status}")) }
}

fn nv_setting() -> Vec<u8> {
    let mut b = vec![0u8; NV_SIZE];
    b[..4].copy_from_slice(&(NV_SIZE as u32 | 1 << 16).to_le_bytes());
    b
}

fn with_base_profile<R>(save: bool, f: impl FnOnce(*mut c_void, *mut c_void) -> Result<R, String>) -> Result<R, String> {
    unsafe {
        let mut session = std::ptr::null_mut();
        check(nv::<Create>(0x0694_D52E)?(&mut session))?;
        let r = (|| {
            check(nv::<Sess>(0x375D_BD6B)?(session))?; // LoadSettings
            let mut profile = std::ptr::null_mut();
            check(nv::<Base>(0xDA84_66A0)?(session, &mut profile))?;
            let r = f(session, profile)?;
            if save {
                check(nv::<Sess>(0xFCBC_7E14)?(session))?; // SaveSettings
            }
            Ok(r)
        })();
        if let Ok(destroy) = nv::<Sess>(0xDAD9_CFF8) {
            destroy(session);
        }
        r
    }
}

/// Valeur posée sur le profil de base, ou None si le pilote garde sa valeur par défaut.
fn nv_get(id: u32) -> Result<Option<u32>, String> {
    with_base_profile(false, |s, p| unsafe {
        let mut b = nv_setting();
        let status = nv::<GetS>(0x73BF_8338)?(s, p, id, b.as_mut_ptr());
        if status == NV_NOT_FOUND {
            return Ok(None);
        }
        check(status)?;
        let u = |o: usize| u32::from_le_bytes(b[o..o + 4].try_into().unwrap());
        // Valeur héritée d'ailleurs (location ≠ profil courant) = rien de posé ici.
        Ok((u(NV_LOCATION) == 0).then(|| u(NV_CURRENT)))
    })
}

/// Pose la valeur (None = retour à la valeur par défaut du pilote).
fn nv_set(id: u32, value: Option<u32>) -> Result<(), String> {
    with_base_profile(true, |s, p| unsafe {
        let Some(v) = value else {
            let status = nv::<DelS>(0xE4A2_6362)?(s, p, id);
            return if status == NV_NOT_FOUND { Ok(()) } else { check(status) };
        };
        let mut b = nv_setting();
        b[NV_ID..NV_ID + 4].copy_from_slice(&id.to_le_bytes());
        b[NV_CURRENT..NV_CURRENT + 4].copy_from_slice(&v.to_le_bytes()); // settingType 0 = DWORD
        check(nv::<SetS>(0x577D_D202)?(s, p, b.as_ptr()))
    })
}

// ================= Réglages =================

enum Kind {
    Spi(u32, u32),
    MinAnim,
    Mouse,
    Hkcu(&'static str, &'static str, bool),
    Hklm(String, &'static str, bool),
    Power,
    Nv(u32),
    Dns,
}

struct Tweak {
    id: String,
    label: &'static str,
    opt: Option<String>,
    kind: Kind,
}

fn spi_bool(label: &'static str, get: u32, set: u32) -> Tweak {
    Tweak { id: format!("spi:{get:X}"), label, opt: Some("0".into()), kind: Kind::Spi(get, set) }
}
fn hkcu(label: &'static str, key: &'static str, name: &'static str, v: &str, dword: bool) -> Tweak {
    Tweak { id: format!(r"HKCU\{key}\{name}"), label, opt: Some(v.into()), kind: Kind::Hkcu(key, name, dword) }
}
fn hklm(label: &'static str, key: String, name: &'static str, v: u32) -> Tweak {
    Tweak { id: format!(r"HKLM\{key}\{name}"), label, opt: Some(v.to_string()), kind: Kind::Hklm(key, name, true) }
}

fn performance() -> Vec<Tweak> {
    let mut l = vec![
        // Animations et effets de Windows (appliqués tout de suite, gardés après redémarrage).
        spi_bool("Animations dans les fenêtres", 0x1042, 0x1043),
        spi_bool("Animation des menus", 0x1002, 0x1003),
        spi_bool("Animation des listes déroulantes", 0x1004, 0x1005),
        spi_bool("Défilement fluide des listes", 0x1006, 0x1007),
        spi_bool("Animation des info-bulles", 0x1016, 0x1017),
        spi_bool("Fondu des éléments sélectionnés", 0x1014, 0x1015),
        spi_bool("Ombre sous le curseur", 0x101A, 0x101B),
        spi_bool("Ombre sous les fenêtres", 0x1024, 0x1025),
        Tweak { id: "spi:animation".into(), label: "Animation à la réduction des fenêtres", opt: Some("0".into()), kind: Kind::MinAnim },
        hkcu("Effets de transparence", r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", "0", true),
        hkcu("Animations de la barre des tâches", r"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations", "0", true),
        hkcu("Aperçu du bureau (Aero Peek)", r"Software\Microsoft\Windows\DWM", "EnableAeroPeek", "0", true),
        hkcu("Délai d'ouverture des menus à 0", r"Control Panel\Desktop", "MenuShowDelay", "0", false),
        Tweak { id: "spi:mouse".into(), label: "Accélération de la souris coupée", opt: Some("0,0,0".into()), kind: Kind::Mouse },
        // Jeux.
        hkcu("Mode Jeu activé", r"Software\Microsoft\GameBar", "AutoGameModeEnabled", "1", true),
        hkcu("Enregistrement en arrière-plan (Game DVR) coupé", r"System\GameConfigStore", "GameDVR_Enabled", "0", true),
        hkcu("Captures de la Xbox Game Bar coupées", r"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", "0", true),
        hklm("Priorité au premier plan (SystemResponsiveness)", r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile".into(), "SystemResponsiveness", 10),
        hklm("Planification GPU accélérée (au redémarrage)", r"SYSTEM\CurrentControlSet\Control\GraphicsDrivers".into(), "HwSchMode", 2),
    ];
    if power_plans().0.iter().any(|p| p == HIGH_PERFORMANCE) {
        l.push(Tweak { id: "power".into(), label: "Mode d'alimentation « Performances élevées »", opt: Some(HIGH_PERFORMANCE.into()), kind: Kind::Power });
    }
    if *NV_OK {
        for (label, id) in [("NVIDIA : gestion de l'alimentation « performances maximales »", NV_PSTATE), ("NVIDIA : mode faible latence (1 image pré-rendue)", NV_PRERENDER)] {
            l.push(Tweak { id: format!("nvidia:{id:X}"), label, opt: Some("1".into()), kind: Kind::Nv(id) });
        }
    }
    l
}

fn network() -> Vec<Tweak> {
    let mut l = vec![
        hklm("Pas de bridage réseau pendant le multimédia", r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile".into(), "NetworkThrottlingIndex", 0xFFFF_FFFF),
        hklm("Windows Update ne partage plus ta connexion (P2P)", r"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization".into(), "DODownloadMode", 0),
    ];
    // Nagle : chaque carte réseau qui a une adresse IP.
    const IFACES: &str = r"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    for guid in reg::subkeys(HKEY_LOCAL_MACHINE, IFACES) {
        let key = format!(r"{IFACES}\{guid}");
        let ip = reg::read(HKEY_LOCAL_MACHINE, &key, "DhcpIPAddress").filter(|s| !s.is_empty()).or_else(|| reg::read(HKEY_LOCAL_MACHINE, &key, "IPAddress"));
        if ip.as_deref().is_none_or(|ip| ip.is_empty() || ip == "0.0.0.0") {
            continue;
        }
        l.push(hklm("Algorithme de Nagle désactivé (moins de latence en jeu)", key.clone(), "TcpAckFrequency", 1));
        l.push(hklm("Algorithme de Nagle désactivé (moins de latence en jeu)", key, "TCPNoDelay", 1));
    }
    // Sans sauvegarde à garder : vider le cache DNS ne change aucun réglage.
    l.push(Tweak { id: "dns-flush".into(), label: "Cache DNS vidé", opt: None, kind: Kind::Dns });
    l
}

fn spi(action: u32, ui: u32, pv: *mut c_void, update: bool) -> bool {
    let flags = if update { SPIF_UPDATEINIFILE | SPIF_SENDCHANGE } else { SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0) };
    unsafe { SystemParametersInfoW(SYSTEM_PARAMETERS_INFO_ACTION(action), ui, Some(pv), flags) }.is_ok()
}

/// Lecture qui ne lève pas : une erreur (pilote, droits) donne une valeur qui ne correspond à rien.
fn read(t: &Tweak) -> Option<String> {
    match &t.kind {
        Kind::Spi(get, _) => {
            let mut b = 0i32;
            spi(*get, 0, &mut b as *mut i32 as _, false).then(|| b.to_string())
        }
        Kind::MinAnim => {
            let mut info = [8i32, 0];
            spi(0x48, 8, info.as_mut_ptr().cast(), false).then(|| info[1].to_string())
        }
        Kind::Mouse => {
            let mut m = [0i32; 3];
            spi(0x03, 0, m.as_mut_ptr().cast(), false).then(|| m.map(|x| x.to_string()).join(","))
        }
        Kind::Hkcu(k, n, _) => reg::read(HKEY_CURRENT_USER, k, n),
        Kind::Hklm(k, n, _) => reg::read(HKEY_LOCAL_MACHINE, k, n),
        Kind::Power => power_plans().1,
        Kind::Nv(id) => nv_get(*id).map(|v| v.map(|v| v.to_string())).unwrap_or_else(|_| Some("<erreur>".into())),
        Kind::Dns => None,
    }
}

fn write(t: &Tweak, v: Option<&str>) {
    match (&t.kind, v) {
        (Kind::Spi(_, set), Some(v)) => _ = spi(*set, 0, v.parse::<isize>().unwrap_or(0) as *mut c_void, true),
        (Kind::MinAnim, Some(v)) => {
            let mut info = [8i32, v.parse().unwrap_or(0)];
            spi(0x49, 8, info.as_mut_ptr().cast(), true);
        }
        (Kind::Mouse, Some(v)) => {
            let mut m: Vec<i32> = v.split(',').map(|x| x.parse().unwrap_or(0)).collect();
            m.resize(3, 0);
            spi(0x04, 0, m.as_mut_ptr().cast(), true);
        }
        (Kind::Hkcu(k, n, dword), v) => _ = reg::set(HKEY_CURRENT_USER, k, n, match v {
            None => Data::Delete,
            Some(v) if *dword => Data::Dword(v.parse().unwrap_or(0)),
            Some(v) => Data::Sz(v),
        }),
        (Kind::Power, Some(v)) => _ = set_power_plan(v),
        (Kind::Nv(id), v) => _ = nv_set(*id, v.and_then(|v| v.parse().ok())),
        (Kind::Dns, _) => _ = Command::new("ipconfig").arg("/flushdns").creation_flags(NO_WINDOW).status(),
        _ => {}
    }
}

/// Ligne de script admin (HKLM) ; None pour les réglages que l'app écrit elle-même.
fn command(t: &Tweak, v: Option<&str>) -> Option<String> {
    let Kind::Hklm(key, name, dword) = &t.kind else { return None };
    Some(match v {
        None => format!(r#"reg delete "HKLM\{key}" /v {name} /f"#),
        Some(v) => format!(r#"reg add "HKLM\{key}" /v {name} /t {} /d "{v}" /f"#, if *dword { "REG_DWORD" } else { "REG_SZ" }),
    })
}

/// Écrit chaque valeur, puis relit pour compter ce qui a vraiment pris.
fn apply(targets: Vec<(Tweak, Option<String>)>) -> Value {
    let mut script = String::from("@echo off\r\n");
    let mut elevated = false;
    for (t, v) in &targets {
        if t.id != "dns-flush" && read(t) == *v {
            continue;
        }
        match command(t, v.as_deref()) {
            Some(c) => {
                script += &format!("{c} >nul 2>&1\r\n");
                elevated = true;
            }
            None => write(t, v.as_deref()),
        }
    }
    // HKLM : une seule invite UAC pour toutes les lignes.
    if elevated {
        let path = std::env::temp_dir().join("TrackAnything-optimization.cmd");
        if std::fs::write(&path, script + "exit /b 0\r\n").is_ok() {
            _ = elevate("cmd.exe", &format!("/c \"\"{}\"\"", path.display()), true);
            _ = std::fs::remove_file(&path);
        }
    }
    let done = targets.iter().filter(|(t, v)| t.id == "dns-flush" || read(t) == *v).count();
    json!({ "done": done, "total": targets.len() })
}

// ================= Sauvegarde =================

// Même fichier que l'app C# : une sauvegarde faite avant reste valable.
fn backup_path() -> PathBuf {
    PathBuf::from(std::env::var("LOCALAPPDATA").unwrap_or_default()).join("ManageEverything").join("optimization-backup.json")
}

fn load_backup() -> Option<Value> {
    serde_json::from_slice::<Value>(&std::fs::read(backup_path()).ok()?).ok().filter(|b| b["Values"].is_object())
}

/// Libellés des deux profils (sans doublons) et date de la sauvegarde.
pub fn load() -> Value {
    let labels = |l: Vec<Tweak>| {
        let mut v: Vec<&str> = vec![];
        for t in &l {
            if !v.contains(&t.label) {
                v.push(t.label);
            }
        }
        json!(v)
    };
    json!({ "performance": labels(performance()), "network": labels(network()), "backup": load_backup().map(|b| b["Date"].clone()) })
}

/// Lit la valeur actuelle de tous les réglages des deux profils et l'enregistre (date fournie par la page).
pub fn save_backup(date: &str) -> Result<Value, String> {
    let values: serde_json::Map<String, Value> =
        performance().into_iter().chain(network()).filter(|t| t.id != "dns-flush").map(|t| (t.id.clone(), json!(read(&t)))).collect();
    let path = backup_path();
    std::fs::create_dir_all(path.parent().unwrap()).map_err(|e| e.to_string())?;
    std::fs::write(&path, serde_json::to_vec_pretty(&json!({ "Date": date, "Values": values })).unwrap()).map_err(|e| e.to_string())?;
    Ok(json!(date))
}

pub fn apply_profile(name: &str) -> Result<Value, String> {
    let l = match name {
        "performance" => performance(),
        "network" => network(),
        _ => return Err("profil inconnu".into()),
    };
    Ok(apply(l.into_iter().map(|t| { let v = t.opt.clone(); (t, v) }).collect()))
}

/// Remet les valeurs sauvegardées. La sauvegarde est gardée : on peut réoptimiser puis restaurer encore.
pub fn restore() -> Result<Value, String> {
    let b = load_backup().ok_or("aucune sauvegarde")?;
    let values = b["Values"].as_object().unwrap();
    Ok(apply(
        performance().into_iter().chain(network())
            .filter_map(|t| values.get(&t.id).map(|v| { let v = v.as_str().map(String::from); (t, v) }))
            .collect(),
    ))
}

#[cfg(test)]
mod tests {
    // Vérif sur la machine (lecture seule) : mêmes identifiants que la sauvegarde de l'app C#, et valeurs lues.
    #[test]
    #[ignore]
    fn ids_match_csharp_backup() {
        let b = super::load_backup().expect("pas de sauvegarde");
        let values = b["Values"].as_object().unwrap();
        for t in super::performance().into_iter().chain(super::network()).filter(|t| t.id != "dns-flush") {
            println!("{:<100} now={:?} backup={:?}", t.id, super::read(&t), values.get(&t.id));
            assert!(values.contains_key(&t.id), "{} absent de la sauvegarde", t.id);
        }
    }
}
