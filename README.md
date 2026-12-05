<div align="center">

<img src="docs/logo.png" width="96" alt="Logo Manage Everything">

# Manage Everything

**Tout ton PC Windows dans une seule app : son, écrans, réseau, fonds d'écran, applications et jeux.**

[![Build](https://github.com/jstlexium/manage-everything/actions/workflows/build.yml/badge.svg)](https://github.com/jstlexium/manage-everything/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/jstlexium/manage-everything?label=t%C3%A9l%C3%A9charger)](https://github.com/jstlexium/manage-everything/releases/latest)
[![Licence MIT](https://img.shields.io/badge/licence-MIT-blue)](LICENSE)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows)
![.NET 9](https://img.shields.io/badge/.NET-9-512BD4?logo=dotnet)
![WinUI 3](https://img.shields.io/badge/WinUI-3-6D5BF0)

[Télécharger](#installation) · [iPhone](#iphone) · [Android](#android) · [Fonctions](#fonctions) · [Compiler](#compiler-depuis-les-sources) · [Signaler un bug](https://github.com/jstlexium/manage-everything/issues/new/choose)

<img src="docs/apercu.png" alt="Aperçu de Manage Everything" width="860">

| 🖥️ Windows | 🤖 Android | 📱 iPhone |
|:---:|:---:|:---:|
| [**ManageEverything-Setup.exe**](https://github.com/jstlexium/manage-everything/releases/latest/download/ManageEverything-Setup.exe) | [**ManageEverything.apk**](https://github.com/jstlexium/manage-everything/releases?q=Android&expanded=true) | [**ManageEverything.ipa**](https://github.com/jstlexium/manage-everything/releases?q=iPhone&expanded=true) |
| App complète | Page Jeux | Page Jeux |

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
| **Jeux** | Fortnite : boutique du jour, V-Bucks, rangs, dernières parties lues dans les replays. Valorant : boutique, casier, carrière et plusieurs comptes. Wuthering Waves : bannières en cours et à venir. |

Et partout : recherche de réglages avec <kbd>Ctrl</kbd>+<kbd>K</kbd>, thème clair ou sombre, interface en français ou en anglais.

## Installation

1. Télécharge [`ManageEverything-Setup.exe`](https://github.com/jstlexium/manage-everything/releases/latest/download/ManageEverything-Setup.exe) (ou va sur la [dernière release](https://github.com/jstlexium/manage-everything/releases/latest)).
2. Lance-le. Pas besoin de droits administrateur : l'app s'installe pour ton compte dans `%LOCALAPPDATA%\Programs\Manage Everything`.

> [!NOTE]
> Le setup n'est pas signé. Windows SmartScreen peut afficher « Windows a protégé votre ordinateur » : clique sur **Informations complémentaires** puis **Exécuter quand même**.

**Configuration requise :** Windows 10 (version 2004 ou plus récente) ou Windows 11, 64 bits. .NET et le Windows App SDK sont fournis avec l'app.

**Outils facultatifs**, installés par l'app via `winget` quand une page en a besoin :
- [Speedtest CLI](https://www.speedtest.net/apps/cli) pour le test de débit ;
- [Wallpaper Engine](https://store.steampowered.com/app/431960/) (Steam) pour les fonds animés.

## iPhone

Version iPhone avec seulement la page **Jeux** (Valorant, Fortnite, Wuthering Waves, Zenless Zone Zero).

1. Ouvrir les [releases iPhone](https://github.com/jstlexium/manage-everything/releases?q=iPhone&expanded=true) et télécharger `ManageEverything.ipa` dans la release.
2. L'ouvrir sur l'iPhone avec ton app d'installation d'IPA. Pas besoin de PC.

Étapes détaillées : [ios/README.md](ios/README.md).

## Android

Même version que l'iPhone (page **Jeux** seulement).

1. Ouvrir les [releases Android](https://github.com/jstlexium/manage-everything/releases?q=Android&expanded=true) et télécharger `ManageEverything.apk` dans la release.
2. L'ouvrir sur le téléphone (autoriser « Installer des apps inconnues » la première fois). Pas besoin de PC.

Étapes détaillées : [android/README.md](android/README.md).

## Compiler depuis les sources

Il faut le [SDK .NET 9](https://dotnet.microsoft.com/download/dotnet/9.0) sur Windows.

```powershell
git clone https://github.com/jstlexium/manage-everything.git
cd manage-everything
dotnet build src/AppBureau/AppBureau.csproj -c Release -p:Platform=x64
```

L'exe se trouve dans `src/AppBureau/bin/x64/Release/net9.0-windows10.0.26100.0/win-x64/ManageEverything.exe`.

> [!IMPORTANT]
> Utilise `dotnet build`, pas `dotnet publish` : `publish` oublie `ManageEverything.pri` (le XAML compilé) et l'app plante au lancement.

Pour fabriquer l'installeur (`dist/ManageEverything-Setup.exe`, avec [Inno Setup 6](https://jrsoftware.org/isinfo.php)) :

```powershell
.\install.ps1 -NoInstall
```

Sans `-NoInstall`, le script installe aussi l'app sur ton PC.

## Tes données

Tout reste sur ton PC, dans `%LOCALAPPDATA%\ManageEverything` : réglages, profils et cache. Les connexions (Epic) sont chiffrées avec DPAPI, liées à ta session Windows. Aucune télémétrie.

## Avertissement

Manage Everything est un projet personnel non officiel. Il n'est ni affilié, ni approuvé, ni soutenu par Riot Games, Epic Games, Kuro Games, Google/YouTube, Valve, Wallpaper Engine ou Ookla. Tous les noms et marques appartiennent à leurs propriétaires.

Certaines fonctions de la page **Jeux** utilisent des API non officielles qui peuvent changer ou cesser de marcher à tout moment. Leur usage peut aller à l'encontre des conditions d'utilisation de ces services : **utilise-les à tes risques**.

## Contribuer

Les issues et les pull requests sont les bienvenues. Lis d'abord [CONTRIBUTING.md](CONTRIBUTING.md).

## Licence

[MIT](LICENSE). Les photos de `src/AppBureau/Assets/Wallpapers` viennent de Wikimedia Commons, sous licence CC0.
