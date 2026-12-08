//! Parties Fortnite lues dans les replays que le jeu enregistre sur ce PC (%LOCALAPPDATA%\FortniteGame\Saved\Demos).
//! Port de Games/FortniteReplays.cs : seuls les « événements » du replay (stats de fin de partie, classement) sont lus.
//! Le résumé de chaque partie est gardé dans le cache de l'app C# (même fichier, même format), Fortnite n'en gardant que quelques-uns.

use aes::cipher::{BlockDecrypt, KeyInit, generic_array::GenericArray};
use serde_json::{Value, json};
use std::fs;
use std::io::{Cursor, Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime};

const MAGIC: u32 = 0x1CA2_E27F;
const MAX_MATCHES: usize = 200;

fn local_appdata() -> PathBuf {
    PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_default())
}

fn cache_file() -> PathBuf {
    local_appdata().join(r"ManageEverything\cache\fortnite-matches.json")
}

/// Parties connues, les plus récentes d'abord ; lit au passage les replays terminés pas encore vus.
pub fn replays() -> Value {
    let cache = cache_file();
    let mut matches: Vec<Value> = fs::read_to_string(&cache).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or_default();
    let known: std::collections::HashSet<String> =
        matches.iter().filter_map(|m| m["File"].as_str()).map(str::to_lowercase).collect();
    let mut added = false;
    if let Ok(dir) = fs::read_dir(local_appdata().join(r"FortniteGame\Saved\Demos")) {
        for e in dir.flatten() {
            let name = e.file_name().to_string_lossy().into_owned();
            // Un replay écrit il y a moins de 15 s est peut-être encore en cours d'écriture.
            let settled = e.metadata().and_then(|m| m.modified()).ok()
                .and_then(|t| SystemTime::now().duration_since(t).ok())
                .is_some_and(|d| d > Duration::from_secs(15));
            if !name.to_lowercase().ends_with(".replay") || known.contains(&name.to_lowercase()) || !settled {
                continue;
            }
            if let Some(m) = read(&e.path()) {
                matches.push(m);
                added = true;
            }
        }
    }
    if added {
        // Dates ISO (« 2026-12-05T17:44:33… ») : l'ordre du texte est celui des dates.
        matches.sort_by(|a, b| b["Date"].as_str().unwrap_or("").get(..19).cmp(&a["Date"].as_str().unwrap_or("").get(..19)));
        matches.truncate(MAX_MATCHES);
        if let Some(dir) = cache.parent() {
            _ = fs::create_dir_all(dir);
        }
        _ = fs::write(&cache, serde_json::to_string(&matches).unwrap_or_default());
    }
    Value::Array(matches)
}

/// Une partie au format du cache C# ; None si le replay est illisible, en direct ou sans stats de fin de partie.
fn read(path: &Path) -> Option<Value> {
    let bytes = fs::read(path).ok()?;
    parse(&mut Cursor::new(bytes), &path.file_name()?.to_string_lossy())
}

fn u32le(r: &mut impl Read) -> Option<u32> {
    let mut b = [0; 4];
    r.read_exact(&mut b).ok()?;
    Some(u32::from_le_bytes(b))
}

fn bytes(r: &mut impl Read, n: usize) -> Option<Vec<u8>> {
    let mut b = vec![0; n];
    r.read_exact(&mut b).ok()?;
    Some(b)
}

/// FString Unreal : longueur signée, négative = UTF-16.
fn fstring(r: &mut impl Read) -> Option<String> {
    let len = u32le(r)? as i32;
    if len == 0 {
        return Some(String::new());
    }
    if !(-4096..=4096).contains(&len) {
        return None;
    }
    let s = if len < 0 {
        let b = bytes(r, (-len) as usize * 2)?;
        String::from_utf16_lossy(&b.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).collect::<Vec<_>>())
    } else {
        String::from_utf8_lossy(&bytes(r, len as usize)?).into_owned()
    };
    Some(s.trim_end_matches('\0').to_owned())
}

fn parse(r: &mut Cursor<Vec<u8>>, file: &str) -> Option<Value> {
    if u32le(r)? != MAGIC {
        return None;
    }
    let version = u32le(r)?;
    if version >= 7 {
        // Versions personnalisées : (GUID + int32) × n.
        let n = u32le(r)? as i32;
        if !(0..=64).contains(&n) {
            return None;
        }
        r.seek(SeekFrom::Current(n as i64 * 20)).ok()?;
    }
    let length_ms = u32le(r)?;
    u32le(r)?; // networkVersion
    u32le(r)?; // changelist
    fstring(r)?; // friendlyName
    let live = u32le(r)? != 0;
    let ticks = if version >= 3 { u32le(r)? as u64 | (u32le(r)? as u64) << 32 } else { 0 };
    if version >= 2 {
        u32le(r)?; // isCompressed
    }
    let (mut encrypted, mut key) = (false, vec![]);
    if version >= 6 {
        encrypted = u32le(r)? != 0;
        let n = u32le(r)? as i32;
        if !(0..=64).contains(&n) {
            return None;
        }
        key = bytes(r, n as usize)?;
    }
    if live || (encrypted && key.len() != 32) {
        return None;
    }
    let aes = encrypted.then(|| aes::Aes256::new(GenericArray::from_slice(&key)));

    let total = r.get_ref().len() as u64;
    let (mut match_stats, mut team_stats) = (None, None);
    while r.position() + 8 <= total {
        let kind = u32le(r)?;
        let size = u32le(r)? as i32;
        if size < 0 || r.position() + size as u64 > total {
            break;
        }
        let end = r.position() + size as u64;
        if kind == 3 && version >= 4 {
            fstring(r)?; // id
            let group = fstring(r)?;
            let metadata = fstring(r)?;
            u32le(r)?;
            u32le(r)?;
            let len = u32le(r)? as i32;
            if len >= 0 && r.position() + len as u64 <= end {
                let name = if group == "AthenaReplayBrowserEvents" { metadata } else { group };
                if name == "AthenaMatchStats" || name == "AthenaMatchTeamStats" {
                    let mut data = bytes(r, len as usize)?;
                    if let Some(aes) = &aes {
                        // ECB sans remplissage : une longueur hors bloc rend le replay illisible (comme en C#).
                        if data.len() % 16 != 0 {
                            return None;
                        }
                        for block in data.chunks_exact_mut(16) {
                            aes.decrypt_block(GenericArray::from_mut_slice(block));
                        }
                    }
                    if name == "AthenaMatchStats" { match_stats = Some(data) } else { team_stats = Some(data) }
                }
            }
        }
        r.seek(SeekFrom::Start(end)).ok()?;
    }

    let stats = match_stats.filter(|d| d.len() >= 48)?;
    let field = |i: usize| u32::from_le_bytes(stats[i * 4..i * 4 + 4].try_into().unwrap());
    let accuracy = f32::from_bits(field(1)).clamp(0.0, 1.0) as f64;
    let (placement, players) = match team_stats.filter(|d| d.len() >= 12) {
        Some(t) => (u32::from_le_bytes(t[4..8].try_into().unwrap()), u32::from_le_bytes(t[8..12].try_into().unwrap())),
        None => (0, 0),
    };
    let secs = length_ms / 1000;
    Some(json!({
        "File": file,
        "Date": ue_date(ticks),
        "Duration": format!("{:02}:{:02}:{:02}.{:03}", secs / 3600, secs / 60 % 60, secs % 60, length_ms % 1000),
        "Placement": placement,
        "TotalPlayers": players,
        "Kills": field(3),
        "Assists": field(2),
        "Revives": field(6),
        "DamageDealt": field(4) + field(5),
        "DamageTaken": field(7),
        "DamageToStructures": field(8),
        "Accuracy": accuracy,
        "MaterialsGathered": field(9),
        "MaterialsUsed": field(10),
        "DistanceKm": field(11) as f64 / 100_000.0,
        "Won": placement == 1,
    }))
}

/// DateTime Unreal (ticks de 100 ns depuis l'an 1, heure locale) en ISO sans fuseau, lu comme heure locale.
fn ue_date(ticks: u64) -> String {
    if ticks == 0 {
        return "0001-01-01T00:00:00".into();
    }
    let secs = ticks / 10_000_000;
    // Jours depuis 1970 (l'an 1 est 719 162 jours avant), puis date civile (Howard Hinnant).
    let z = (secs / 86_400) as i64 - 719_162 + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    let y = yoe + era * 400 + i64::from(m <= 2);
    let t = secs % 86_400;
    format!("{y:04}-{m:02}-{d:02}T{:02}:{:02}:{:02}", t / 3600, t / 60 % 60, t % 60)
}

#[cfg(test)]
mod tests {
    #[test]
    fn ue_date_matches_dotnet() {
        // new DateTime(2026, 12, 5, 17, 44, 33).Ticks
        assert_eq!(super::ue_date(639_320_894_730_000_000), "2026-12-05T17:44:33");
        assert_eq!(super::ue_date(0), "0001-01-01T00:00:00");
    }
}

#[cfg(test)]
mod replay_check {
    /// Compare la lecture Rust des replays de ce PC au cache écrit par l'app C# (`cargo test -- --ignored replays_match`).
    #[test]
    #[ignore]
    fn replays_match_csharp_cache() {
        let cache: Vec<serde_json::Value> = serde_json::from_str(&std::fs::read_to_string(super::cache_file()).unwrap()).unwrap();
        let dir = super::local_appdata().join(r"FortniteGame\Saved\Demos");
        let mut checked = 0;
        for c in &cache {
            let path = dir.join(c["File"].as_str().unwrap());
            let Some(m) = super::read(&path) else { continue };
            for k in ["Placement", "TotalPlayers", "Kills", "Assists", "Revives", "DamageDealt", "DamageTaken", "DamageToStructures", "MaterialsGathered", "MaterialsUsed"] {
                assert_eq!(m[k], c[k], "{k} {path:?}");
            }
            assert!((m["Accuracy"].as_f64().unwrap() - c["Accuracy"].as_f64().unwrap()).abs() < 1e-6);
            assert_eq!(&m["Date"].as_str().unwrap()[..19], &c["Date"].as_str().unwrap()[..19]);
            assert_eq!(&m["Duration"].as_str().unwrap()[..8], &c["Duration"].as_str().unwrap()[..8]);
            checked += 1;
        }
        println!("replays vérifiés : {checked}");
        assert!(checked > 0);
    }
}
