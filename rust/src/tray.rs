//! Icône de la zone de notification (port de Shell/TrayIcon.cs) : fermer la fenêtre la range ici, l'app continue
//! (surveillance des boutiques, compteur FPS…). Menu : Ouvrir, profils (appliqués par le JS), Quitter.

use serde_json::Value;
use tauri::menu::{CheckMenuItem, Menu, MenuItem, PredefinedMenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Emitter, Manager};

const ID: &str = "main";

pub fn show(app: &AppHandle) {
    if let Some(w) = app.get_webview_window("main") {
        _ = w.unminimize();
        _ = w.show();
        _ = w.set_focus();
    }
}

fn menu(app: &AppHandle) -> tauri::Result<Menu<tauri::Wry>> {
    let m = Menu::new(app)?;
    m.append(&MenuItem::with_id(app, "open", "Ouvrir Track Anything", true, None::<&str>)?)?;
    // Profils lus dans profiles.json (même fichier que la page Profils), le profil actif coché.
    let store: Value = std::fs::read_to_string(crate::profiles_path()).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or_default();
    let profiles = store["Profiles"].as_array().cloned().unwrap_or_default();
    if !profiles.is_empty() {
        m.append(&PredefinedMenuItem::separator(app)?)?;
        for p in &profiles {
            let id = p["Id"].as_str().unwrap_or_default();
            let name = p["Name"].as_str().filter(|n| !n.trim().is_empty()).unwrap_or("Sans nom");
            let active = store["ActiveId"].as_str() == Some(id);
            m.append(&CheckMenuItem::with_id(app, format!("p:{id}"), name, true, active, None::<&str>)?)?;
        }
    }
    m.append(&PredefinedMenuItem::separator(app)?)?;
    m.append(&MenuItem::with_id(app, "quit", "Quitter", true, None::<&str>)?)?;
    Ok(m)
}

/// Relit les profils (après un enregistrement depuis la page Profils).
pub fn refresh(app: &AppHandle) {
    if let (Some(t), Ok(m)) = (app.tray_by_id(ID), menu(app)) {
        _ = t.set_menu(Some(m));
    }
}

pub fn build(app: &AppHandle) -> tauri::Result<()> {
    let mut b = TrayIconBuilder::with_id(ID)
        .tooltip("Track Anything")
        .menu(&menu(app)?)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, e| match e.id().as_ref() {
            "open" => show(app),
            "quit" => app.exit(0),
            id => {
                if let Some(p) = id.strip_prefix("p:") {
                    _ = app.emit("tray-profile", p);
                }
            }
        })
        .on_tray_icon_event(|t, e| {
            if let TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. } = e {
                show(t.app_handle());
            }
        });
    if let Some(icon) = app.default_window_icon() {
        b = b.icon(icon.clone());
    }
    b.build(app)?;
    Ok(())
}
