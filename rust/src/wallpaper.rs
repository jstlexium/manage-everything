// Page Fond d'écran (port de Wallpaper/*.cs) : Wallpaper Engine (bibliothèque, config.json, -control),
// Workshop Steam (recherche, désabonnement par l'API Steam), fonds Windows (IDesktopWallpaper) et photos fournies.
use serde_json::{json, Value};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::Duration;
use tauri::{AppHandle, Manager};
use windows::core::{HSTRING, PCWSTR};
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CLSCTX_ALL, COINIT_APARTMENTTHREADED};
use windows::Win32::System::Registry::{RegGetValueW, HKEY_CURRENT_USER, RRF_RT_REG_DWORD, RRF_RT_REG_SZ};
use windows::Win32::UI::Shell::{DesktopWallpaper, IDesktopWallpaper, DWPOS_FILL};

const NO_WINDOW: u32 = 0x0800_0000;
pub const APP_ID: &str = "431960";

fn reg_str(path: &str, name: &str) -> Option<String> {
    let mut buf = vec![0u16; 1024];
    let mut len = (buf.len() * 2) as u32;
    unsafe { RegGetValueW(HKEY_CURRENT_USER, &HSTRING::from(path), &HSTRING::from(name), RRF_RT_REG_SZ, None, Some(buf.as_mut_ptr().cast()), Some(&mut len)) }
        .ok().ok()?;
    buf.truncate((len as usize / 2).saturating_sub(1));
    Some(String::from_utf16_lossy(&buf))
}
fn reg_dword(path: &str, name: &str) -> Option<u32> {
    let (mut v, mut len) = (0u32, 4u32);
    unsafe { RegGetValueW(HKEY_CURRENT_USER, &HSTRING::from(path), &HSTRING::from(name), RRF_RT_REG_DWORD, None, Some(&mut v as *mut u32 as _), Some(&mut len)) }
        .ok().ok()?;
    Some(v)
}

fn running(name: &str) -> bool {
    Command::new("tasklist").args(["/FI", &format!("IMAGENAME eq {name}.exe"), "/NH"]).creation_flags(NO_WINDOW).output()
        .is_ok_and(|o| String::from_utf8_lossy(&o.stdout).to_lowercase().contains(&format!("{name}.exe")))
}

// ================= Wallpaper Engine =================

/// wallpaper64.exe (ou 32) si Wallpaper Engine est installé.
pub fn find_exe() -> Option<PathBuf> {
    if let Some(p) = reg_str(r"Software\WallpaperEngine", "installPath").map(PathBuf::from).filter(|p| p.is_file()) {
        return Some(p);
    }
    let dir = PathBuf::from(std::env::var("ProgramFiles(x86)").unwrap_or_default()).join(r"Steam\steamapps\common\wallpaper_engine");
    ["wallpaper64.exe", "wallpaper32.exe"].iter().map(|n| dir.join(n)).find(|p| p.is_file())
}

fn we_running() -> bool {
    running("wallpaper64") || running("wallpaper32")
}

fn workshop_dir(exe: &Path) -> PathBuf {
    // Le contenu Workshop vit dans la même bibliothèque Steam que le jeu : steamapps\workshop\content\431960.
    // Sans « .. » : le scope du protocole asset refuse ces chemins.
    let d = exe.parent().unwrap().join(r"..\..\workshop\content").join(APP_ID);
    match std::fs::canonicalize(&d) {
        Ok(p) => PathBuf::from(p.to_string_lossy().trim_start_matches(r"\\?\")),
        Err(_) => d,
    }
}

/// Dossier en minuscules, sans « \ » final : la clé qui relie bibliothèque, config.json, favoris et récents.
fn norm(folder: &str) -> String {
    let p = PathBuf::from(folder.replace('/', "\\"));
    let p = std::path::absolute(&p).unwrap_or(p);
    let s = p.to_string_lossy().trim_end_matches('\\').to_lowercase();
    // absolute() garde les « .. » : on les résout à la main.
    let mut parts: Vec<&str> = vec![];
    for c in s.split('\\') {
        match c {
            ".." => _ = parts.pop(),
            "." => {}
            c => parts.push(c),
        }
    }
    parts.join("\\")
}

fn scan(root: &Path, source: &str, out: &mut Vec<Value>) {
    let Ok(rd) = std::fs::read_dir(root) else { return };
    for e in rd.flatten() {
        let folder = e.path();
        let Ok(text) = std::fs::read_to_string(folder.join("project.json")) else { continue };
        // project.json illisible : on ignore ce dossier.
        let Ok(r) = serde_json::from_str::<Value>(text.trim_start_matches('\u{feff}')) else { continue };
        let name = folder.file_name().unwrap().to_string_lossy().to_string();
        let preview = r["preview"].as_str().map(|p| folder.join(p)).filter(|p| p.is_file());
        out.push(json!({
            "title": r["title"].as_str().unwrap_or(&name).trim(),
            "type": r["type"].as_str().unwrap_or_default().to_lowercase(),
            "folder": folder, "project": folder.join("project.json"), "key": norm(&folder.to_string_lossy()),
            "preview": preview, "source": source,
            "workshopId": (source == "workshop").then_some(name),
        }));
    }
}

/// Tous les fonds : Workshop (abonnements Steam), puis « mes projets » et ceux fournis par défaut.
pub fn library(app: &AppHandle) -> Value {
    let Some(exe) = find_exe() else { return json!({ "installed": false }) };
    let dir = exe.parent().unwrap();
    let ws = workshop_dir(&exe);
    // Aperçus locaux affichés par la page : dossiers autorisés pour le protocole asset.
    for d in [dir.to_path_buf(), ws.clone()] {
        _ = app.asset_protocol_scope().allow_directory(&d, true);
    }
    let mut items = vec![];
    scan(&ws, "workshop", &mut items);
    scan(&dir.join(r"projects\myprojects"), "myprojects", &mut items);
    scan(&dir.join(r"projects\defaultprojects"), "default", &mut items);
    json!({ "installed": true, "items": items, "ready": ready_count(&exe) })
}

/// Fonds Workshop prêts (dossier avec project.json) : change quand Steam finit un téléchargement.
fn ready_count(exe: &Path) -> usize {
    std::fs::read_dir(workshop_dir(exe)).map(|rd| rd.flatten().filter(|e| e.path().join("project.json").is_file()).count()).unwrap_or(0)
}

fn folder_of(file: &str) -> String {
    norm(&Path::new(&file.replace('/', "\\")).parent().map(|p| p.to_string_lossy().to_string()).unwrap_or_default())
}

/// Un favori peut être un id Workshop, un chemin, ou un objet qui contient l'un des deux.
fn collect_keys(e: &Value, into: &mut Vec<String>) {
    match e {
        Value::Number(n) => into.push(n.to_string()),
        Value::String(s) if !s.is_empty() => {
            if s.chars().all(|c| c.is_ascii_digit()) {
                into.push(s.clone());
            } else if s.contains('/') || s.contains('\\') {
                into.push(if Path::new(s).extension().is_some() { folder_of(s) } else { norm(s) });
            }
        }
        Value::Object(o) => o.values().filter(|v| v.is_string() || v.is_number()).for_each(|v| collect_keys(v, into)),
        _ => {}
    }
}

/// Fond actuel par écran, favoris et récents, lus dans config.json ; plus le nombre de fonds Workshop prêts.
pub fn state() -> Value {
    let Some(exe) = find_exe() else { return json!({ "installed": false }) };
    let (mut current, mut favorites, mut recent) = (serde_json::Map::new(), vec![], vec![]);
    // Wallpaper Engine peut être en train d'écrire le fichier : une lecture ratée = état vide ce tour-ci.
    let cfg: Value = std::fs::read_to_string(exe.with_file_name("config.json")).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or_default();
    for user in cfg.as_object().into_iter().flat_map(|o| o.values()) {
        let general = &user["general"];
        let Some(sel) = general["wallpaperconfig"]["selectedwallpapers"].as_object() else { continue };
        for (k, v) in sel {
            if let (Some(i), Some(f)) = (k.strip_prefix("Monitor").or(k.strip_prefix("monitor")).and_then(|n| n.parse::<u32>().ok()), v["file"].as_str()) {
                if !f.is_empty() {
                    current.insert(i.to_string(), json!(folder_of(f)));
                }
            }
        }
        for f in general["browser"]["explore"]["favorites"].as_array().into_iter().flatten() {
            collect_keys(f, &mut favorites);
        }
        // Historique des configurations appliquées, le plus récent en premier.
        for entry in general["wallpaperconfigrecent"].as_array().into_iter().flatten() {
            for m in entry["config"]["selectedwallpapers"].as_object().into_iter().flat_map(|o| o.values()) {
                if let Some(f) = m["file"].as_str().filter(|f| !f.is_empty()) {
                    let k = folder_of(f);
                    if !recent.contains(&k) {
                        recent.push(k);
                    }
                }
            }
        }
        break;
    }
    json!({ "installed": true, "current": current, "favorites": favorites, "recent": recent, "ready": ready_count(&exe),
        "running": we_running(), "monitors": unsafe { windows::Win32::UI::WindowsAndMessaging::GetSystemMetrics(windows::Win32::UI::WindowsAndMessaging::SM_CMONITORS) } })
}

/// Commande à Wallpaper Engine (wallpaper64.exe -control …). Fermé : on le lance d'abord et on lui laisse le temps de démarrer.
pub fn send(args: &[String]) -> Result<Value, String> {
    let exe = find_exe().ok_or("Wallpaper Engine n'est pas installé.")?;
    let dir = exe.parent().unwrap();
    if !we_running() {
        Command::new(&exe).current_dir(dir).spawn().map_err(|e| e.to_string())?;
        for _ in 0..30 {
            if we_running() {
                break;
            }
            std::thread::sleep(Duration::from_millis(250));
        }
        std::thread::sleep(Duration::from_secs(4));
    }
    let mut c = Command::new(&exe).current_dir(dir).arg("-control").args(args).creation_flags(NO_WINDOW).spawn().map_err(|e| e.to_string())?;
    for _ in 0..100 {
        if c.try_wait().ok().flatten().is_some() {
            break;
        }
        std::thread::sleep(Duration::from_millis(100));
    }
    Ok(json!(true))
}

/// Ouvre l'interface de Wallpaper Engine (le relancer quand il tourne affiche sa fenêtre).
pub fn open_app() -> Result<Value, String> {
    let exe = find_exe().ok_or("Wallpaper Engine n'est pas installé.")?;
    Command::new(&exe).current_dir(exe.parent().unwrap()).spawn().map_err(|e| e.to_string())?;
    Ok(json!(true))
}

/// Explorateur sur le dossier d'un fond (seulement un dossier de la bibliothèque).
pub fn open_folder(folder: &str) -> Result<Value, String> {
    let exe = find_exe().ok_or("Wallpaper Engine n'est pas installé.")?;
    let f = norm(folder);
    let roots = [norm(&workshop_dir(&exe).to_string_lossy()), norm(&exe.parent().unwrap().join("projects").to_string_lossy())];
    if !roots.iter().any(|r| f.starts_with(&format!("{r}\\"))) || !Path::new(folder).is_dir() {
        return Err("dossier refusé".into());
    }
    Command::new("explorer.exe").arg(folder).spawn().map_err(|e| e.to_string())?;
    Ok(json!(true))
}

pub fn has_steam() -> bool {
    reg_str(r"Software\Valve\Steam", "SteamExe").is_some_and(|e| Path::new(&e.replace('/', "\\")).is_file())
}

// ================= Workshop (page publique steamcommunity.com, bloc « valve-ssr-data ») =================

pub async fn search(text: &str, sort: &str, kind: Option<&str>, page: u32, english: bool) -> Result<Value, String> {
    let mut q = vec![format!("appid={APP_ID}"), "section=readytouseitems".into(), format!("p={page}")];
    let text = text.trim();
    if !text.is_empty() {
        q.push(format!("searchtext={}", url::form_urlencoded::byte_serialize(text.as_bytes()).collect::<String>()));
    }
    q.push(match sort {
        "popular" => "browsesort=totaluniquesubscribers".into(),
        "recent" => "browsesort=mostrecent".into(),
        "toprated" => "browsesort=toprated".into(),
        "relevance" if !text.is_empty() => "browsesort=textsearch".into(),
        _ => "browsesort=trend&days=7".to_string(),
    });
    if let Some(k) = kind.filter(|k| ["Scene", "Video", "Web"].contains(k)) {
        q.push(format!("requiredtags%5B%5D={k}"));
    }
    // Titres, tags et dates dans la langue de l'app.
    let url = format!("https://steamcommunity.com/workshop/browse/?{}&l={}", q.join("&"), if english { "english" } else { "french" });
    let html = reqwest::Client::new()
        .get(url)
        .header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)")
        .header("Accept-Language", if english { "en-US,en;q=0.9" } else { "fr-FR,fr;q=0.9,en;q=0.8" })
        .timeout(Duration::from_secs(20))
        .send()
        .await
        .and_then(|r| r.error_for_status())
        .map_err(|_| "Le Workshop ne répond pas. Vérifie la connexion puis réessaie.")?
        .text()
        .await
        .map_err(|e| e.to_string())?;
    const CHANGED: &str = "La page du Workshop a changé de format : résultats introuvables.";
    let start = html.find("id=\"valve-ssr-data\"").and_then(|i| html[i..].find('>').map(|j| i + j + 1)).ok_or(CHANGED)?;
    let end = html[start..].find("</script>").map(|j| start + j).ok_or(CHANGED)?;
    let data: Value = serde_json::from_str(&html[start..end]).map_err(|_| CHANGED)?;
    find_results(&data, 0).ok_or_else(|| CHANGED.into())
}

/// Parcourt le JSON (dont les chaînes qui contiennent elles-mêmes du JSON) jusqu'à la liste de résultats.
fn find_results(e: &Value, depth: u32) -> Option<Value> {
    if depth > 40 {
        return None;
    }
    match e {
        Value::Object(o) => {
            if let (Some(Value::Array(res)), Some(total)) = (o.get("results"), o.get("total_count")) {
                if res.first().is_none_or(|r| r.get("publishedfileid").is_some()) {
                    let list: Vec<Value> = res.iter().filter_map(parse_result).collect();
                    let n = |v: &Value| v.as_i64().or_else(|| v.as_str().and_then(|s| s.parse().ok()));
                    return Some(json!({ "results": list, "total": n(total).unwrap_or(list.len() as i64),
                        "pages": o.get("total_pages").and_then(n).unwrap_or(1) }));
                }
            }
            o.values().find_map(|v| find_results(v, depth + 1))
        }
        Value::Array(a) => a.iter().find_map(|v| find_results(v, depth + 1)),
        Value::String(s) if s.len() > 2 && (s.starts_with('{') || s.starts_with('[')) && s.contains("publishedfileid") => {
            serde_json::from_str::<Value>(s).ok().and_then(|v| find_results(&v, depth + 1))
        }
        _ => None,
    }
}

fn as_text(v: &Value) -> Option<String> {
    match v {
        Value::String(s) => Some(s.clone()),
        Value::Number(n) => Some(n.to_string()),
        _ => None,
    }
}

fn html_decode(s: &str) -> String {
    s.replace("&quot;", "\"").replace("&#39;", "'").replace("&lt;", "<").replace("&gt;", ">").replace("&amp;", "&")
}

fn parse_result(r: &Value) -> Option<Value> {
    let id = as_text(&r["publishedfileid"]).filter(|s| !s.is_empty())?;
    let tags: Vec<String> = r["tags"].as_array().into_iter().flatten().filter_map(|t| t["tag"].as_str().map(String::from)).collect();
    let kind = tags.iter().find(|t| ["Scene", "Video", "Web", "Application"].contains(&t.as_str())).map(|t| t.to_lowercase()).unwrap_or_default();
    let num = |k: &str| as_text(&r[k]).and_then(|s| s.parse::<i64>().ok()).unwrap_or(0);
    Some(json!({
        "id": id, "title": html_decode(&as_text(&r["title"]).unwrap_or(id.clone())), "preview": as_text(&r["preview_url"]),
        "type": kind, "subscriptions": num("subscriptions"), "size": num("file_size"), "tags": tags,
    }))
}

/// Lien steam:// fixe (jamais une adresse venue du JS).
pub fn steam_uri(kind: &str, id: &str) -> Result<String, String> {
    if !id.chars().all(|c| c.is_ascii_digit()) {
        return Err("identifiant invalide".into());
    }
    Ok(match kind {
        "file" => format!("steam://url/CommunityFilePage/{id}"),
        "browse" => format!("steam://url/SteamWorkshopPage/{APP_ID}"),
        "store" if has_steam() => format!("steam://store/{APP_ID}"),
        "store" => format!("https://store.steampowered.com/app/{APP_ID}/"),
        _ => return Err("lien inconnu".into()),
    })
}

// ================= Désabonnement (API Steam, dans un processus à part) =================
// Steam associe l'API au processus qui l'ouvre (« En jeu : Wallpaper Engine ») : l'app se relance avec
// --steam-unsubscribe <dossier WE> <fichier résultat> id…, fait le travail et se ferme aussitôt.

pub const HELPER_FLAG: &str = "--steam-unsubscribe";

fn steam_running() -> bool {
    running("steam")
}
fn steam_logged_in() -> bool {
    reg_dword(r"Software\Valve\Steam\ActiveProcess", "ActiveUser").is_some_and(|u| u != 0)
}

/// Lance Steam en arrière-plan (-silent) s'il est fermé, puis attend que le compte soit connecté (2 min max).
fn ensure_steam() -> Result<bool, String> {
    if steam_running() && steam_logged_in() {
        return Ok(true);
    }
    if !steam_running() {
        let exe = reg_str(r"Software\Valve\Steam", "SteamExe").map(|e| e.replace('/', "\\")).filter(|e| Path::new(e).is_file())
            .ok_or("Steam est introuvable sur ce PC.")?;
        Command::new(exe).arg("-silent").spawn().map_err(|e| e.to_string())?;
    }
    for _ in 0..240 {
        std::thread::sleep(Duration::from_millis(500));
        if steam_running() && steam_logged_in() {
            // Connecté : on laisse au client quelques secondes pour ouvrir son canal avec les jeux.
            std::thread::sleep(Duration::from_secs(4));
            return Ok(true);
        }
    }
    Ok(false)
}

fn run_helper(ids: &[String]) -> Result<std::collections::HashMap<String, Option<String>>, String> {
    let exe = find_exe().ok_or("Wallpaper Engine n'est pas installé.")?;
    let file = std::env::temp_dir().join(format!("ta-unsub-{}.txt", std::process::id()));
    let mut c = Command::new(std::env::current_exe().map_err(|e| e.to_string())?)
        .arg(HELPER_FLAG).arg(exe.parent().unwrap()).arg(&file).args(ids)
        // L'API Steam lit l'appid ici (Wallpaper Engine = 431960).
        .env("SteamAppId", APP_ID).env("SteamGameId", APP_ID)
        .creation_flags(NO_WINDOW)
        .spawn()
        .map_err(|_| "Impossible de lancer l'assistant Steam.")?;
    let limit = 30 + ids.len() as u64 * 2;
    for i in 0..limit * 10 {
        if c.try_wait().ok().flatten().is_some() {
            break;
        }
        if i == limit * 10 - 1 {
            _ = c.kill();
        }
        std::thread::sleep(Duration::from_millis(100));
    }
    let text = std::fs::read_to_string(&file).map_err(|_| "L'assistant Steam n'a rien renvoyé.")?;
    _ = std::fs::remove_file(&file);
    let mut out: std::collections::HashMap<String, Option<String>> = ids.iter().map(|i| (i.clone(), Some("Pas de réponse de Steam.".into()))).collect();
    for line in text.lines() {
        let (k, v) = line.split_once('\t').unwrap_or((line, ""));
        if k == "error" {
            return Err(if v.is_empty() { "Erreur Steam.".into() } else { v.into() });
        }
        if out.contains_key(k) {
            out.insert(k.into(), (v != "ok").then(|| v.to_string()));
        }
    }
    Ok(out)
}

/// {ok: [ids], failed: [[id, message]]} ou message d'erreur.
pub fn unsubscribe(ids: Vec<String>) -> Result<Value, String> {
    if !ensure_steam()? {
        return Err("Steam n'est pas prêt : vérifie qu'il est ouvert et connecté à ton compte, puis réessaie.".into());
    }
    let res = match run_helper(&ids) {
        Err(_) if steam_running() => {
            // Steam vient de démarrer et n'accepte pas encore l'API : un second essai un peu plus tard.
            std::thread::sleep(Duration::from_secs(8));
            run_helper(&ids)?
        }
        r => r?,
    };
    let ok: Vec<&String> = res.iter().filter(|r| r.1.is_none()).map(|r| r.0).collect();
    let failed: Vec<(&String, &String)> = res.iter().filter_map(|r| r.1.as_ref().map(|m| (r.0, m))).collect();
    Ok(json!({ "ok": ok, "failed": failed }))
}

/// Côté assistant : appelé par main() quand l'app est lancée avec --steam-unsubscribe.
pub fn helper_main(args: &[String]) {
    let flag = args.iter().position(|a| a == HELPER_FLAG).unwrap();
    let (we_dir, file, ids) = (&args[flag + 1], &args[flag + 2], &args[flag + 3..]);
    let out = match unsafe { helper_work(we_dir, ids) } {
        Ok(lines) => lines,
        Err(e) => format!("error\t{e}\n"),
    };
    _ = std::fs::write(file, out);
}

unsafe fn helper_work(we_dir: &str, ids: &[String]) -> Result<String, String> {
    use libloading::{Library, Symbol};
    let lib = Library::new(Path::new(we_dir).join(r"bin\steam_api64.dll")).map_err(|e| e.to_string())?;
    let sym = |n: &[u8]| -> Result<*const (), String> {
        lib.get::<*const ()>(n).map(|s: Symbol<*const ()>| *s).map_err(|_| format!("steam_api64.dll : {} manquant", String::from_utf8_lossy(n)))
    };
    let mut init_err = "Steam n'est pas lancé, ou n'est pas connecté.".to_string();
    let init_ok = if let Ok(f) = lib.get::<extern "C" fn(*mut u8) -> i32>(b"SteamAPI_InitFlat\0") {
        let mut err = [0u8; 1024];
        let ok = f(err.as_mut_ptr()) == 0;
        let msg = String::from_utf8_lossy(&err[..err.iter().position(|&b| b == 0).unwrap_or(0)]).to_string();
        if !ok && msg.to_lowercase().contains("not running") {
            init_err = "Steam n'est pas lancé : ouvre Steam (connecté à ton compte) puis réessaie.".into();
        } else if !ok && !msg.is_empty() {
            init_err = format!("Steam a refusé : {msg}");
        }
        ok
    } else {
        std::mem::transmute::<*const (), extern "C" fn() -> bool>(sym(b"SteamAPI_Init\0")?)()
    };
    if !init_ok {
        return Err(init_err);
    }
    type Ptr = extern "C" fn() -> *mut std::ffi::c_void;
    let ugc = std::mem::transmute::<_, Ptr>(sym(b"SteamAPI_SteamUGC_v020\0")?)();
    let utils = std::mem::transmute::<_, Ptr>(sym(b"SteamAPI_SteamUtils_v010\0")?)();
    let unsub = std::mem::transmute::<_, extern "C" fn(*mut std::ffi::c_void, u64) -> u64>(sym(b"SteamAPI_ISteamUGC_UnsubscribeItem\0")?);
    let done = std::mem::transmute::<_, extern "C" fn(*mut std::ffi::c_void, u64, *mut bool) -> bool>(sym(b"SteamAPI_ISteamUtils_IsAPICallCompleted\0")?);
    let result = std::mem::transmute::<_, extern "C" fn(*mut std::ffi::c_void, u64, *mut u8, i32, i32, *mut bool) -> bool>(sym(b"SteamAPI_ISteamUtils_GetAPICallResult\0")?);
    let run_cb = std::mem::transmute::<_, extern "C" fn()>(sym(b"SteamAPI_RunCallbacks\0")?);
    let shutdown = std::mem::transmute::<_, extern "C" fn()>(sym(b"SteamAPI_Shutdown\0")?);

    let mut out = String::new();
    let mut pending: Vec<(String, u64)> = vec![];
    for id in ids {
        match id.parse::<u64>() {
            Ok(n) => pending.push((id.clone(), unsub(ugc, n))),
            Err(_) => out += &format!("{id}\tIdentifiant invalide.\n"),
        }
    }
    let deadline = std::time::Instant::now() + Duration::from_secs(20 + ids.len() as u64);
    while !pending.is_empty() && std::time::Instant::now() < deadline {
        run_cb();
        pending.retain(|(id, call)| {
            if *call == 0 {
                out += &format!("{id}\tSteam a refusé la demande.\n");
                return false;
            }
            let mut failed = false;
            if !done(utils, *call, &mut failed) {
                return true;
            }
            // RemoteStorageUnsubscribePublishedFileResult_t (callback 1315) : EResult + id, 16 octets.
            let mut buf = [0u8; 16];
            if failed || !result(utils, *call, buf.as_mut_ptr(), 16, 1315, &mut failed) || failed {
                out += &format!("{id}\tÉchec de l'appel Steam.\n");
            } else {
                let code = i32::from_le_bytes(buf[..4].try_into().unwrap());
                out += &if code == 1 { format!("{id}\tok\n") } else { format!("{id}\tSteam a répondu le code {code}.\n") };
            }
            false
        });
        std::thread::sleep(Duration::from_millis(50));
    }
    for (id, _) in pending {
        out += &format!("{id}\tPas de réponse de Steam.\n");
    }
    shutdown();
    Ok(out)
}

// ================= Fond Windows (sans Wallpaper Engine) =================

fn desktop() -> Result<IDesktopWallpaper, String> {
    unsafe {
        _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        CoCreateInstance(&DesktopWallpaper, None, CLSCTX_ALL).map_err(|e| e.message().to_string())
    }
}

fn builtin_dir(app: &AppHandle) -> PathBuf {
    app.path().resource_dir().unwrap_or_default().join("Wallpapers")
}

/// Photos fournies (manifest.json : file, title, category, author, license, source).
pub fn builtin(app: &AppHandle) -> Value {
    let dir = builtin_dir(app);
    _ = app.asset_protocol_scope().allow_directory(&dir, false);
    let list: Value = std::fs::read_to_string(dir.join("manifest.json")).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or(json!([]));
    json!(list.as_array().into_iter().flatten().filter_map(|e| {
        let path = dir.join(e["file"].as_str()?);
        path.is_file().then(|| json!({ "path": path, "title": e["title"], "category": e["category"], "author": e["author"],
            "license": e["license"], "source": e["source"] }))
    }).collect::<Vec<_>>())
}

/// Écrans de gauche à droite et l'image de chacun ; sans écrans identifiables, le fond commun.
pub fn windows_state(app: &AppHandle) -> Value {
    let mut screens: Vec<(String, i32, i32, String)> = vec![];
    if let Ok(w) = desktop() {
        let n = unsafe { w.GetMonitorDevicePathCount() }.unwrap_or(0);
        for i in 0..n {
            // Windows renvoie parfois des entrées vides en plus des vrais écrans : on les ignore.
            let Ok(id) = (unsafe { w.GetMonitorDevicePathAt(i) }) else { continue };
            let id = unsafe { id.to_string() }.unwrap_or_default();
            if id.is_empty() || screens.iter().any(|s| s.0 == id) {
                continue;
            }
            let h = HSTRING::from(&id);
            let r = unsafe { w.GetMonitorRECT(PCWSTR(h.as_ptr())) }.ok().filter(|r| r.right > r.left);
            let path = unsafe { w.GetWallpaper(PCWSTR(h.as_ptr())) }.ok().and_then(|p| unsafe { p.to_string() }.ok()).unwrap_or_default();
            screens.push((id, r.map_or(i32::MAX, |r| r.left), r.map_or(i as i32, |r| r.top), path));
        }
    }
    screens.sort_by_key(|s| (s.1, s.2));
    let global = if screens.is_empty() {
        let mut buf = [0u16; 520];
        unsafe {
            _ = windows::Win32::UI::WindowsAndMessaging::SystemParametersInfoW(
                windows::Win32::UI::WindowsAndMessaging::SPI_GETDESKWALLPAPER, buf.len() as u32, Some(buf.as_mut_ptr().cast()), Default::default());
        }
        Some(String::from_utf16_lossy(&buf[..buf.iter().position(|&c| c == 0).unwrap_or(0)]))
    } else {
        None
    };
    // Aperçus de l'image actuelle de chaque écran.
    for p in screens.iter().map(|s| s.3.clone()).chain(global.clone()) {
        if Path::new(&p).is_file() {
            _ = app.asset_protocol_scope().allow_file(&p);
        }
    }
    json!({ "screens": screens.iter().map(|s| json!({ "id": s.0, "path": s.3 })).collect::<Vec<_>>(), "global": global })
}

/// Met l'image (photo fournie ou fichier image du PC) sur un écran, ou tous si id est null, en remplissant l'écran.
pub fn set_windows(id: Option<&str>, path: &str) -> Result<Value, String> {
    let p = Path::new(path);
    let ext = p.extension().map(|e| e.to_string_lossy().to_lowercase()).unwrap_or_default();
    if !p.is_file() || !["jpg", "jpeg", "png", "bmp", "webp"].contains(&ext.as_str()) {
        return Err("Image introuvable.".into());
    }
    let w = desktop()?;
    let id = id.map(HSTRING::from);
    unsafe {
        _ = w.SetPosition(DWPOS_FILL);
        w.SetWallpaper(id.as_ref().map_or(PCWSTR::null(), |h| PCWSTR(h.as_ptr())), &HSTRING::from(path))
            .map_err(|e| format!("Impossible d'appliquer le fond : {}", e.message()))?;
    }
    Ok(json!(true))
}

/// Sélecteur de fichier Windows pour « Choisir une image ».
pub fn pick_image() -> Result<Value, String> {
    pick_file("Images", "*.jpg;*.jpeg;*.png;*.bmp;*.webp")
}

/// Boîte « Ouvrir » de Windows ; null si annulée.
pub fn pick_file(name: &str, spec: &str) -> Result<Value, String> {
    use windows::Win32::UI::Shell::{FileOpenDialog, IFileOpenDialog, SIGDN_FILESYSPATH, Common::COMDLG_FILTERSPEC};
    unsafe {
        _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let d: IFileOpenDialog = CoCreateInstance(&FileOpenDialog, None, CLSCTX_ALL).map_err(|e| e.to_string())?;
        let (name, spec) = (HSTRING::from(name), HSTRING::from(spec));
        let filter = [COMDLG_FILTERSPEC { pszName: PCWSTR(name.as_ptr()), pszSpec: PCWSTR(spec.as_ptr()) }];
        _ = d.SetFileTypes(&filter);
        if d.Show(None).is_err() {
            return Ok(Value::Null); // annulé
        }
        let item = d.GetResult().map_err(|e| e.to_string())?;
        let p = item.GetDisplayName(SIGDN_FILESYSPATH).map_err(|e| e.to_string())?;
        let s = p.to_string().unwrap_or_default();
        windows::Win32::System::Com::CoTaskMemFree(Some(p.0 as _));
        Ok(json!(s))
    }
}
