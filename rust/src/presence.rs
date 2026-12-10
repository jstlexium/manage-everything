// Rich Presence Discord : « Joue à Track Anything » tant que l'app tourne (Discord desktop seulement).
// Jeu lancé : logo du jeu + rang (texte et icône envoyés par le JS, set_rank). Valorant : en plus, la présence
// du Riot Client de ce PC (mode, map, score, groupe), comme le voient les amis Riot.
// Protocole IPC : pipe \\.\pipe\discord-ipc-N, trames = opcode u32 LE + longueur u32 LE + JSON.
// Images : URL https directes (Discord les relaie), sauf ICON = Art Asset du Developer Portal.
use serde_json::{json, Value};
use std::{collections::HashMap, fs::File, io::{Read, Write}, sync::Mutex, thread, time::{Duration, SystemTime, UNIX_EPOCH}};

const CLIENT_ID: &str = "1579093133306757173"; // application du bot Track Anything (Developer Portal)
const ICON: &str = "pp_rose"; // clé Art Asset (Developer Portal → Rich Presence → Art Assets)
const ICONS: &str = "https://raw.githubusercontent.com/jstlexium/track-anything/main/web/icons/";
const BUTTON: &str = "https://github.com/jstlexium/track-anything/releases/latest";

// (id donné par le JS à set_rank, nom affiché, exécutables du jeu, logo)
const GAMES: &[(&str, &str, &[&str], &str)] = &[
    ("valorant", "Valorant", &["VALORANT-Win64-Shipping.exe"], "valorant.png"),
    ("fortnite", "Fortnite", &["FortniteClient-Win64-Shipping.exe"], "fortnite.png"),
    ("apex", "Apex Legends", &["r5apex.exe", "r5apex_dx12.exe"], ""),
];

/// Rang par jeu : (texte, URL de l'icône).
static RANKS: Mutex<Option<HashMap<String, (String, String)>>> = Mutex::new(None);

/// Rang affiché avec le jeu (texte vide = effacé).
pub fn set_rank(game: &str, text: &str, icon: &str) {
    let mut r = RANKS.lock().unwrap();
    let r = r.get_or_insert_with(HashMap::new);
    if text.is_empty() { r.remove(game); } else { r.insert(game.into(), (text.into(), icon.into())); }
}

fn rank(game: &str) -> Option<(String, String)> {
    RANKS.lock().unwrap().as_ref()?.get(game).cloned()
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs())
}

/// Activité du moment ; `since` = état en cours (jeu, phase, map) et son début (remis à zéro quand il change).
fn activity(start: u64, since: &mut (String, u64)) -> Value {
    let game = GAMES.iter().find(|g| crate::gamecfg::running(g.2));
    let mut a = json!({"timestamps": {"start": start}, "assets": {"large_image": ICON, "large_text": "Track Anything"},
        "buttons": [{"label": "Track Anything", "url": BUTTON}]});
    let Some(g) = game else {
        since.0.clear();
        return a;
    };
    a["details"] = json!(format!("Sur {}", g.1));
    if !g.3.is_empty() {
        a["assets"] = json!({"large_image": format!("{ICONS}{}", g.3), "large_text": g.1, "small_image": ICON, "small_text": "Track Anything"});
    }
    let r = rank(g.0);
    if let Some((text, icon)) = &r {
        a["state"] = json!(text);
        if !icon.is_empty() { a["assets"]["small_image"] = json!(icon); a["assets"]["small_text"] = json!(text); }
    }
    let mut key = g.0.to_string();
    if g.0 == "valorant" {
        if let (Some(p), Some(c)) = (valorant_presence(), catalog()) {
            key = valorant(&mut a, &p, &c, r.as_ref());
        }
    }
    if since.0 != key { *since = (key, now()); }
    a["timestamps"]["start"] = json!(since.1);
    a
}

// ---- Valorant : présence privée du Riot Client (base64 JSON) + noms et images de valorant-api.com ----

struct Catalog {
    maps: HashMap<String, (String, String)>,   // mapUrl → (nom, image)
    queues: HashMap<String, String>,           // queueId → nom
    tiers: HashMap<i64, (String, String)>,     // rang → (nom, icône)
}

static CATALOG: Mutex<Option<std::sync::Arc<Catalog>>> = Mutex::new(None);

fn get_json(url: &str) -> Option<Value> {
    tauri::async_runtime::block_on(async {
        let t = reqwest::get(url).await.ok()?.text().await.ok()?;
        serde_json::from_str::<Value>(&t).ok()
    })
}

/// Lu une fois (réessayé au tour suivant si hors ligne).
fn catalog() -> Option<std::sync::Arc<Catalog>> {
    if let Some(c) = CATALOG.lock().unwrap().clone() { return Some(c); }
    let api = "https://valorant-api.com/v1";
    let list = |path: &str| get_json(&format!("{api}/{path}?language=fr-FR")).and_then(|v| v["data"].as_array().cloned());
    let maps = list("maps")?.iter().filter_map(|m| Some((m["mapUrl"].as_str()?.into(),
        (m["displayName"].as_str()?.into(), m["splash"].as_str().unwrap_or_default().into())))).collect();
    let queues = list("gamemodes/queues")?.iter().filter_map(|q| Some((q["queueId"].as_str()?.into(), q["displayName"].as_str()?.into()))).collect();
    let tiers = list("competitivetiers")?.last()?["tiers"].as_array()?.iter().filter_map(|t| Some((t["tier"].as_i64()?,
        (title(t["tierName"].as_str()?), t["smallIcon"].as_str().unwrap_or_default().into())))).collect();
    let c = std::sync::Arc::new(Catalog { maps, queues, tiers });
    *CATALOG.lock().unwrap() = Some(c.clone());
    Some(c)
}

/// « DIAMANT 1 » → « Diamant 1 ».
fn title(s: &str) -> String {
    s.split(' ').map(|w| {
        let mut c = w.chars();
        c.next().map_or(String::new(), |f| f.to_uppercase().chain(c.flat_map(char::to_lowercase)).collect())
    }).collect::<Vec<_>>().join(" ")
}

fn b64(s: &str) -> Vec<u8> {
    let val = |c: u8| match c { b'A'..=b'Z' => c - b'A', b'a'..=b'z' => c - b'a' + 26, b'0'..=b'9' => c - b'0' + 52, b'+' | b'-' => 62, _ => 63 };
    let d: Vec<u8> = s.bytes().filter(|c| c.is_ascii_alphanumeric() || b"+/-_".contains(c)).map(val).collect();
    d.chunks(4).flat_map(|q| {
        let n = q.iter().enumerate().fold(0u32, |n, (i, &v)| n | (v as u32) << (18 - 6 * i));
        n.to_be_bytes()[1..q.len()].to_vec()
    }).collect()
}

/// Présence privée Valorant du compte connecté dans le Riot Client.
fn valorant_presence() -> Option<Value> {
    let get = |path: &str| tauri::async_runtime::block_on(crate::riot_local(&json!({"path": path}))).ok();
    let me = get("/chat/v1/session")?["puuid"].as_str()?.to_string();
    let all = get("/chat/v4/presences")?;
    let p = all["presences"].as_array()?.iter().find(|p| p["puuid"] == me.as_str() && p["product"] == "valorant")?;
    serde_json::from_slice(&b64(p["private"].as_str()?)).ok()
}

/// Remplit l'activité depuis la présence ; rend la clé de l'état (phase + map) pour le chrono.
fn valorant(a: &mut Value, p: &Value, c: &Catalog, rank: Option<&(String, String)>) -> String {
    let (m, party, player) = (&p["matchPresenceData"], &p["partyPresenceData"], &p["playerPresenceData"]);
    let phase = m["sessionLoopState"].as_str().unwrap_or("MENUS");
    let queue_id = m["queueId"].as_str().unwrap_or_default();
    let queue = if queue_id.is_empty() && m["provisioningFlow"] == "CustomGame" { "Partie personnalisée".to_string() }
        else { c.queues.get(queue_id).cloned().unwrap_or_else(|| title(queue_id)) };
    let map = c.maps.get(m["matchMap"].as_str().unwrap_or_default());
    // Rang : texte du JS (avec RR) s'il a été lu, sinon celui de la présence.
    let tier = player["competitiveTier"].as_i64().unwrap_or(0);
    if rank.is_none() {
        if let Some((name, icon)) = c.tiers.get(&tier).filter(|_| tier > 0) {
            a["assets"]["small_image"] = json!(icon);
            a["assets"]["small_text"] = json!(name);
        }
    }
    let (size, max) = (party["partySize"].as_i64().unwrap_or(1), party["maxPartySize"].as_i64().unwrap_or(5));
    if size > 1 { a["party"] = json!({"id": party["partyId"], "size": [size, max]}); }
    match phase {
        "INGAME" | "PREGAME" => {
            if let Some((name, img)) = map {
                a["assets"]["large_image"] = json!(img);
                a["assets"]["large_text"] = json!(name);
            }
            let map_name = map.map_or("", |m| m.0.as_str());
            if phase == "PREGAME" {
                a["details"] = json!(format!("{queue} · Choix de l'agent"));
                a["state"] = json!(map_name);
            } else {
                a["details"] = json!(if map_name.is_empty() { queue.clone() } else { format!("{queue} · {map_name}") });
                let (us, them) = (party["partyOwnerMatchScoreAllyTeam"].as_i64(), party["partyOwnerMatchScoreEnemyTeam"].as_i64());
                if let (Some(us), Some(them), true) = (us, them, m["gameScoreType"] == "Rounds") {
                    a["state"] = json!(format!("{us} - {them} · manche {}", us + them + 1));
                }
            }
        }
        _ => {
            a["details"] = json!(if party["partyState"] == "MATCHMAKING" { format!("Recherche · {queue}") } else { "Dans les menus".into() });
            if size > 1 && a.get("state").is_none() { a["state"] = json!("En groupe"); }
        }
    }
    format!("valorant:{phase}:{}", m["matchMap"].as_str().unwrap_or_default())
}

fn send(p: &mut File, op: u32, v: &Value) -> std::io::Result<()> {
    let body = v.to_string();
    let mut f = Vec::with_capacity(8 + body.len());
    f.extend(op.to_le_bytes());
    f.extend((body.len() as u32).to_le_bytes());
    f.extend(body.as_bytes());
    p.write_all(&f)
}

fn recv(p: &mut File) -> std::io::Result<Value> {
    let mut h = [0u8; 8];
    p.read_exact(&mut h)?;
    let mut body = vec![0u8; u32::from_le_bytes(h[4..8].try_into().unwrap()) as usize];
    p.read_exact(&mut body)?;
    Ok(serde_json::from_slice(&body).unwrap_or_default())
}

fn session(start: u64) -> std::io::Result<()> {
    let mut p = (0..10)
        .find_map(|i| File::options().read(true).write(true).open(format!(r"\\.\pipe\discord-ipc-{i}")).ok())
        .ok_or(std::io::ErrorKind::NotFound)?;
    send(&mut p, 0, &json!({"v": 1, "client_id": CLIENT_ID}))?;
    recv(&mut p)?; // READY
    let mut since = (String::new(), 0);
    // Renvoyée toutes les 10 s (limite Discord : 5 / 20 s) pour suivre le jeu et le score ; une écriture ratée = Discord fermé.
    // Le pipe reste ouvert : sa fermeture efface l'activité.
    for nonce in 1u64.. {
        send(&mut p, 1, &json!({"cmd": "SET_ACTIVITY", "nonce": nonce.to_string(), "args": {
            "pid": std::process::id(), "activity": activity(start, &mut since)
        }}))?;
        let r = recv(&mut p)?;
        if r["evt"] == "ERROR" {
            return Err(std::io::Error::other(r["data"].to_string()));
        }
        thread::sleep(Duration::from_secs(10));
    }
    Ok(())
}

pub fn start() {
    let start = now();
    thread::spawn(move || loop {
        _ = session(start);
        thread::sleep(Duration::from_secs(20)); // Discord fermé ou relancé : on réessaie.
    });
}

#[cfg(test)]
mod tests {
    // Aucun jeu de la liste lancé : activité de base ; le rang n'apparaît qu'avec un jeu.
    #[test]
    fn base64_decode() {
        assert_eq!(super::b64("TWFu"), b"Man");
        assert_eq!(super::b64("TWE="), b"Ma");
        assert_eq!(super::b64("eyJhIjoxfQ=="), br#"{"a":1}"#);
    }

    // Présence réelle lue le 2026-12-10 (Compétition sur Infinity, 11-6, Diamant 1).
    #[test]
    fn valorant_ingame() {
        use serde_json::json;
        let p = json!({"matchPresenceData": {"gameScoreType": "Rounds", "matchMap": "/Game/Maps/Infinity/Infinity", "provisioningFlow": "Matchmaking", "queueId": "competitive", "sessionLoopState": "INGAME"},
            "partyPresenceData": {"partyOwnerMatchScoreAllyTeam": 11, "partyOwnerMatchScoreEnemyTeam": 6, "partySize": 1, "maxPartySize": 5, "partyState": "DEFAULT"},
            "playerPresenceData": {"competitiveTier": 18}});
        let c = super::Catalog {
            maps: [("/Game/Maps/Infinity/Infinity".to_string(), ("Abyss".to_string(), "https://x/splash.png".to_string()))].into(),
            queues: [("competitive".to_string(), "Compétition".to_string())].into(),
            tiers: [(18, ("Diamant 1".to_string(), "https://x/18.png".to_string()))].into(),
        };
        let mut a = json!({"assets": {}});
        let key = super::valorant(&mut a, &p, &c, None);
        assert_eq!(a["details"], "Compétition · Abyss");
        assert_eq!(a["state"], "11 - 6 · manche 18");
        assert_eq!(a["assets"]["large_image"], "https://x/splash.png");
        assert_eq!(a["assets"]["small_text"], "Diamant 1");
        assert!(a.get("party").is_none());
        assert_eq!(key, "valorant:INGAME:/Game/Maps/Infinity/Infinity");
        assert_eq!(super::title("DIAMANT 1"), "Diamant 1");
    }

    // Riot Client + Valorant ouverts : présence et catalogue réels.
    #[test]
    #[ignore]
    fn valorant_real() {
        let p = super::valorant_presence().expect("présence");
        let c = super::catalog().expect("catalogue");
        let mut a = serde_json::json!({"assets": {}});
        super::valorant(&mut a, &p, &c, None);
        println!("{a}");
    }

    #[test]
    fn idle_activity() {
        super::set_rank("valorant", "Ascendant 2 · 45 RR", "");
        let a = super::activity(7, &mut (String::new(), 0));
        if a.get("details").is_none() {
            assert_eq!(a["timestamps"]["start"], 7);
            assert!(a.get("state").is_none());
        }
    }

    // Discord doit tourner : la session tient (pas d'erreur) 5 s, l'activité doit apparaître.
    #[test]
    #[ignore]
    fn live() {
        let h = std::thread::spawn(|| super::session(1));
        std::thread::sleep(std::time::Duration::from_secs(5));
        assert!(!h.is_finished(), "{:?}", h.join().unwrap());
    }
}
