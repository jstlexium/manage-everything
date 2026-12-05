# Manage Everything — version iPhone (jeux)

App iPhone avec seulement ce qui marche sans PC :

- **Valorant** : boutique (offres du jour, packs, marché nocturne, VP / radianite), casier, carrière (rang, pic, dernières parties), partie en cours (rangs des joueurs).
- **Fortnite** : boutique du jour, compte Epic (V-Bucks, rangs classés, stats).
- **Wuthering Waves** et **Zenless Zone Zero** : bannières en cours et à venir, vidéos de présentation.

Connexions Riot et Epic : sur leurs pages officielles, dans l'app ; elle ne voit jamais le mot de passe.

## Installer l'IPA (sans Mac)

1. Télécharger `ManageEverything.ipa` dans la plus récente des [releases iPhone](https://github.com/jstlexium/manage-everything/releases?q=iPhone&expanded=true) (titre « Manage Everything iPhone … »). Avec une app d'installation d'IPA sur l'iPhone, l'ouvrir directement : les étapes 2 à 4 (PC) ne servent pas.
2. Sur un PC : installer [Sideloadly](https://sideloadly.io) et iTunes (version du site d'Apple, pas celle du Microsoft Store).
3. Brancher l'iPhone, glisser l'IPA dans Sideloadly, mettre son identifiant Apple, *Start*.
4. Sur l'iPhone : *Réglages → Général → VPN et gestion de l'appareil* → faire confiance au profil ; depuis iOS 16, activer aussi *Réglages → Confidentialité et sécurité → Mode développeur*.

Avec un identifiant Apple gratuit, l'app expire au bout de **7 jours** : refaire l'étape 3 (Sideloadly peut le faire tout seul en Wi-Fi).

## Développement

- `App/AppDelegate.swift` : coquille iOS (WKWebView + pont `native` : HTTP sans CORS, fichiers, trousseau, pages de connexion).
- `App/web/` : toute l'interface (HTML/JS).
- Test sur PC : `node ios/dev/server.js` puis http://localhost:8765 (tout sauf les connexions Riot / Epic).
- Compilation : `.github/workflows/ios.yml` (Mac de GitHub, XcodeGen, IPA non signée).
