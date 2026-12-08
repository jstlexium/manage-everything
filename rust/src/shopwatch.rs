//! Favoris en boutique pendant que l'app tourne (fenêtre fermée = icône de la zone de notification) : toutes les heures,
//! relit la boutique Valorant du compte Riot ouvert (cookies de la fenêtre, comme la reconnexion silencieuse) et celle de
//! Fortnite, puis notification Windows + MP Discord (relais Cloudflare), une fois par offre. Port de android/…/ShopJob.kt.
//! Le JS écrit ce qu'il faut surveiller (compte, favoris, liaison Discord) : action « watchShop ».

use serde_json::{Value, json};
use std::{fs, path::PathBuf, time::Duration};
use tauri::{AppHandle, Manager, Url};
use tauri_plugin_notification::NotificationExt;

const PLATFORM: &str = "eyJwbGF0Zm9ybVR5cGUiOiJQQyIsInBsYXRmb3JtT1MiOiJXaW5kb3dzIiwicGxhdGZvcm1PU1ZlcnNpb24iOiIxMC4wLjE5MDQyLjEuMjU2LjY0Yml0IiwicGxhdGZvcm1DaGlwc2V0IjoiVW5rbm93biJ9";
const VP: &str = "85ad13f7-3d1b-5128-9eb2-7cd8ee0b5741";

fn path(app: &AppHandle, name: &str) -> Option<PathBuf> {
    let dir = app.path().app_data_dir().ok()?;
    _ = fs::create_dir_all(&dir);
    Some(dir.join(name))
}

fn read(app: &AppHandle, name: &str) -> Value {
    path(app, name).and_then(|p| fs::read_to_string(p).ok()).and_then(|t| serde_json::from_str(&t).ok()).unwrap_or(Value::Null)
}

/// Garde ce que le JS demande de surveiller.
pub fn save(app: &AppHandle, fortnite: bool, data: &str) -> Result<Value, String> {
    serde_json::from_str::<Value>(data).map_err(|e| e.to_string())?;
    let p = path(app, if fortnite { "fortnite-watch.json" } else { "shop-watch.json" }).ok_or("dossier de l'app introuvable")?;
    fs::write(p, data).map_err(|e| e.to_string())?;
    Ok(json!(true))
}

/// Première vérification une minute après le lancement, puis toutes les heures.
pub fn start(app: AppHandle) {
    tauri::async_runtime::spawn(async move {
        tokio::time::sleep(Duration::from_secs(60)).await;
        loop {
            _ = fortnite(&app).await;
            _ = valorant(&app).await;
            tokio::time::sleep(Duration::from_secs(3600)).await;
        }
    });
}

/// Une seule notification par clé (offre) : la dernière clé est gardée dans shop-notified.json.
fn first_time(app: &AppHandle, slot: &str, key: &str) -> bool {
    let mut seen = read(app, "shop-notified.json");
    if seen[slot].as_str() == Some(key) {
        return false;
    }
    if !seen.is_object() {
        seen = json!({});
    }
    seen[slot] = json!(key);
    if let Some(p) = path(app, "shop-notified.json") {
        _ = fs::write(p, seen.to_string());
    }
    true
}

fn notify(app: &AppHandle, title: &str, body: &str) {
    _ = app.notification().builder().title(title).body(body).show();
}

fn client() -> Result<reqwest::Client, String> {
    reqwest::Client::builder()
        .timeout(Duration::from_secs(30))
        .redirect(reqwest::redirect::Policy::none())
        .build()
        .map_err(|e| e.to_string())
}

/// POST avec `body`, GET sans ; erreur au-delà de 400.
async fn send(c: &reqwest::Client, url: &str, headers: &[(&str, &str)], body: Option<String>) -> Result<Value, String> {
    let mut r = if body.is_some() { c.post(url) } else { c.get(url) };
    for (k, v) in headers {
        r = r.header(*k, *v);
    }
    if let Some(b) = body {
        r = r.header("Content-Type", "application/json").body(b);
    }
    let res = r.send().await.map_err(|e| e.to_string())?;
    if res.status().as_u16() >= 400 {
        return Err(format!("HTTP {}", res.status()));
    }
    serde_json::from_str(&res.text().await.map_err(|e| e.to_string())?).map_err(|e| e.to_string())
}

/// MP Discord par le relais ; injoignable : la notification suffit.
async fn discord(c: &reqwest::Client, w: &Value, mut body: Value) {
    let Some(token) = w["discordToken"].as_str().filter(|t| !t.is_empty()) else { return };
    body["discordId"] = w["discordId"].clone();
    body["token"] = json!(token);
    _ = send(c, &format!("{}/notify", w["relay"].as_str().unwrap_or_default()), &[], Some(body.to_string())).await;
}

/// Favoris Fortnite (ids de cosmétiques, minuscules) dans la boutique du jour, commune à tous : pas de compte.
async fn fortnite(app: &AppHandle) -> Result<(), String> {
    let w = read(app, "fortnite-watch.json");
    let Some(favs) = w["favorites"].as_object().filter(|f| !f.is_empty()) else { return Ok(()) };
    let c = client()?;
    let shop = send(&c, "https://fortnite-api.com/v2/shop", &[], None).await?;
    let entries = shop["data"]["entries"].as_array().cloned().unwrap_or_default();
    let fav = |i: &Value| favs.get(&i["id"].as_str().unwrap_or_default().to_lowercase()).and_then(Value::as_str).map(str::to_owned);
    let mut ids = vec![];
    let mut hits = vec![];
    for e in &entries {
        let items = e["brItems"].as_array().cloned().unwrap_or_default();
        let mut names: Vec<String> = items.iter().filter_map(fav).collect();
        ids.extend(items.iter().filter(|i| fav(i).is_some()).map(|i| i["id"].as_str().unwrap_or_default().to_lowercase()));
        let mut seen = std::collections::HashSet::new();
        names.retain(|n| seen.insert(n.clone()));
        if !names.is_empty() {
            hits.push(format!("{} · {} V-Bucks", names.join(", "), e["finalPrice"].as_i64().unwrap_or(0)));
        }
    }
    let mut seen = std::collections::HashSet::new();
    hits.retain(|h| seen.insert(h.clone()));
    ids.sort();
    ids.dedup();
    if hits.is_empty() {
        return Ok(());
    }
    let mut sorted = hits.clone();
    sorted.sort();
    let date: String = shop["data"]["date"].as_str().unwrap_or_default().chars().take(10).collect();
    if !first_time(app, "fortnite", &format!("{date}:{sorted:?}")) {
        return Ok(());
    }
    notify(app, "Favori Fortnite en boutique", &hits.join("\n"));
    discord(&c, &w, json!({ "game": "fortnite", "cosmeticIds": ids })).await;
    Ok(())
}

/// Boutique Valorant du compte ouvert : jeton obtenu sans page (/authorize avec les cookies Riot de la fenêtre).
async fn valorant(app: &AppHandle) -> Result<(), String> {
    let w = read(app, "shop-watch.json");
    let Some(favs) = w["favorites"].as_object().filter(|f| !f.is_empty()) else { return Ok(()) };
    let view = app.get_webview_window("main").ok_or("fenêtre absente")?;
    let cookies: Vec<String> = view
        .cookies_for_url(Url::parse("https://auth.riotgames.com").unwrap())
        .map_err(|e| e.to_string())?
        .iter()
        .map(|c| format!("{}={}", c.name(), c.value()))
        .collect();
    if cookies.is_empty() {
        return Ok(());
    }
    let c = client()?;
    let auth = c.get(crate::auth::RIOT_URL).header("Cookie", cookies.join("; ")).send().await.map_err(|e| e.to_string())?;
    let location = auth.headers().get("location").and_then(|v| v.to_str().ok()).unwrap_or_default().to_owned();
    let Some(access) = location.split(['#', '&']).find_map(|p| p.strip_prefix("access_token=")) else { return Ok(()) };
    let puuid = jwt_sub(access).unwrap_or_default();
    if puuid != w["puuid"].as_str().unwrap_or_default() {
        return Ok(()); // autre compte ouvert depuis : sa région n'est pas connue ici
    }

    let bearer = format!("Bearer {access}");
    let ent = send(&c, "https://entitlements.auth.riotgames.com/api/token/v1", &[("Authorization", &bearer)], Some("{}".into())).await?;
    let ent = ent["entitlements_token"].as_str().unwrap_or_default().to_owned();
    let version = w["clientVersion"].as_str().unwrap_or_default();
    let riot = [("Authorization", bearer.as_str()), ("X-Riot-Entitlements-JWT", &ent), ("X-Riot-ClientPlatform", PLATFORM), ("X-Riot-ClientVersion", version)];
    let pd = w["pd"].as_str().unwrap_or_default();
    // v3 (POST) d'abord, v2 (GET) si Riot ne la connaît pas, comme le JS.
    let store = match send(&c, &format!("{pd}/store/v3/storefront/{puuid}"), &riot, Some("{}".into())).await {
        Ok(s) => s,
        Err(_) => send(&c, &format!("{pd}/store/v2/storefront/{puuid}"), &riot, None).await?,
    };

    let item = |o: &Value| {
        o["Rewards"][0]["ItemID"].as_str().filter(|s| !s.is_empty()).or(o["OfferID"].as_str()).unwrap_or_default().to_lowercase()
    };
    let cost = |o: &Value| o[VP].as_i64().unwrap_or(0);
    let panel = &store["SkinsPanelLayout"];
    let mut offers: Vec<(String, i64)> = panel["SingleItemStoreOffers"].as_array().into_iter().flatten().map(|o| (item(o), cost(&o["Cost"]))).collect();
    offers.extend(store["BonusStore"]["BonusStoreOffers"].as_array().into_iter().flatten().map(|o| (item(&o["Offer"]), cost(&o["DiscountCosts"]))));
    let hits: Vec<(String, i64)> = offers.into_iter().filter(|(id, _)| favs.contains_key(id)).collect();
    if hits.is_empty() {
        return Ok(());
    }

    // Une fois par offre : compte, fin des offres du jour arrondie à l'heure, niveaux.
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_secs());
    let ends = now + panel["SingleItemOffersRemainingDurationInSeconds"].as_u64().unwrap_or(0);
    let mut levels: Vec<&str> = hits.iter().map(|(id, _)| id.as_str()).collect();
    levels.sort();
    if !first_time(app, "valorant", &format!("{puuid}:{}:{levels:?}", (ends as f64 / 3600.0).round())) {
        return Ok(());
    }
    let player = w["player"].as_str().unwrap_or_default();
    let text: Vec<String> = hits.iter().map(|(id, price)| format!("{} · {price} VP", favs[id].as_str().unwrap_or_default())).collect();
    notify(app, &format!("Favori en boutique : {}", player.split('#').next().unwrap_or_default()), &text.join("\n"));
    discord(&c, &w, json!({ "player": player, "levelIds": hits.iter().map(|(id, _)| id).collect::<Vec<_>>() })).await;
    Ok(())
}

/// « sub » (puuid) du jeton d'accès (JWT, base64url sans remplissage).
fn jwt_sub(jwt: &str) -> Option<String> {
    let part = jwt.split('.').nth(1)?;
    let table = |c: u8| match c {
        b'A'..=b'Z' => Some(c - b'A'),
        b'a'..=b'z' => Some(c - b'a' + 26),
        b'0'..=b'9' => Some(c - b'0' + 52),
        b'-' | b'+' => Some(62),
        b'_' | b'/' => Some(63),
        _ => None,
    };
    let (mut out, mut acc, mut bits) = (vec![], 0u32, 0);
    for c in part.bytes().filter_map(table) {
        acc = acc << 6 | c as u32;
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((acc >> bits) as u8);
        }
    }
    serde_json::from_slice::<Value>(&out).ok()?["sub"].as_str().map(str::to_owned)
}

#[cfg(test)]
mod tests {
    #[test]
    fn jwt_sub_reads_payload() {
        // {"sub":"abc-123"} en base64url sans remplissage.
        assert_eq!(super::jwt_sub("x.eyJzdWIiOiJhYmMtMTIzIn0.y").as_deref(), Some("abc-123"));
    }
}
