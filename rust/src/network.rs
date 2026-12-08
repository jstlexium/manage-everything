// Page Réseau (port de Network/*.cs) : connexion actuelle, Wi-Fi (Native Wifi + Windows.Devices.WiFi), Speedtest CLI d'Ookla.
use serde_json::{json, Value};
use std::io::{BufRead, BufReader};
use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::Mutex;
use tauri::{AppHandle, Emitter};
use windows::core::{GUID, HSTRING, PCWSTR};
use windows::Devices::WiFi::{WiFiAccessStatus, WiFiAdapter, WiFiAvailableNetwork, WiFiConnectionStatus, WiFiReconnectionKind};
use windows::Networking::Connectivity::{NetworkAuthenticationType, NetworkConnectivityLevel, NetworkInformation};
use windows::Security::Credentials::PasswordCredential;
use windows::Win32::Foundation::HANDLE;
use windows::Win32::NetworkManagement::IpHelper::{GetAdaptersAddresses, GAA_FLAG_INCLUDE_GATEWAYS, IP_ADAPTER_ADDRESSES_LH};
use windows::Win32::NetworkManagement::Ndis::IfOperStatusUp;
use windows::Win32::NetworkManagement::WiFi::*;
use windows::Win32::Networking::WinSock::{AF_INET, AF_UNSPEC, SOCKADDR_IN};
use windows::Win32::System::Registry::{RegGetValueW, HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, RRF_RT_REG_SZ};

const NO_WINDOW: u32 = 0x0800_0000;

fn guid(id: &str) -> Result<GUID, String> {
    GUID::try_from(id.trim_matches(['{', '}'])).map_err(|_| "carte inconnue".to_string())
}
fn guid_str(g: &GUID) -> String {
    format!("{g:?}").to_lowercase()
}

// ================= Connexion actuelle =================

/// La carte réseau qui porte Internet : en marche, pas une boucle / un tunnel, avec une passerelle ; la première par index IPv4.
pub fn connection() -> Value {
    let mut size = 0u32;
    unsafe { GetAdaptersAddresses(AF_UNSPEC.0 as u32, GAA_FLAG_INCLUDE_GATEWAYS, None, None, &mut size) };
    let mut buf = vec![0u64; size as usize / 8 + 1];
    let first = buf.as_mut_ptr() as *mut IP_ADAPTER_ADDRESSES_LH;
    if unsafe { GetAdaptersAddresses(AF_UNSPEC.0 as u32, GAA_FLAG_INCLUDE_GATEWAYS, None, Some(first), &mut size) } != 0 {
        return Value::Null;
    }
    let mut best: Option<&IP_ADAPTER_ADDRESSES_LH> = None;
    let mut p = first;
    while let Some(a) = unsafe { p.as_ref() } {
        let usable = a.OperStatus == IfOperStatusUp && a.IfType != 24 && a.IfType != 131 && has_gateway(a);
        if usable && best.is_none_or(|b| unsafe { a.Anonymous1.Anonymous.IfIndex < b.Anonymous1.Anonymous.IfIndex }) {
            best = Some(a);
        }
        p = a.Next;
    }
    let Some(a) = best else { return Value::Null };
    let ipv4 = |mut u: *mut windows::Win32::NetworkManagement::IpHelper::IP_ADAPTER_UNICAST_ADDRESS_LH| {
        while let Some(x) = unsafe { u.as_ref() } {
            if let Some(ip) = v4(x.Address.lpSockaddr) {
                return Some(ip);
            }
            u = x.Next;
        }
        None
    };
    let mut gateway = None;
    let mut g = a.FirstGatewayAddress;
    while let Some(x) = unsafe { g.as_ref() } {
        if let Some(ip) = v4(x.Address.lpSockaddr) {
            gateway = Some(ip);
            break;
        }
        g = x.Next;
    }
    // Nom du réseau : profil Windows de la connexion Internet (le nom du Wi-Fi, en général).
    let ssid = NetworkInformation::GetInternetConnectionProfile().ok().and_then(|p| {
        let wlan = p.IsWlanConnectionProfile().unwrap_or(false);
        let s = if wlan { p.WlanConnectionProfileDetails().and_then(|d| d.GetConnectedSsid()).map(|s| s.to_string()).unwrap_or_default() } else { String::new() };
        if s.is_empty() { p.ProfileName().ok().map(|s| s.to_string()) } else { Some(s) }
    });
    json!({
        "adapter": unsafe { a.Description.to_string() }.unwrap_or_default(),
        "wifi": a.IfType == 71,
        "ssid": ssid,
        "speed": a.ReceiveLinkSpeed,
        "ip": ipv4(a.FirstUnicastAddress),
        "gateway": gateway,
    })
}

fn has_gateway(a: &IP_ADAPTER_ADDRESSES_LH) -> bool {
    let mut g = a.FirstGatewayAddress;
    while let Some(x) = unsafe { g.as_ref() } {
        if !is_any(x.Address.lpSockaddr) {
            // 0.0.0.0 ou :: ne comptent pas.
            return true;
        }
        g = x.Next;
    }
    false
}

fn is_any(sa: *const windows::Win32::Networking::WinSock::SOCKADDR) -> bool {
    let fam = unsafe { (*sa).sa_family };
    if fam == AF_INET {
        unsafe { (*(sa as *const SOCKADDR_IN)).sin_addr.S_un.S_addr == 0 }
    } else {
        // IPv6 : octets 8..24 = adresse.
        let raw = unsafe { std::slice::from_raw_parts(sa as *const u8, 24) };
        raw[8..24].iter().all(|&b| b == 0)
    }
}

fn v4(sa: *const windows::Win32::Networking::WinSock::SOCKADDR) -> Option<String> {
    let s = unsafe { sa.as_ref() }?;
    if s.sa_family != AF_INET {
        return None;
    }
    let b = unsafe { (*(sa as *const SOCKADDR_IN)).sin_addr.S_un.S_addr }.to_ne_bytes();
    Some(format!("{}.{}.{}.{}", b[0], b[1], b[2], b[3]))
}

// ================= Localisation =================

const LOCATION_KEY: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";

fn reg_deny(root: HKEY, path: &str) -> bool {
    let mut buf = [0u16; 32];
    let mut len = (buf.len() * 2) as u32;
    let r = unsafe {
        RegGetValueW(root, &HSTRING::from(path), &HSTRING::from("Value"), RRF_RT_REG_SZ, None, Some(buf.as_mut_ptr().cast()), Some(&mut len))
    };
    r.is_ok() && String::from_utf16_lossy(&buf[..(len as usize / 2).saturating_sub(1)]).eq_ignore_ascii_case("Deny")
}

/// Faux quand la localisation Windows (ou son accès par les applis de bureau) est coupée.
pub fn location_allowed() -> bool {
    !reg_deny(HKEY_LOCAL_MACHINE, LOCATION_KEY)
        && !reg_deny(HKEY_CURRENT_USER, LOCATION_KEY)
        && !reg_deny(HKEY_CURRENT_USER, &format!(r"{LOCATION_KEY}\NonPackaged"))
}

// ================= Native Wifi (réseaux enregistrés, sans localisation) =================

struct Wlan(HANDLE);
impl Wlan {
    fn open() -> Option<Self> {
        let (mut ver, mut h) = (0u32, HANDLE::default());
        (unsafe { WlanOpenHandle(2, None, &mut ver, &mut h) } == 0).then_some(Wlan(h))
    }
}
impl Drop for Wlan {
    fn drop(&mut self) {
        unsafe { WlanCloseHandle(self.0, None) };
    }
}

fn wide(s: &[u16]) -> String {
    String::from_utf16_lossy(&s[..s.iter().position(|&c| c == 0).unwrap_or(s.len())])
}

fn profiles(id: &GUID) -> Vec<String> {
    let Some(w) = Wlan::open() else { return vec![] };
    let mut list: *mut WLAN_PROFILE_INFO_LIST = std::ptr::null_mut();
    if unsafe { WlanGetProfileList(w.0, id, None, &mut list) } != 0 {
        return vec![];
    }
    let l = unsafe { &*list };
    let items = unsafe { std::slice::from_raw_parts(l.ProfileInfo.as_ptr(), l.dwNumberOfItems as usize) };
    let out = items.iter().map(|p| wide(&p.strProfileName)).filter(|n| !n.is_empty()).collect();
    unsafe { WlanFreeMemory(list as _) };
    out
}

/// Cartes Wi-Fi : {id, name, connected, saved} (saved = nombre de réseaux enregistrés, pour choisir la carte par défaut).
pub fn adapters() -> Value {
    let Some(w) = Wlan::open() else { return json!([]) };
    let mut list: *mut WLAN_INTERFACE_INFO_LIST = std::ptr::null_mut();
    if unsafe { WlanEnumInterfaces(w.0, None, &mut list) } != 0 {
        return json!([]);
    }
    let l = unsafe { &*list };
    let items = unsafe { std::slice::from_raw_parts(l.InterfaceInfo.as_ptr(), l.dwNumberOfItems as usize) };
    let out: Vec<Value> = items
        .iter()
        .map(|i| {
            let name = wide(&i.strInterfaceDescription);
            json!({
                "id": guid_str(&i.InterfaceGuid),
                "name": if name.is_empty() { "Carte Wi-Fi".into() } else { name },
                "connected": i.isState == wlan_interface_state_connected,
                "saved": profiles(&i.InterfaceGuid).len(),
            })
        })
        .collect();
    unsafe { WlanFreeMemory(list as _) };
    json!(out)
}

/// Nom du réseau connecté sur cette carte, lu dans les profils de connexion (pas besoin de la localisation).
pub fn connected_profile(id: &GUID) -> Option<String> {
    let list = NetworkInformation::GetConnectionProfiles().ok()?;
    for p in list {
        let same = p.NetworkAdapter().and_then(|a| a.NetworkAdapterId()).is_ok_and(|g| g == *id);
        let up = p.GetNetworkConnectivityLevel().is_ok_and(|l| l != NetworkConnectivityLevel::None);
        if same && up {
            return p.ProfileName().ok().map(|s| s.to_string());
        }
    }
    None
}

/// Réseaux enregistrés (le connecté en tête, puis l'ordre de Windows) et le nom du réseau connecté.
pub fn saved(id: &str) -> Result<Value, String> {
    let g = guid(id)?;
    let connected = connected_profile(&g);
    let mut names = profiles(&g);
    names.sort_by_key(|n| Some(n) != connected.as_ref()); // tri stable : l'ordre de Windows reste
    Ok(json!({ "names": names, "connected": connected }))
}

pub fn connected(id: &str) -> Result<Value, String> {
    Ok(json!(connected_profile(&guid(id)?)))
}

/// Connexion à un réseau enregistré ; attend que Windows l'annonce (15 s max). Renvoie null si c'est bon, sinon un message.
pub fn connect_saved(id: &str, name: &str) -> Result<Value, String> {
    let g = guid(id)?;
    let Some(w) = Wlan::open() else { return Ok(json!("Le service Wi-Fi de Windows ne répond pas.")) };
    let profile = HSTRING::from(name);
    let params = WLAN_CONNECTION_PARAMETERS {
        wlanConnectionMode: wlan_connection_mode_profile,
        strProfile: PCWSTR(profile.as_ptr()),
        dot11BssType: dot11_BSS_type_any,
        ..Default::default()
    };
    let code = unsafe { WlanConnect(w.0, &g, &params, None) };
    let err = match code {
        0 => None,
        5 => Some("Windows a refusé la connexion.".to_string()),
        1168 => Some("Ce réseau n'est plus enregistré.".to_string()),
        c => Some(format!("La connexion a échoué (code {c}).")),
    };
    if err.is_some() {
        return Ok(json!(err));
    }
    for _ in 0..30 {
        if connected_profile(&g).as_deref() == Some(name) {
            return Ok(Value::Null);
        }
        std::thread::sleep(std::time::Duration::from_millis(500));
    }
    Ok(json!("Pas de réponse du réseau (hors de portée ?)."))
}

pub fn disconnect(id: &str) -> Result<Value, String> {
    let g = guid(id)?;
    if let Some(w) = Wlan::open() {
        unsafe { WlanDisconnect(w.0, &g, None) };
    }
    std::thread::sleep(std::time::Duration::from_millis(800));
    Ok(json!(true))
}

// ================= Réseaux à proximité (Windows exige la localisation) =================

struct Scan {
    adapter: WiFiAdapter,
    networks: Vec<(String, WiFiAvailableNetwork)>,
}
// Objets WinRT agiles : utilisables depuis n'importe quel fil.
unsafe impl Send for Scan {}
static SCAN: Mutex<Option<Scan>> = Mutex::new(None);

fn scanner(id: &GUID) -> windows::core::Result<Option<WiFiAdapter>> {
    if let Some(s) = SCAN.lock().unwrap().as_ref() {
        if s.adapter.NetworkAdapter()?.NetworkAdapterId()? == *id {
            return Ok(Some(s.adapter.clone()));
        }
    }
    if WiFiAdapter::RequestAccessAsync()?.join()? != WiFiAccessStatus::Allowed {
        return Ok(None);
    }
    for a in WiFiAdapter::FindAllAdaptersAsync()?.join()? {
        if a.NetworkAdapter()?.NetworkAdapterId()? == *id {
            return Ok(Some(a));
        }
    }
    Ok(None)
}

/// Réseaux visibles, le plus fort d'abord (un seul point d'accès par nom). Erreur « location » si Windows refuse.
pub fn scan(id: &str) -> Result<Value, String> {
    let g = guid(id)?;
    let run = || -> windows::core::Result<Option<Value>> {
        let Some(adapter) = scanner(&g)? else { return Ok(None) };
        adapter.ScanAsync()?.join()?;
        let mut best: Vec<(String, WiFiAvailableNetwork, f64)> = vec![];
        for n in adapter.NetworkReport()?.AvailableNetworks()? {
            let ssid = n.Ssid()?.to_string();
            if ssid.is_empty() {
                continue; // réseaux masqués : pas de nom à afficher
            }
            let rssi = n.NetworkRssiInDecibelMilliwatts()?;
            match best.iter_mut().find(|b| b.0 == ssid) {
                Some(b) if b.2 >= rssi => {}
                Some(b) => *b = (ssid, n, rssi),
                None => best.push((ssid, n, rssi)),
            }
        }
        best.sort_by(|a, b| b.2.total_cmp(&a.2));
        let mut out = vec![];
        for (ssid, n, rssi) in &best {
            let auth = n.SecuritySettings()?.NetworkAuthenticationType()?;
            let khz = n.ChannelCenterFrequencyInKilohertz()?;
            out.push(json!({
                "ssid": ssid,
                "bars": n.SignalBars()?,
                "rssi": *rssi as i32,
                "secured": auth != NetworkAuthenticationType::Open80211 && auth != NetworkAuthenticationType::None,
                "band": if khz < 3_000_000 { "2,4 GHz" } else if khz < 5_925_000 { "5 GHz" } else { "6 GHz" },
            }));
        }
        *SCAN.lock().unwrap() = Some(Scan { adapter, networks: best.into_iter().map(|(s, n, _)| (s, n)).collect() });
        Ok(Some(json!(out)))
    };
    match run() {
        Ok(Some(v)) => Ok(v),
        _ => {
            *SCAN.lock().unwrap() = None;
            Err("location".into())
        }
    }
}

/// Connexion à un réseau vu au dernier scan. Sans mot de passe, Windows utilise le profil enregistré. null = c'est bon.
pub fn connect(ssid: &str, password: Option<&str>) -> Result<Value, String> {
    let (adapter, network) = {
        let s = SCAN.lock().unwrap();
        let s = s.as_ref().ok_or("Ce réseau n'est plus à portée.")?;
        let n = s.networks.iter().find(|n| n.0 == ssid).ok_or("Ce réseau n'est plus à portée.")?;
        (s.adapter.clone(), n.1.clone())
    };
    let run = || -> windows::core::Result<WiFiConnectionStatus> {
        let r = match password.filter(|p| !p.is_empty()) {
            None => adapter.ConnectAsync(&network, WiFiReconnectionKind::Automatic)?.join()?,
            Some(p) => {
                let c = PasswordCredential::new()?;
                c.SetPassword(&HSTRING::from(p))?;
                adapter.ConnectWithPasswordCredentialAsync(&network, WiFiReconnectionKind::Automatic, &c)?.join()?
            }
        };
        r.ConnectionStatus()
    };
    Ok(match run() {
        Ok(WiFiConnectionStatus::Success) => Value::Null,
        Ok(WiFiConnectionStatus::InvalidCredential) => json!("Mot de passe incorrect ou manquant."),
        Ok(WiFiConnectionStatus::NetworkNotAvailable) => json!("Ce réseau n'est plus à portée."),
        Ok(WiFiConnectionStatus::Timeout) => json!("Le réseau n'a pas répondu à temps."),
        Ok(WiFiConnectionStatus::UnsupportedAuthenticationProtocol) => json!("Type de sécurité non pris en charge (réseau d'entreprise ?)."),
        Ok(WiFiConnectionStatus::AccessRevoked) => json!("Accès refusé par Windows (localisation coupée ?)."),
        Ok(_) => json!("La connexion a échoué."),
        Err(_) => json!("Windows a refusé la connexion."),
    })
}

// ================= Speedtest CLI d'Ookla =================

const WINGET_ID: &str = "Ookla.Speedtest.CLI";

fn license_ini() -> PathBuf {
    PathBuf::from(std::env::var("APPDATA").unwrap_or_default()).join(r"Ookla\Speedtest CLI\speedtest-cli.ini")
}

/// Chemin de speedtest.exe : à côté de l'app, dans le PATH, ou là où winget l'installe.
fn find_exe() -> Option<PathBuf> {
    let local = PathBuf::from(std::env::var("LOCALAPPDATA").unwrap_or_default());
    let mut c: Vec<PathBuf> = vec![];
    if let Ok(me) = std::env::current_exe() {
        c.push(me.with_file_name("speedtest.exe"));
    }
    for d in std::env::var("PATH").unwrap_or_default().split(';').filter(|d| !d.trim().is_empty()) {
        c.push(PathBuf::from(d.trim()).join("speedtest.exe"));
    }
    c.push(local.join(r"Microsoft\WinGet\Links\speedtest.exe"));
    if let Ok(rd) = std::fs::read_dir(local.join(r"Microsoft\WinGet\Packages")) {
        for e in rd.flatten() {
            if e.file_name().to_string_lossy().starts_with(&format!("{WINGET_ID}_")) {
                c.push(e.path().join("speedtest.exe"));
            }
        }
    }
    c.into_iter().find(|p| p.is_file())
}

pub fn st_info() -> Value {
    let license = std::fs::read_to_string(license_ini()).is_ok_and(|t| t.contains("LicenseAccepted="));
    json!({ "exe": find_exe().is_some(), "license": license })
}

/// Installe le CLI avec winget. null = installé, sinon un message.
pub fn st_install() -> Value {
    let out = Command::new("winget")
        .args(["install", "--id", WINGET_ID, "-e", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity"])
        .creation_flags(NO_WINDOW)
        .output();
    match out {
        Err(_) => json!("winget est introuvable sur ce PC. Installe « Speedtest CLI » depuis speedtest.net/apps/cli."),
        Ok(_) if find_exe().is_some() => Value::Null,
        Ok(o) => {
            let text = String::from_utf8_lossy(&o.stdout);
            let last = text.lines().map(str::trim).filter(|l| !l.is_empty()).last().unwrap_or_default();
            json!(format!("L'installation n'a pas abouti. {last}"))
        }
    }
}

static RUNNING: Mutex<Option<Child>> = Mutex::new(None);

/// Lance le CLI ; chaque ligne JSON (stdout et stderr) passe à `on_line`. Faux si arrêté par st_stop.
fn run_cli(args: &[String], mut on_line: impl FnMut(&Value)) -> Result<bool, String> {
    let exe = find_exe().ok_or("Speedtest by Ookla n'est pas installé.")?;
    // Licence déjà acceptée dans l'app : ces options évitent juste l'invite.
    let mut child = Command::new(exe)
        .args(["--accept-license", "--accept-gdpr"])
        .args(args)
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .creation_flags(NO_WINDOW)
        .spawn()
        .map_err(|e| e.to_string())?;
    let (tx, rx) = std::sync::mpsc::channel::<String>();
    for r in [Box::new(child.stdout.take().unwrap()) as Box<dyn std::io::Read + Send>, Box::new(child.stderr.take().unwrap())] {
        let tx = tx.clone();
        std::thread::spawn(move || BufReader::new(r).lines().map_while(Result::ok).for_each(|l| _ = tx.send(l)));
    }
    drop(tx);
    *RUNNING.lock().unwrap() = Some(child);
    for line in rx {
        // Le CLI mêle du texte (avis de licence) au JSON : on ne garde que les lignes JSON.
        if line.trim_start().starts_with('{') {
            if let Ok(v) = serde_json::from_str::<Value>(&line) {
                on_line(&v);
            }
        }
    }
    let child = RUNNING.lock().unwrap().take();
    Ok(match child {
        Some(mut c) => {
            _ = c.wait();
            true
        }
        None => false, // pris et tué par st_stop
    })
}

pub fn st_stop() {
    if let Some(mut c) = RUNNING.lock().unwrap().take() {
        _ = c.kill();
        _ = c.wait();
    }
}

fn st(v: &Value, k: &str) -> String {
    v.get(k).and_then(Value::as_str).unwrap_or_default().to_owned()
}
fn num(v: &Value, k: &str) -> f64 {
    v.get(k).and_then(Value::as_f64).unwrap_or(0.0)
}
fn mbps(bytes_per_s: f64) -> f64 {
    bytes_per_s * 8.0 / 1_000_000.0
}

pub fn st_servers() -> Result<Value, String> {
    let mut out = vec![];
    run_cli(&["--servers".into(), "--format=json".into()], |v| {
        if st(v, "type") == "serverList" {
            for s in v.get("servers").and_then(Value::as_array).into_iter().flatten() {
                out.push(json!({ "id": s.get("id").and_then(Value::as_i64).unwrap_or(0), "name": st(s, "name"), "location": st(s, "location") }));
            }
        }
    })?;
    Ok(json!(out))
}

/// Test complet ; l'avancement part en événements « speedtest » {phase, value, progress, jitter}. server 0 = choix d'Ookla.
pub fn st_run(app: &AppHandle, server: i64) -> Result<Value, String> {
    let mut args: Vec<String> = ["--format=jsonl", "--progress=yes", "--progress-update-interval=150"].map(String::from).into();
    if server > 0 {
        args.push(format!("--server-id={server}"));
    }
    let (mut result, mut error) = (None, None);
    let send = |phase: &str, value: f64, progress: f64, jitter: f64| {
        _ = app.emit("speedtest", json!({ "phase": phase, "value": value, "progress": progress, "jitter": jitter }));
    };
    let done = run_cli(&args, |v| match st(v, "type").as_str() {
        "testStart" => send("connecting", 0.0, 0.0, 0.0),
        "ping" => {
            let p = &v["ping"];
            send("ping", num(p, "latency"), num(p, "progress"), num(p, "jitter"))
        }
        k @ ("download" | "upload") => send(k, mbps(num(&v[k], "bandwidth")), num(&v[k], "progress"), 0.0),
        "result" => {
            let s = &v["server"];
            result = Some(json!({
                "ping": num(&v["ping"], "latency"), "jitter": num(&v["ping"], "jitter"),
                "download": mbps(num(&v["download"], "bandwidth")), "upload": mbps(num(&v["upload"], "bandwidth")),
                "isp": st(v, "isp"), "server": format!("{} — {}", st(s, "name"), st(s, "location")),
                "url": v.get("result").map(|r| st(r, "url")).filter(|u| !u.is_empty()),
            }));
        }
        "log" if st(v, "level") == "error" => error = Some(st(v, "message")),
        _ => {}
    })?;
    if !done {
        return Err("stopped".into());
    }
    result.ok_or_else(|| match error.unwrap_or_default() {
        e if e.is_empty() => "Le test n'a pas abouti.".into(),
        e if e.to_lowercase().contains("noservers") => "Serveur introuvable. Choisis « Automatique ».".into(),
        e if e.to_lowercase().contains("cannot read") || e.to_lowercase().contains("resolve") => "Pas de connexion à Internet.".into(),
        e => format!("Le test a échoué : {e}"),
    })
}
