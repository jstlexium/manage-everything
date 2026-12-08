//! Téléphone : ce qui touche le système passe par le plugin natif « native » (Kotlin sur Android, Swift sur iPhone),
//! reprise de l'ancienne app : connexion Riot / Epic dans une vue web, cookies, secrets chiffrés, APK, vidéo, alertes boutique.

use serde_json::Value;
use tauri::plugin::{Builder, PluginHandle, TauriPlugin};
use tauri::{AppHandle, Manager, Wry};


struct Native(PluginHandle<Wry>);

pub fn init() -> TauriPlugin<Wry> {
    Builder::new("native")
        .setup(|app, api| {
            #[cfg(target_os = "android")]
            let handle = api.register_android_plugin("com.jstlexium.manageeverything.games", "NativePlugin")?;
            #[cfg(target_os = "ios")]
            let handle = api.register_ios_plugin(tauri_plugin_native::ios_init)?;
            app.manage(Native(handle));
            Ok(())
        })
        .build()
}

/// Commande du plugin (même nom que l'action du JS), hors du fil async : la connexion peut attendre l'utilisateur.
pub async fn call(app: &AppHandle, action: &str, m: &Value) -> Result<Value, String> {
    let (app, action, m) = (app.clone(), action.to_owned(), m.clone());
    tauri::async_runtime::spawn_blocking(move || {
        app.state::<Native>().0.run_mobile_plugin::<Value>(&action, m).map(|v| v["v"].clone()).map_err(|e| match e {
            tauri::plugin::mobile::PluginInvokeError::InvokeRejected(r) => r.message.unwrap_or_default(),
            e => e.to_string(),
        })
    })
    .await
    .map_err(|e| e.to_string())?
}
