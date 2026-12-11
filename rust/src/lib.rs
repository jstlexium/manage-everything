// Track Anything en Rust (Tauri 2) : même page web que l'iPhone / l'APK (web/), même pont « native ».
// Le JS appelle invoke('native', {m: {action, ...}}) ; réponse = valeur, ou erreur = message (comme nativeReply).

#[cfg(mobile)]
mod mobile;
#[cfg(desktop)]
pub mod apps;
#[cfg(desktop)]
pub mod auth;
#[cfg(desktop)]
pub mod display;
#[cfg(desktop)]
pub mod fortnite;
#[cfg(desktop)]
pub mod fps;
#[cfg(desktop)]
pub mod gamecfg;
#[cfg(desktop)]
pub mod network;
#[cfg(desktop)]
pub mod optimize;
#[cfg(desktop)]
pub mod overlay;
#[cfg(desktop)]
pub mod presence;
#[cfg(desktop)]
pub mod reg;
#[cfg(desktop)]
pub mod shopwatch;
#[cfg(desktop)]
pub mod sound;
#[cfg(desktop)]
pub mod tray;
#[cfg(desktop)]
pub mod wallpaper;

use serde_json::{json, Value};
use std::{fs, path::PathBuf, time::SystemTime};
use tauri::{AppHandle, Manager};

fn s<'a>(m: &'a Value, k: &str) -> Option<&'a str> {
    m.get(k).and_then(Value::as_str)
}

/// Fichier de l'app : un seul niveau, dans le dossier de données (pas de « / », pas de « .. »).
fn file(app: &AppHandle, name: &str) -> Result<PathBuf, String> {
    let name = name.replace(['/', '\\'], "_");
    if name.is_empty() || name.starts_with('.') {
        return Err("nom de fichier invalide".into());
    }
    let dir = app.path().app_data_dir().map_err(|e| e.to_string())?;
    fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    Ok(dir.join(name))
}

async fn http(m: &Value) -> Result<Value, String> {
    let client = reqwest::Client::builder()
        .timeout(std::time::Duration::from_secs(30))
        .build()
        .map_err(|e| e.to_string())?;
    let method = reqwest::Method::from_bytes(s(m, "method").unwrap_or("GET").as_bytes()).map_err(|e| e.to_string())?;
    let mut req = client.request(method, s(m, "url").unwrap_or_default());
    if let Some(h) = m.get("headers").and_then(Value::as_object) {
        for (k, v) in h {
            req = req.header(k, v.as_str().unwrap_or_default());
        }
    }
    if let Some(body) = s(m, "body") {
        req = req.body(body.to_owned());
    }
    let r = req.send().await.map_err(|e| format!("réseau : {e}"))?;
    let status = r.status().as_u16();
    let text = r.text().await.map_err(|e| format!("réseau : {e}"))?;
    Ok(json!({ "status": status, "text": text }))
}

/// API locale du Riot Client (chat : amis, présences, messages), port et mot de passe lus dans son lockfile.
/// Seulement /chat/ : le JS n'a pas la main sur le reste du client.
#[cfg(desktop)]
async fn riot_local(m: &Value) -> Result<Value, String> {
    let path = s(m, "path").unwrap_or_default();
    // Chat + jetons du compte ouvert dans le Riot Client (ajout de compte sans la page Riot).
    if !path.starts_with("/chat/") && path != "/entitlements/v1/token" && path != "/riotclient/region-locale" {
        return Err("chemin refusé".into());
    }
    let lockfile = PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_default()).join(r"Riot Games\Riot Client\Config\lockfile");
    let parts: Vec<String> = fs::read_to_string(lockfile).unwrap_or_default().trim().split(':').map(str::to_owned).collect();
    let (Some(port), Some(password)) = (parts.get(2).filter(|_| parts.len() >= 5), parts.get(3)) else {
        return Err("Le Riot Client n'est pas ouvert.".into());
    };
    // Certificat auto-signé du Riot Client, sur 127.0.0.1 seulement.
    let client = reqwest::Client::builder()
        .danger_accept_invalid_certs(true)
        .timeout(std::time::Duration::from_secs(10))
        .build()
        .map_err(|e| e.to_string())?;
    let mut req = client
        .request(if m.get("body").is_some() { reqwest::Method::POST } else { reqwest::Method::GET }, format!("https://127.0.0.1:{port}{path}"))
        .basic_auth("riot", Some(password));
    if let Some(body) = m.get("body") {
        req = req.header("Content-Type", "application/json").body(body.to_string());
    }
    let r = req.send().await.map_err(|_| "Le Riot Client ne répond pas. Ouvre-le puis réessaie.".to_string())?;
    if !r.status().is_success() {
        return Err("Chat Riot indisponible : connecte-toi dans le Riot Client.".into());
    }
    serde_json::from_str(&r.text().await.map_err(|e| e.to_string())?).map_err(|e| e.to_string())
}

/// Secrets (autorisation Epic, cookies Riot par compte) : Gestionnaire d'identification Windows.
#[cfg(desktop)]
fn secret(key: &str) -> Result<keyring::Entry, String> {
    keyring::Entry::new("TrackAnything", key).map_err(|e| e.to_string())
}

/// Windows limite un secret à 2560 octets (1280 caractères UTF-16) : au-delà, la valeur est coupée en
/// morceaux `key#0`, `key#1`… et l'entrée `key` ne garde que "\u{1}N" (nombre de morceaux).
#[cfg(desktop)]
const SECRET_CHUNK: usize = 1200;

#[cfg(desktop)]
fn secret_get(key: &str) -> Result<Option<String>, String> {
    let Ok(v) = secret(key)?.get_password() else { return Ok(None) };
    let Some(n) = v.strip_prefix('\u{1}') else { return Ok(Some(v)) };
    let n: usize = n.parse().map_err(|_| "secret illisible".to_string())?;
    let mut out = String::new();
    for i in 0..n {
        let Ok(part) = secret(&format!("{key}#{i}"))?.get_password() else { return Ok(None) };
        out.push_str(&part);
    }
    Ok(Some(out))
}

#[cfg(desktop)]
fn secret_set(key: &str, value: Option<&str>) -> Result<(), String> {
    // Efface les anciens morceaux (et l'entrée) avant d'écrire.
    if let Ok(v) = secret(key)?.get_password() {
        if let Some(n) = v.strip_prefix('\u{1}').and_then(|n| n.parse::<usize>().ok()) {
            for i in 0..n {
                _ = secret(&format!("{key}#{i}"))?.delete_credential();
            }
        }
    }
    let e = secret(key)?;
    let Some(v) = value else {
        _ = e.delete_credential();
        return Ok(());
    };
    if v.encode_utf16().count() <= SECRET_CHUNK {
        return e.set_password(v).map_err(|e| e.to_string());
    }
    let mut parts: Vec<String> = vec![String::new()];
    let mut len = 0;
    for c in v.chars() {
        if len + c.len_utf16() > SECRET_CHUNK {
            parts.push(String::new());
            len = 0;
        }
        len += c.len_utf16();
        parts.last_mut().unwrap().push(c);
    }
    for (i, p) in parts.iter().enumerate() {
        secret(&format!("{key}#{i}"))?.set_password(p).map_err(|e| e.to_string())?;
    }
    e.set_password(&format!("\u{1}{}", parts.len())).map_err(|e| e.to_string())
}

#[tauri::command]
async fn native(app: AppHandle, m: Value) -> Result<Value, String> {
    let action = s(&m, "action").unwrap_or_default();
    match action {
        "http" => http(&m).await,
        "read" => {
            let f = file(&app, s(&m, "name").unwrap_or_default())?;
            let Ok(text) = fs::read_to_string(&f) else { return Ok(Value::Null) };
            let age = fs::metadata(&f)
                .and_then(|x| x.modified())
                .ok()
                .and_then(|t| SystemTime::now().duration_since(t).ok())
                .map_or(0, |d| d.as_millis() as u64);
            Ok(json!({ "text": text, "age": age }))
        }
        "write" => {
            let f = file(&app, s(&m, "name").unwrap_or_default())?;
            match s(&m, "text") {
                Some(t) => fs::write(&f, t).map_err(|e| e.to_string())?,
                None => _ = fs::remove_file(&f),
            }
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "secretGet" => Ok(secret_get(s(&m, "key").unwrap_or_default())?.map_or(Value::Null, Value::from)),
        #[cfg(desktop)]
        "secretSet" => {
            secret_set(s(&m, "key").unwrap_or_default(), s(&m, "value"))?;
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "open" => {
            let url = s(&m, "url").unwrap_or_default();
            // Seulement des liens web : jamais un chemin ou un programme local.
            if url.starts_with("https://") || url.starts_with("http://") {
                _ = open::that_detached(url);
            }
            Ok(json!(true))
        }
        // Numéro court comme le fichier VERSION et les tags (2.3.0 → v2.3) ; 2.3.1 reste tel quel.
        "version" => {
            let v = app.package_info().version.to_string();
            Ok(json!(v.strip_suffix(".0").filter(|s| s.matches('.').count() == 1).unwrap_or(&v)))
        }
        #[cfg(desktop)]
        "riotLocal" => riot_local(&m).await,
        #[cfg(desktop)]
        "overlay.key" => Ok(json!(overlay::key(&app))),
        #[cfg(desktop)]
        "overlay.setKey" => overlay::set_key(&app, s(&m, "key").unwrap_or_default()).map(|_| json!(true)),
        #[cfg(desktop)]
        "overlay.open" => {
            overlay::open(&app, s(&m, "puuid").unwrap_or_default(), s(&m, "player").unwrap_or_default());
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "overlay.glass" => {
            overlay::glass(&app, m.get("on").and_then(Value::as_bool).unwrap_or(false));
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "overlay.toggle" => {
            overlay::toggle(&app);
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "installSetup" => {
            let url = s(&m, "url").unwrap_or_default();
            // Seulement les releases de l'app : jamais un exécutable venu d'ailleurs.
            if !url.starts_with("https://github.com/jstlexium/track-anything/releases/download/") || !url.ends_with(".exe") {
                return Err("lien de mise à jour refusé".into());
            }
            let r = reqwest::get(url).await.map_err(|e| format!("réseau : {e}"))?;
            if !r.status().is_success() {
                return Err(format!("téléchargement : {}", r.status()));
            }
            let bytes = r.bytes().await.map_err(|e| format!("réseau : {e}"))?;
            let setup = std::env::temp_dir().join("TrackAnything-Setup.exe");
            fs::write(&setup, &bytes).map_err(|e| e.to_string())?;
            // Chemin où le setup installe toujours ; current_exe() peut être l'ancien « Manage Everything », supprimé par le setup.
            let exe = PathBuf::from(std::env::var("LOCALAPPDATA").map_err(|e| e.to_string())?).join(r"Programs\Track Anything\TrackAnything.exe");
            // Setup Inno (même que l'app C#) : il ferme l'app lui-même ; lancé détaché, il relance l'app à la fin.
            use std::os::windows::process::CommandExt;
            std::process::Command::new("cmd")
                .raw_arg(format!("/c start \"\" /wait \"{}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART & start \"\" \"{}\"", setup.display(), exe.display()))
                .creation_flags(0x0800_0000)
                .spawn()
                .map_err(|e| e.to_string())?;
            app.exit(0);
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "presence" => {
            presence::set_rank(s(&m, "game").unwrap_or_default(), s(&m, "text").unwrap_or_default(), s(&m, "icon").unwrap_or_default());
            Ok(json!(true))
        }
        #[cfg(desktop)]
        "installedGames" => Ok(json!(["fortnite"])), // PC : tous les jeux, comme l'app C# ; Valorant ajouté par le JS
        #[cfg(desktop)]
        "video" => Err("video".into()), // le JS ouvre alors YouTube dans le navigateur
        // Favoris en boutique : vérifiés toutes les heures tant que l'app tourne (icône de la zone de notification).
        #[cfg(desktop)]
        "watchShop" => shopwatch::save(&app, s(&m, "game") == Some("fortnite"), s(&m, "data").unwrap_or_default()),
        #[cfg(desktop)]
        "riotAuth" => auth::login(&app, true, !m.get("interactive").and_then(Value::as_bool).unwrap_or(false)).await,
        #[cfg(desktop)]
        "epicLogin" => auth::login(&app, false, false).await,
        #[cfg(desktop)]
        "logout" => auth::logout_epic(&app).await,
        #[cfg(desktop)]
        "riotCookies" => match m.get("set") {
            Some(v) => auth::set_riot_cookies(&app, v.as_str()).await,
            None => auth::riot_cookies(&app).await,
        },
        #[cfg(desktop)]
        "wp.search" => {
            let page = m.get("page").and_then(Value::as_u64).unwrap_or(1) as u32;
            wallpaper::search(s(&m, "text").unwrap_or_default(), s(&m, "sort").unwrap_or_default(), s(&m, "type"), page, s(&m, "lang") == Some("en")).await
        }
        // Pages PC : tout ce qui touche Windows tourne hors du fil de l'interface.
        #[cfg(desktop)]
        a if a.starts_with("net.") || a.starts_with("st.") || a.starts_with("disp.") || a.starts_with("wp.") || a.starts_with("opt.") || a.starts_with("apps.") || a.starts_with("snd.") || a.starts_with("prof.") || a.starts_with("fn.") || a.starts_with("gc.") || a == "settings" => {
            let app = app.clone();
            tauri::async_runtime::spawn_blocking(move || pc(&app, &m)).await.map_err(|e| e.to_string())?
        }
        // Téléphone : ce qui touche le système (connexion, cookies, secrets, APK, vidéo, alertes) passe par le plugin Kotlin / Swift.
        #[cfg(mobile)]
        a @ ("secretGet" | "secretSet" | "open" | "installedGames" | "video" | "watchShop" | "riotAuth" | "epicLogin" | "logout" | "riotCookies" | "installApk" | "legacyStorage") => mobile::call(&app, a, &m).await,
        _ => Err(format!("action inconnue : {action}")),
    }
}

/// Listes de textes envoyées par la page ([[a, b], …]) ; une ligne incomplète ou non textuelle est ignorée.
#[cfg(desktop)]
fn strs(m: &Value, key: &str) -> Vec<Vec<String>> {
    m.get(key).and_then(Value::as_array).into_iter().flatten()
        .filter_map(|r| r.as_array()?.iter().map(|x| x.as_str().map(str::to_string)).collect::<Option<Vec<_>>>())
        .filter(|r| r.len() >= 2).collect()
}

#[cfg(desktop)]
fn pc(app: &AppHandle, m: &Value) -> Result<Value, String> {
    let id = s(m, "id").unwrap_or_default();
    match s(m, "action").unwrap_or_default() {
        "fn.replays" => Ok(fortnite::replays()),
        // Réglages en jeu : keys = [[section, clé]], set = [[section, clé, valeur]] (section vide pour Apex).
        "gc.find" => gamecfg::find(id, &strs(m, "keys").into_iter().map(|v| (v[0].clone(), v[1].clone())).collect::<Vec<_>>()),
        "gc.apply" => gamecfg::apply(id, &strs(m, "set").into_iter().filter(|v| v.len() == 3).map(|v| (v[0].clone(), v[1].clone(), v[2].clone())).collect::<Vec<_>>()),
        "gc.restore" => gamecfg::restore(id),
        "gc.sens" => Ok(gamecfg::sens()),
        "net.connection" => Ok(network::connection()),
        "net.location" => Ok(json!(network::location_allowed())),
        "net.adapters" => Ok(network::adapters()),
        "net.saved" => network::saved(id),
        "net.connected" => network::connected(id),
        "net.connectSaved" => network::connect_saved(id, s(m, "name").unwrap_or_default()),
        "net.disconnect" => network::disconnect(id),
        "net.scan" => network::scan(id),
        "net.connect" => network::connect(s(m, "ssid").unwrap_or_default(), s(m, "password")),
        "disp.list" => Ok(display::list()),
        "disp.mode" => {
            let n = |k: &str| m.get(k).and_then(Value::as_u64).unwrap_or(0) as u32;
            let ok = display::set_mode(id, n("w"), n("h"), n("hz"));
            display::reapply_soft(app);
            Ok(json!(ok))
        }
        "disp.orientation" => {
            let ok = display::set_orientation(id, m.get("o").and_then(Value::as_u64).unwrap_or(0) as u32);
            display::reapply_soft(app);
            Ok(json!(ok))
        }
        "disp.primary" => {
            let ok = display::set_primary(id);
            display::reapply_soft(app);
            Ok(json!(ok))
        }
        "disp.scale" => display::set_scale(id, m.get("percent").and_then(Value::as_u64).unwrap_or(0) as u32).map(Value::from),
        "disp.hdr" => display::set_hdr(id, m.get("on").and_then(Value::as_bool).unwrap_or(false)).map(Value::from),
        "disp.ddcRead" => display::ddc_read(id),
        "disp.ddcWrite" => {
            display::ddc_write(id, m.get("which").and_then(Value::as_u64).unwrap_or(0) as usize, m.get("value").and_then(Value::as_f64).unwrap_or(0.0));
            Ok(json!(true))
        }
        "disp.soft" => {
            display::set_soft(app, id, m.get("value").and_then(Value::as_f64).unwrap_or(100.0));
            Ok(json!(true))
        }
        "wp.library" => Ok(wallpaper::library(app)),
        "wp.state" => Ok(wallpaper::state()),
        // Commandes -control : liste fermée ; « openWallpaper » seulement avec un project.json de la bibliothèque.
        "wp.command" => match s(m, "command").unwrap_or_default() {
            c @ ("play" | "pause" | "stop" | "mute" | "unmute" | "nextWallpaper" | "hideIcons" | "showIcons") => wallpaper::send(&[c.into()]),
            "openWallpaper" => {
                let file = s(m, "file").unwrap_or_default();
                let known = wallpaper::library(app)["items"].as_array().into_iter().flatten().any(|i| i["project"].as_str() == Some(file));
                if !known {
                    return Err("fond inconnu".into());
                }
                let monitor = m.get("monitor").and_then(Value::as_u64).unwrap_or(0).to_string();
                wallpaper::send(&["openWallpaper".into(), "-file".into(), file.into(), "-monitor".into(), monitor])
            }
            _ => Err("commande inconnue".into()),
        },
        "wp.openApp" => wallpaper::open_app(),
        "wp.openFolder" => wallpaper::open_folder(s(m, "folder").unwrap_or_default()),
        "wp.steam" => {
            _ = open::that_detached(wallpaper::steam_uri(s(m, "kind").unwrap_or_default(), id)?);
            Ok(json!(true))
        }
        "wp.hasSteam" => Ok(json!(wallpaper::has_steam())),
        "wp.unsubscribe" => wallpaper::unsubscribe(
            m.get("ids").and_then(Value::as_array).into_iter().flatten().filter_map(|v| v.as_str().map(String::from)).collect(),
        ),
        "wp.builtin" => Ok(wallpaper::builtin(app)),
        "wp.windows" => Ok(wallpaper::windows_state(app)),
        "wp.setWindows" => wallpaper::set_windows(s(m, "id"), s(m, "path").unwrap_or_default()),
        "wp.pick" => wallpaper::pick_image(),
        // Profils : même fichier que l'app C# (%LOCALAPPDATA%\ManageEverything\profiles.json) ; la logique est dans la page.
        "prof.load" => Ok(fs::read_to_string(profiles_path()).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or(Value::Null)),
        "prof.save" => {
            let path = profiles_path();
            fs::create_dir_all(path.parent().unwrap()).map_err(|e| e.to_string())?;
            let tmp = path.with_extension("json.tmp");
            fs::write(&tmp, serde_json::to_vec_pretty(m.get("data").ok_or("data manquant")?).unwrap()).map_err(|e| e.to_string())?;
            fs::rename(&tmp, &path).map_err(|e| e.to_string())?;
            tray::refresh(app);
            Ok(json!(true))
        }
        "prof.power" => {
            let (plans, active) = optimize::power_plans();
            Ok(json!({ "plans": plans, "active": active }))
        }
        "prof.setPower" => Ok(json!(optimize::power_plans().0.iter().any(|p| p == id) && optimize::set_power_plan(id))),
        "prof.pick" => wallpaper::pick_file("Programmes", "*.exe;*.lnk"),
        "prof.launch" => {
            let path = std::path::Path::new(s(m, "path").unwrap_or_default());
            let ext = path.extension().map(|e| e.to_string_lossy().to_lowercase()).unwrap_or_default();
            if !path.is_file() || !(ext == "exe" || ext == "lnk") {
                return Err("introuvable".into());
            }
            if ext == "exe" {
                std::process::Command::new(path).current_dir(path.parent().unwrap()).spawn().map_err(|e| e.to_string())?;
            } else {
                open::that_detached(path).map_err(|e| e.to_string())?;
            }
            Ok(json!(true))
        }
        "snd.state" => sound::state(),
        "snd.peaks" => sound::peaks(),
        "snd.set" => sound::set(s(m, "key").unwrap_or_default(), m.get("volume").and_then(Value::as_f64), m.get("mute").and_then(Value::as_bool)),
        "snd.default" => sound::set_default(id),
        "apps.scan" => Ok(apps::scan()),
        "apps.close" => Ok(json!(apps::request_close(&apps::procs(m.get("procs"))))),
        "apps.kill" => Ok(json!(apps::terminate(&apps::procs(m.get("procs"))).iter().map(|p| json!([p.0, p.1.to_string()])).collect::<Vec<_>>())),
        "apps.killElevated" => Ok(json!(apps::terminate_elevated(&apps::procs(m.get("procs"))))),
        "apps.alive" => Ok(json!(apps::procs(m.get("procs")).into_iter().any(apps::alive))),
        "apps.icon" => Ok(json!(apps::icon(s(m, "path").unwrap_or_default()))),
        "apps.startup" => Ok(apps::startup()),
        "apps.setStartup" => apps::set_startup(id, m.get("enabled").and_then(Value::as_bool).unwrap_or(false)).map(Value::from),
        "apps.openLocation" => apps::open_location(s(m, "path").unwrap_or_default()),
        "apps.taskmgr" => { _ = std::process::Command::new("taskmgr.exe").spawn(); Ok(json!(true)) }
        "opt.load" => Ok(optimize::load()),
        "opt.backup" => optimize::save_backup(s(m, "date").unwrap_or_default()),
        "opt.apply" => optimize::apply_profile(s(m, "profile").unwrap_or_default()),
        "opt.restore" => optimize::restore(),
        "opt.fps" => Ok(json!(if m.get("on").and_then(Value::as_bool).unwrap_or(false) { fps::start(app) } else { fps::stop(app); false })),
        "opt.fpsState" => Ok(json!(fps::running())),
        "st.info" => Ok(network::st_info()),
        "st.install" => Ok(network::st_install()),
        "st.servers" => network::st_servers(),
        "st.run" => network::st_run(app, m.get("server").and_then(Value::as_i64).unwrap_or(0)),
        "st.stop" => {
            network::st_stop();
            Ok(json!(true))
        }
        // Pages de Paramètres Windows : liste fermée, jamais une adresse venue du JS.
        "settings" => {
            let page = match s(m, "page").unwrap_or_default() {
                "network" => "ms-settings:network-status",
                "location" => "ms-settings:privacy-location",
                "display" => "ms-settings:display",
                "volume" => "ms-settings:apps-volume",
                "windows" => "ms-settings:",
                // Recherche : pages des Paramètres Windows de sa liste (seulement ms-settings:, sans autre caractère).
                p if p.starts_with("ms-settings:") && p[12..].chars().all(|c| c.is_ascii_lowercase() || c == '-') => p,
                _ => return Err("page inconnue".into()),
            };
            _ = open::that_detached(page);
            Ok(json!(true))
        }
        a => Err(format!("action inconnue : {a}")),
    }
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let b = tauri::Builder::default();
    #[cfg(desktop)]
    let b = b
        // Deuxième lancement : ramène la fenêtre de l'app déjà ouverte.
        .plugin(tauri_plugin_single_instance::init(|app, _, _| tray::show(app)))
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        .setup(|app| {
            tray::build(app.handle())?;
            shopwatch::start(app.handle().clone());
            overlay::init(app.handle());
            presence::start();
            Ok(())
        })
        // Fermer la fenêtre la range dans la zone de notification ; « Quitter » dans le menu de l'icône arrête l'app.
        .on_window_event(|w, e| {
            if let tauri::WindowEvent::CloseRequested { api, .. } = e {
                if w.label() == "main" {
                    api.prevent_close();
                    _ = w.hide();
                }
                // Overlay : caché, jamais détruit (réapparition immédiate).
                if w.label() == "overlay" {
                    api.prevent_close();
                    overlay::toggle(w.app_handle());
                }
            }
        });
    #[cfg(mobile)]
    let b = b.plugin(mobile::init());
    b.plugin(tauri_plugin_notification::init())
        .invoke_handler(tauri::generate_handler![native])
        .run(tauri::generate_context!())
        .expect("démarrage impossible");
}

#[cfg(desktop)]
pub fn profiles_path() -> PathBuf {
    PathBuf::from(std::env::var("LOCALAPPDATA").unwrap_or_default()).join("ManageEverything").join("profiles.json")
}

#[cfg(all(test, desktop))]
mod tests {
    // Écrit dans le vrai Gestionnaire d'identification (clé de test effacée à la fin).
    #[test]
    fn long_secret_round_trip() {
        let key = "selftest-long-secret";
        let long: String = (0..5000).map(|i| char::from(b'a' + (i % 26) as u8)).chain("é😀".chars()).collect();
        super::secret_set(key, Some(&long)).unwrap();
        assert_eq!(super::secret_get(key).unwrap().as_deref(), Some(long.as_str()));
        super::secret_set(key, Some("court")).unwrap();
        assert_eq!(super::secret_get(key).unwrap().as_deref(), Some("court"));
        super::secret_set(key, None).unwrap();
        assert_eq!(super::secret_get(key).unwrap(), None);
    }
}
