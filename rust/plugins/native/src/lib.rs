//! Lien vers le plugin Swift (ios/Sources/NativePlugin.swift), utilisé par src/mobile.rs de l'app.

#[cfg(target_os = "ios")]
tauri::ios_plugin_binding!(init_plugin_native);

/// Point d'entrée du plugin Swift, à passer à `register_ios_plugin`.
#[cfg(target_os = "ios")]
pub unsafe fn ios_init() -> *const std::ffi::c_void {
    init_plugin_native()
}
