# Contribuer à Track Anything

Merci de ton aide ! Quelques règles pour que tout reste simple.

## Signaler un bug ou proposer une idée

Ouvre une [issue](../../issues/new/choose) avec le modèle qui correspond. Pour un bug, donne ta version de Windows, la version de l'app et les étapes pour le reproduire.

## Proposer du code

1. Fais un fork, puis une branche depuis `main`.
2. Compile avec `cargo build --release` dans `rust/` et teste ta modification dans l'app.
3. Ouvre une pull request qui explique **ce qui change** et **pourquoi**.

Une seule instance de l'app peut tourner à la fois : ferme la version installée avant de lancer ton build.

## Conventions du code

- **Texte de l'interface** : le texte français sert de clé de traduction. Ajoute la traduction anglaise dans `web/i18n.js` (pages PC : `web/pc-i18n.js`) et vérifie avec `node tools/i18n-test.js`.
- **Secrets** : ne mets jamais de jeton, de mot de passe ou de clé personnelle dans le code. Ce qui doit être gardé l'est avec DPAPI dans `%LOCALAPPDATA%\ManageEverything`.
- Garde les modifications petites et ciblées : une PR = un sujet.
