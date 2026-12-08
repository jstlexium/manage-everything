// swift-tools-version:5.3
import PackageDescription

let package = Package(
    name: "tauri-plugin-native",
    platforms: [.macOS(.v10_13), .iOS(.v15)],
    products: [.library(name: "tauri-plugin-native", type: .static, targets: ["tauri-plugin-native"])],
    dependencies: [.package(name: "Tauri", path: "../.tauri/tauri-api")],
    targets: [.target(name: "tauri-plugin-native", dependencies: [.byName(name: "Tauri")], path: "Sources")]
)
