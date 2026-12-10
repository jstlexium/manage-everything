// Réglages en jeu : trouve le fichier de config d'un jeu sur ce PC, le sauvegarde, y écrit un profil, le restaure.
// On ne touche qu'aux fichiers que le jeu lit au lancement (jamais au jeu en marche) : rien que l'anti-triche voie.
use serde_json::{json, Value};
use std::{fs, path::PathBuf};

fn env(k: &str) -> PathBuf {
    PathBuf::from(std::env::var(k).unwrap_or_default())
}

/// (exécutables du jeu, format) ; format "ini" = [section] clé=valeur, "kv" = "clé" "valeur" (Valve).
fn game(id: &str) -> Option<(&'static [&'static str], &'static str)> {
    Some(match id {
        "valorant" => (&["VALORANT-Win64-Shipping.exe", "VALORANT.exe"], "ini"),
        "fortnite" => (&["FortniteClient-Win64-Shipping.exe", "FortniteLauncher.exe"], "ini"),
        "apex" => (&["r5apex.exe", "r5apex_dx12.exe"], "kv"),
        _ => return None,
    })
}

/// Fichier de config du jeu sur ce PC (chemins standard, valables sur tout PC Windows).
fn locate(id: &str) -> Option<PathBuf> {
    let p = match id {
        // Un dossier par compte (<puuid>-<région>) ; le dernier compte connecté est dans RiotLocalMachine.ini.
        "valorant" => {
            let cfg = env("LOCALAPPDATA").join(r"VALORANT\Saved\Config");
            let last = fs::read_to_string(cfg.join(r"WindowsClient\RiotLocalMachine.ini")).ok()
                .and_then(|t| t.lines().find_map(|l| l.trim().strip_prefix("LastKnownUser=").map(|v| v.trim().to_lowercase())))
                .filter(|v| !v.is_empty());
            let files: Vec<PathBuf> = fs::read_dir(&cfg).ok()?.flatten()
                .map(|d| d.path().join(r"Windows\RiotUserSettings.ini")).filter(|f| f.is_file()).collect();
            let mine = last.and_then(|u| files.iter().find(|f| f.to_string_lossy().to_lowercase().contains(&format!("\\{u}-"))).cloned());
            mine.or_else(|| files.into_iter().max_by_key(|f| fs::metadata(f).and_then(|m| m.modified()).ok()))?
        }
        "fortnite" => env("LOCALAPPDATA").join(r"FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini"),
        "apex" => env("USERPROFILE").join(r"Saved Games\Respawn\Apex\local\videoconfig.txt"),
        _ => return None,
    };
    p.is_file().then_some(p)
}

fn backup_path(id: &str) -> PathBuf {
    env("LOCALAPPDATA").join(r"ManageEverything\game-settings").join(format!("{id}.orig"))
}

pub(crate) fn running(exes: &[&str]) -> bool {
    use std::os::windows::process::CommandExt;
    let out = std::process::Command::new("tasklist").args(["/NH", "/FO", "CSV"]).creation_flags(0x0800_0000).output();
    let list = out.map(|o| String::from_utf8_lossy(&o.stdout).to_lowercase()).unwrap_or_default();
    exes.iter().any(|e| list.contains(&format!("\"{}\"", e.to_lowercase())))
}

/// État pour la page : fichier trouvé, jeu lancé, sauvegarde d'origine, valeurs actuelles des clés demandées.
pub fn find(id: &str, keys: &[(String, String)]) -> Result<Value, String> {
    let (exes, fmt) = game(id).ok_or("jeu non pris en charge")?;
    let path = locate(id);
    let text = path.as_ref().and_then(|p| fs::read_to_string(p).ok()).unwrap_or_default();
    let values: serde_json::Map<String, Value> = keys.iter()
        .filter_map(|(sec, k)| get(&text, fmt, sec, k).map(|v| (k.clone(), json!(v)))).collect();
    let bak = fs::metadata(backup_path(id)).and_then(|m| m.modified()).ok()
        .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_millis() as u64);
    Ok(json!({ "path": path, "running": running(exes), "backup": bak, "values": values }))
}

/// Écrit chaque [section, clé, valeur] ; garde d'abord une copie du fichier d'origine (une seule fois).
pub fn apply(id: &str, set: &[(String, String, String)]) -> Result<Value, String> {
    let (exes, fmt) = game(id).ok_or("jeu non pris en charge")?;
    if running(exes) {
        return Err("Ferme le jeu d'abord : il réécrit ses réglages en quittant.".into());
    }
    let path = locate(id).ok_or("Fichier de réglages introuvable : lance le jeu une fois, puis réessaie.")?;
    let ok = |s: &str| !s.is_empty() && s.chars().all(|c| c.is_ascii_alphanumeric() || "_.:/ ".contains(c));
    if set.iter().any(|(s, k, v)| !(s.is_empty() || ok(s)) || !ok(k) || v.contains(['\r', '\n', '"'])) {
        return Err("réglage refusé".into());
    }
    let mut text = fs::read_to_string(&path).map_err(|e| e.to_string())?;
    let bak = backup_path(id);
    if !bak.exists() {
        fs::create_dir_all(bak.parent().unwrap()).map_err(|e| e.to_string())?;
        fs::copy(&path, &bak).map_err(|e| e.to_string())?;
    }
    for (sec, k, v) in set {
        text = put(&text, fmt, sec, k, v);
    }
    fs::write(&path, text).map_err(|e| format!("{e} (fichier en lecture seule ?)"))?;
    Ok(json!(set.len()))
}

pub fn restore(id: &str) -> Result<Value, String> {
    let (exes, _) = game(id).ok_or("jeu non pris en charge")?;
    if running(exes) {
        return Err("Ferme le jeu d'abord : il réécrit ses réglages en quittant.".into());
    }
    let path = locate(id).ok_or("Fichier de réglages introuvable.")?;
    fs::copy(backup_path(id), &path).map_err(|_| "Aucune sauvegarde pour ce jeu.")?;
    Ok(json!(true))
}

/// Sensi souris lue sur ce PC, pour le convertisseur (web/sens.js). Fortnite la garde dans le cloud Epic : absente.
pub fn sens() -> Value {
    let val = locate("valorant").and_then(|p| fs::read_to_string(p).ok())
        .and_then(|t| get(&t, "ini", "Settings", "EAresFloatSettingName::MouseSensitivity"));
    // Apex local\settings.cfg : clé sans guillemets, `mouse_sensitivity "0.518499"`.
    let apex = fs::read_to_string(env("USERPROFILE").join(r"Saved Games\Respawn\Apex\local\settings.cfg")).ok()
        .and_then(|t| t.lines().find_map(|l| l.trim().strip_prefix("mouse_sensitivity ")?.split('"').nth(1).map(str::to_string)));
    json!({"valorant": val, "apex": apex})
}

fn nl(text: &str) -> &'static str {
    if text.contains("\r\n") { "\r\n" } else { "\n" }
}

/// Plage de lignes [début, fin) de la section `sec` (en-tête exclu) ; None si absente.
fn section(lines: &[&str], sec: &str) -> Option<(usize, usize)> {
    let head = format!("[{sec}]");
    let start = lines.iter().position(|l| l.trim() == head)? + 1;
    let end = lines[start..].iter().position(|l| l.trim_start().starts_with('[')).map_or(lines.len(), |i| start + i);
    Some((start, end))
}

fn kv_key(line: &str) -> Option<&str> {
    line.trim().strip_prefix('"')?.split('"').next()
}

fn get(text: &str, fmt: &str, sec: &str, key: &str) -> Option<String> {
    let lines: Vec<&str> = text.lines().collect();
    if fmt == "kv" {
        let l = lines.iter().find(|l| kv_key(l) == Some(key))?;
        return l.trim().rsplit('"').nth(1).map(str::to_string);
    }
    let (a, b) = section(&lines, sec)?;
    lines[a..b].iter().find_map(|l| l.strip_prefix(key)?.strip_prefix('=').map(|v| v.trim().to_string()))
}

fn put(text: &str, fmt: &str, sec: &str, key: &str, val: &str) -> String {
    let eol = nl(text);
    let mut lines: Vec<String> = text.lines().map(str::to_string).collect();
    if fmt == "kv" {
        let line = format!("\t\"{key}\"\t\t\"{val}\"");
        match lines.iter().position(|l| kv_key(l) == Some(key)) {
            Some(i) => lines[i] = line,
            None => {
                let end = lines.iter().rposition(|l| l.trim() == "}").unwrap_or(lines.len());
                lines.insert(end, line);
            }
        }
    } else {
        let line = format!("{key}={val}");
        let refs: Vec<&str> = lines.iter().map(String::as_str).collect();
        match section(&refs, sec) {
            Some((a, b)) => match (a..b).find(|&i| lines[i].strip_prefix(key).is_some_and(|r| r.starts_with('='))) {
                Some(i) => lines[i] = line,
                None => {
                    // Après la dernière ligne non vide de la section.
                    let at = (a..b).rev().find(|&i| !lines[i].trim().is_empty()).map_or(a, |i| i + 1);
                    lines.insert(at, line);
                }
            },
            None => {
                lines.push(format!("[{sec}]"));
                lines.push(line);
            }
        }
    }
    lines.join(eol) + eol
}

#[cfg(test)]
mod tests {
    use super::*;

    // Fichiers réels de ce PC (Valorant et Apex installés) : la sensi doit se lire.
    #[test]
    #[ignore]
    fn real_sens() {
        let v = sens();
        println!("{v}");
        assert!(v["valorant"].as_str().and_then(|s| s.parse::<f64>().ok()).is_some());
        assert!(v["apex"].as_str().and_then(|s| s.parse::<f64>().ok()).is_some());
    }

    #[test]
    fn ini_edit() {
        let t = "[A]\r\nx=1\r\n\r\n[B]\r\ny=2\r\n";
        let t = put(t, "ini", "A", "x", "5");
        let t = put(&t, "ini", "A", "z", "6");
        let t = put(&t, "ini", "C", "w", "7");
        assert_eq!(t, "[A]\r\nx=5\r\nz=6\r\n\r\n[B]\r\ny=2\r\n[C]\r\nw=7\r\n");
        assert_eq!(get(&t, "ini", "B", "y").as_deref(), Some("2"));
        assert_eq!(get(&t, "ini", "A", "y"), None);
        // Préfixe : « x » ne doit pas toucher « xy ».
        assert_eq!(put("[A]\nxy=1\n", "ini", "A", "x", "2"), "[A]\nxy=1\nx=2\n");
    }

    /// Lecture seule sur ce PC : `cargo test --lib this_pc -- --ignored --nocapture`.
    #[test]
    #[ignore]
    fn this_pc() {
        let k = |a: &str, b: &str| (a.to_string(), b.to_string());
        println!("{}", find("valorant", &[k("Settings", "EAresIntSettingName::MaterialQuality"), k("Settings", "EAresBoolSettingName::DisableDistortion")]).unwrap());
        println!("{}", find("fortnite", &[k("ScalabilityGroups", "sg.ShadowQuality"), k("D3DRHIPreference", "PreferredFeatureLevel")]).unwrap());
        println!("{}", find("apex", &[k("", "setting.mat_antialias_mode"), k("", "setting.shadow_enable")]).unwrap());
    }

    #[test]
    fn kv_edit() {
        let t = "\"VideoConfig\"\n{\n\t\"setting.a\"\t\t\"1\"\n}\n";
        let t = put(t, "kv", "", "setting.a", "0");
        let t = put(&t, "kv", "", "setting.b", "2");
        assert_eq!(t, "\"VideoConfig\"\n{\n\t\"setting.a\"\t\t\"0\"\n\t\"setting.b\"\t\t\"2\"\n}\n");
        assert_eq!(get(&t, "kv", "", "setting.b").as_deref(), Some("2"));
    }
}
