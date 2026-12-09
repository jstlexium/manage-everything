<div align="center">

<img src="docs/logo.png" width="96" alt="Logo Track Anything">

# Track Anything

**Trackers Valorant et Fortnite + tous les réglages de ton PC Windows, dans une seule app.**
Sur PC, Android et iPhone.

[![Release](https://img.shields.io/github/v/release/jstlexium/track-anything?label=t%C3%A9l%C3%A9charger)](https://github.com/jstlexium/track-anything/releases/latest)
[![Licence MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows)
![Rust](https://img.shields.io/badge/Rust-Tauri%202-CE422B?logo=rust)
[![Discord](https://img.shields.io/badge/Discord-rejoindre-5865F2?logo=discord&logoColor=white)](https://discord.gg/u7thkYxHq4)
[![X](https://img.shields.io/badge/X-@trackanyything-000000?logo=x)](https://x.com/trackanyything)

[Télécharger](#installation) · [Fonctions](#fonctions) · [Téléphone](#sur-téléphone) · [iPhone](#iphone) · [Android](#android) · [Compiler](#compiler-depuis-les-sources) · [Signaler un bug](https://github.com/jstlexium/track-anything/issues/new/choose)

<img src="docs/apercu.png" alt="Aperçu de Track Anything" width="860">

| 🖥️ Windows | 🤖 Android | 📱 iPhone |
|:---:|:---:|:---:|
| [**ManageEverything-Setup.exe**](https://github.com/jstlexium/track-anything/releases/latest/download/ManageEverything-Setup.exe) | [**ManageEverything.apk**](https://github.com/jstlexium/track-anything/releases?q=Android&expanded=true) | [**ManageEverything.ipa**](https://github.com/jstlexium/track-anything/releases?q=iPhone&expanded=true) |
| App complète | Valorant + Fortnite | Valorant + Fortnite |

</div>

## Fonctions

| Page | Ce qu'elle fait |
|------|-----------------|
| **Profils** | Enregistre ta config actuelle (son, écrans, fond d'écran, mode d'alimentation, applis à ouvrir) et la réapplique en un clic, aussi depuis l'icône de notification. Preset « Jeu » inclus. |
| **Son** | Mélangeur de volume par application et choix du périphérique de sortie. |
| **Écran** | Résolution, fréquence, HDR, disposition des écrans, luminosité des moniteurs (DDC/CI). |
| **Réseau** | Test de débit (Speedtest d'Ookla), liste et connexion Wi-Fi. |
| **Fond d'écran** | 17 photos libres de droits incluses, tes propres images, et pilotage de Wallpaper Engine (bibliothèque, Workshop, désabonnement groupé). |
| **Applications** | Applis de la zone de notification, programmes et tâches lancés au démarrage. |
| **Optimisation** | Profils Performance et Réseau en un clic, sauvegarde et restauration de tes réglages, compteur de FPS. |
| **Valorant** | Boutique du jour, marché nocturne, packs, casier, carrière (rang, stats par acte, maîtrise des agents), historique des parties avec fiche détaillée, Tracker Live de la partie en cours, plusieurs comptes. |
| **Fortnite** | Boutique du jour, V-Bucks, rangs, Sauver le monde, dernières parties lues dans les replays. |

Et partout :
- **Overlay en jeu** : <kbd>Alt</kbd>+<kbd>T</kbd> affiche le Tracker Live Valorant par-dessus ton jeu (Valorant en « Plein écran fenêtré »).
- **Alertes** : notification (et MP Discord si tu le lies) quand un skin suivi arrive en boutique.
- Recherche de réglages avec <kbd>Ctrl</kbd>+<kbd>K</kbd>, 9 thèmes clairs ou sombres, interface en français ou en anglais.

## Sur téléphone

<p align="center"><img src="docs/mobile.png" alt="Track Anything sur téléphone : boutique Valorant, carrière, boutique Fortnite, réglages" width="860"></p>

Boutiques, casier, carrière et Tracker de Valorant et Fortnite et alertes de skins.

## Installation

1. Télécharge [`ManageEverything-Setup.exe`](https://github.com/jstlexium/track-anything/releases/latest/download/ManageEverything-Setup.exe) (ou va sur la [dernière release](https://github.com/jstlexium/track-anything/releases/latest)).
2. Lance-le. Pas besoin de droits administrateur : l'app s'installe pour ton compte dans `%LOCALAPPDATA%\Programs\Manage Everything`.

> [!NOTE]
> Le setup n'est pas signé. Windows SmartScreen peut afficher « Windows a protégé votre ordinateur » : clique sur **Informations complémentaires** puis **Exécuter quand même**.

**Configuration requise :** Windows 10 (version 2004 ou plus récente) ou Windows 11, 64 bits, avec WebView2 (déjà présent sur Windows 11).

**Outils facultatifs**, installés par l'app via `winget` quand une page en a besoin :
- [Speedtest CLI](https://www.speedtest.net/apps/cli) pour le test de débit ;
- [Wallpaper Engine](https://store.steampowered.com/app/431960/) (Steam) pour les fonds animés.

## iPhone

Version iPhone : Valorant et Fortnite (pas les réglages du PC).

1. Ouvrir les [releases iPhone](https://github.com/jstlexium/track-anything/releases?q=iPhone&expanded=true) et télécharger `ManageEverything.ipa` dans la release.
2. L'ouvrir sur l'iPhone avec ton app d'installation d'IPA. Pas besoin de PC.

## Android

Même version que l'iPhone : Valorant et Fortnite.

1. Ouvrir les [releases Android](https://github.com/jstlexium/track-anything/releases?q=Android&expanded=true) et télécharger `ManageEverything.apk` dans la release.
2. L'ouvrir sur le téléphone (autoriser « Installer des apps inconnues » la première fois). Pas besoin de PC.

## Compiler depuis les sources

Il faut [Rust](https://rustup.rs) sur Windows.

```powershell
git clone https://github.com/jstlexium/track-anything.git
cd track-anything\rust
cargo build --release
```

L'exe se trouve dans `rust/target/release/track-anything.exe`. Pour tester l'interface dans un navigateur : `node tools/web-server.js` puis http://localhost:8765.

### Organisation du dépôt

| Dossier | Contenu |
|---------|---------|
| `web/` | Toute l'interface (HTML/CSS/JS), commune au PC, à Android et à l'iPhone. |
| `rust/` | L'app (Tauri) : `src/` code Rust, `plugins/native/` pont Android/iPhone, `gen/android/` projet Android, `assets/` fonds d'écran, `icons/`. |
| `tools/` | Serveur de test de l'interface, test des traductions. |
| `discord-relay/` | Relais Cloudflare des MP Discord. |
| `installer/` | Script Inno Setup du setup Windows. |
| `announce/` | Captures jointes aux annonces Discord, par version. |
| `docs/` | Logo, captures du README, `nightmarket.json` (lu par l'app : ne pas déplacer). |
| `install.ps1` · `update.ps1` · `announce.ps1` | Compiler + installer · publier une version · annonces Discord. |

Pour fabriquer l'installeur (`dist/ManageEverything-Setup.exe`, avec [Inno Setup 6](https://jrsoftware.org/isinfo.php)) :

```powershell
.\install.ps1 -NoInstall
```

Sans `-NoInstall`, le script installe aussi l'app sur ton PC.

## Tes données

Tout reste sur ton PC, dans `%LOCALAPPDATA%\ManageEverything` : réglages, profils et cache. Les connexions (Epic) sont chiffrées avec DPAPI, liées à ta session Windows. Aucune télémétrie.

## Avertissement

Track Anything est un projet personnel non officiel. Il n'est ni affilié, ni approuvé, ni soutenu par Riot Games, Epic Games, Valve, Wallpaper Engine ou Ookla. Tous les noms et marques appartiennent à leurs propriétaires.

Certaines fonctions Valorant et Fortnite utilisent des API non officielles qui peuvent changer ou cesser de marcher à tout moment. Leur usage peut aller à l'encontre des conditions d'utilisation de ces services : **utilise-les à tes risques**.

## Contribuer

Les issues et les pull requests sont les bienvenues. Lis d'abord [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

[MIT](LICENSE). Les photos de `rust/assets/Wallpapers` viennent de Wikimedia Commons, sous licence CC0.
