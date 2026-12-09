// Overlay en jeu : petite fenêtre transparente, toujours devant, traversée par la souris, avec le Tracker Live
// Valorant (web/overlay.html). Ouverte / fermée par un raccourci global (Alt+F par défaut, réglable dans Paramètres).
// Fermée = détruite : rien ne tourne (ni actualisation Riot) tant qu'elle n'est pas affichée.
// Limite : un jeu en plein écran exclusif peut passer devant ; en « fenêtré sans bordure » elle s'affiche toujours.
use tauri::{AppHandle, Manager, WebviewUrl, WebviewWindowBuilder};
use tauri_plugin_global_shortcut::{GlobalShortcutExt, Shortcut, ShortcutState};

const DEFAULT_KEY: &str = "Alt+F";
const FILE: &str = "overlay-key.txt";
const W: f64 = 720.0;
const H: f64 = 620.0;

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

/// Au démarrage de l'app.
pub fn init(app: &AppHandle) {
    let k = key(app);
    if let Ok(s) = k.parse::<Shortcut>() {
        _ = app.global_shortcut().on_shortcut(s, on_key);
    }
}

pub fn toggle(app: &AppHandle) {
    if let Some(w) = app.get_webview_window("overlay") {
        _ = w.destroy();
        return;
    }
    // Écran du jeu = celui de la souris (le jeu la garde chez lui) ; en haut à droite, comme le compteur de FPS.
    let mon = app
        .cursor_position()
        .ok()
        .and_then(|p| app.monitor_from_point(p.x, p.y).ok().flatten())
        .or_else(|| app.primary_monitor().ok().flatten());
    let (x, y) = mon.map_or((40.0, 40.0), |m| {
        let k = m.scale_factor();
        let (p, s) = (m.position().to_logical::<f64>(k), m.size().to_logical::<f64>(k));
        (p.x + s.width - W - 24.0, p.y + 24.0)
    });
    let Ok(w) = WebviewWindowBuilder::new(app, "overlay", WebviewUrl::App("overlay.html".into()))
        .title("Track Anything — overlay")
        .inner_size(W, H)
        .position(x, y)
        .decorations(false)
        .transparent(true)
        .shadow(false)
        .always_on_top(true)
        .skip_taskbar(true)
        .resizable(false)
        .focused(false)
        .focusable(false) // ne vole jamais le focus au jeu
        .build()
    else {
        return;
    };
    _ = w.set_ignore_cursor_events(true); // les clics passent au jeu
}
