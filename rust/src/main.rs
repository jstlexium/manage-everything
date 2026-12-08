// Track Anything en Rust (Tauri 2), PC : assistants à part (Steam, FPS) puis l'app (lib.rs).
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
use track_anything_lib::{fps, wallpaper};

fn main() {
    // Assistant Steam (désabonnement Workshop) : processus à part, sans fenêtre.
    let args: Vec<String> = std::env::args().collect();
    if args.iter().any(|a| a == wallpaper::HELPER_FLAG) {
        return wallpaper::helper_main(&args);
    }
    // Assistant FPS (admin) : compte les images par ETW pour le compteur.
    if args.iter().any(|a| a == fps::HELPER_FLAG) {
        return fps::helper_main(&args);
    }
    track_anything_lib::run();
}
