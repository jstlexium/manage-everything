// Overlay en jeu : fenêtre à part (déplaçable, redimensionnable, toujours devant) avec seulement le Tracker Live
// Valorant (web/overlay.html) ; clic sur un pseudo → sa carrière dans la fenêtre principale (action overlay.open).
// Affichée / masquée par un raccourci global (Alt+T par défaut, réglable dans Paramètres).
// Créée cachée au démarrage de l'app (WebView2 prête : apparition immédiate) ; cachée, sa boucle Riot est en pause
// (évènement « ov » → overlay.html). Effet verre (acrylique Windows) ou opaque : bouton de sa barre (overlay.glass).
// Limite : un jeu en plein écran exclusif peut passer devant ; en « fenêtré sans bordure » elle s'affiche toujours.
use tauri::window::{Effect, EffectsBuilder};
use std::sync::Mutex;
use tauri::{AppHandle, Emitter, Manager, PhysicalPosition, PhysicalSize, WebviewUrl, WebviewWindow, WebviewWindowBuilder};
use tauri_plugin_global_shortcut::{GlobalShortcutExt, Shortcut, ShortcutState};

const DEFAULT_KEY: &str = "Alt+T";
const FILE: &str = "overlay-key.txt";
const W: f64 = 1000.0;
const H: f64 = 720.0;


pub fn key(app: &AppHandle) -> String {
    crate::file(app, FILE)
        .ok()
        .and_then(|f| std::fs::read_to_string(f).ok())
        .map(|k| k.trim().to_owned())
        .filter(|k| !k.is_empty())
        .unwrap_or_else(|| DEFAULT_KEY.into())
}

/// Remplace le raccourci (un seul à la fois). L'ancien reste si le nouveau est invalide ou déjà pris par une autre app.
pub fn set_key(app: &AppHandle, key: &str) -> Result<(), String> {
    let new: Shortcut = key.parse().map_err(|_| format!("raccourci invalide : {key}"))?;
    let gs = app.global_shortcut();
    let old: Option<Shortcut> = self::key(app).parse().ok();
    if let Some(old) = old.filter(|o| gs.is_registered(*o)) {
        _ = gs.unregister(old);
    }
    if let Err(e) = gs.on_shortcut(new, on_key) {
        if let Some(old) = old {
            _ = gs.on_shortcut(old, on_key);
        }
        return Err(format!("raccourci déjà pris par une autre app : {e}"));
    }
    std::fs::write(crate::file(app, FILE)?, key).map_err(|e| e.to_string())
}

fn on_key(app: &AppHandle, _: &Shortcut, e: tauri_plugin_global_shortcut::ShortcutEvent) {
    if e.state == ShortcutState::Pressed {
        // Hors du fil de la boucle d'évènements : créer une WebView2 depuis un gestionnaire peut bloquer sous Windows.
        let app = app.clone();
        tauri::async_runtime::spawn(async move { toggle(&app) });
    }
}


/// Au démarrage de l'app : raccourci, puis la fenêtre cachée (hors du fil de démarrage).
pub fn init(app: &AppHandle) {
    let k = key(app);
    if let Ok(s) = k.parse::<Shortcut>() {
        _ = app.global_shortcut().on_shortcut(s, on_key);
    }
    let app = app.clone();
    tauri::async_runtime::spawn(async move { create(&app) });
}

/// Clic sur un pseudo dans l'overlay : la fenêtre principale revient et ouvre son Tracker (pc-shell.js écoute « go »).
/// L'overlay, toujours devant, la couvrirait : caché (le raccourci le ramène).
pub fn open(app: &AppHandle, puuid: &str, player: &str) {
    crate::tray::show(app);
    if app.get_webview_window("overlay").is_some_and(|w| w.is_visible().unwrap_or(false)) {
        toggle(app);
    }
    _ = app.emit_to("main", "go", serde_json::json!({ "puuid": puuid, "player": player }));
}

/// Verre (acrylique : le jeu se voit flouté derrière) ou opaque. Choix gardé par overlay.html (localStorage).
pub fn glass(app: &AppHandle, on: bool) {
    if let Some(w) = app.get_webview_window("overlay") {
        _ = w.set_effects(on.then(|| EffectsBuilder::new().effect(Effect::Acrylic).build()));
    }
}

/// Fenêtre cachée, en haut à droite de l'écran principal.
fn create(app: &AppHandle) -> Option<WebviewWindow> {
    if let Some(w) = app.get_webview_window("overlay") {
        return Some(w);
    }
    let (x, y) = app.primary_monitor().ok().flatten().map_or((40.0, 40.0), |m| {
        let k = m.scale_factor();
        let (p, s) = (m.position().to_logical::<f64>(k), m.size().to_logical::<f64>(k));
        (p.x + (s.width - W - 24.0).max(0.0), p.y + 24.0)
    });
    let w = WebviewWindowBuilder::new(app, "overlay", WebviewUrl::App("overlay.html".into()))
        .title("Track Anything — Tracker Live")
        .inner_size(W, H)
        .min_inner_size(560.0, 320.0)
        .position(x, y)
        .decorations(false) // barre de titre maison (overlay.html)
        .transparent(true) // effet verre (overlay.html)
        .shadow(false)
        .always_on_top(true)
        .visible(false)
        .build()
        .ok()?;
    // Coins arrondis de Windows 11 (l'acrylique du verre remplit sinon un rectangle à angles vifs ; CSS : overlay.html).
    #[cfg(windows)]
    if let Ok(h) = w.hwnd() {
        use windows::Win32::Graphics::Dwm::{DwmSetWindowAttribute, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND};
        let p = DWMWCP_ROUND;
        _ = unsafe {
            DwmSetWindowAttribute(windows::Win32::Foundation::HWND(h.0 as _), DWMWA_WINDOW_CORNER_PREFERENCE, &p as *const _ as _, size_of_val(&p) as u32)
        };
    }
    Some(w)
}

/// Écran (celui de la souris : le jeu la garde chez lui) ou définition changés depuis le dernier affichage
/// (true stretch…) : taille proportionnelle à la hauteur en pixels (1440 = 100 %, comme overlay.html), en haut à droite.
/// Sinon la place et la taille choisies à la main restent.
fn fit(app: &AppHandle, w: &WebviewWindow) {
    static SEEN: Mutex<Option<(PhysicalPosition<i32>, PhysicalSize<u32>)>> = Mutex::new(None);
    let mon = app
        .cursor_position()
        .ok()
        .and_then(|p| app.monitor_from_point(p.x, p.y).ok().flatten())
        .or_else(|| w.current_monitor().ok().flatten());
    let Some(m) = mon else { return };
    let (p, s) = (*m.position(), *m.size());
    let mut seen = SEEN.lock().unwrap();
    if *seen == Some((p, s)) {
        return;
    }
    *seen = Some((p, s));
    let k = (s.height as f64 / 1440.0).clamp(0.55, 1.0);
    let d = m.scale_factor();
    let (ww, wh, gap) = ((W * k * d) as i32, (H * k * d) as i32, (24.0 * d) as i32);
    _ = w.set_size(PhysicalSize::new(ww as u32, wh as u32));
    _ = w.set_position(PhysicalPosition::new(p.x + (s.width as i32 - ww - gap).max(0), p.y + gap));
}

pub fn toggle(app: &AppHandle) {
    let Some(w) = create(app) else { return };
    let show = !w.is_visible().unwrap_or(false);
    if show {
        fit(app, &w);
        _ = w.show();
        _ = w.set_focus();
    } else {
        _ = w.hide();
    }
    _ = app.emit_to("overlay", "ov", show);
}
