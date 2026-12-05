# Manage Everything — version Android (jeux)

Même app que l'iPhone (voir `ios/README.md`) : l'interface est `ios/App/web/`, la coquille Android est
`src/main/java/.../MainActivity.kt` (WebView + pont `native`).

## Installer

1. Sur le téléphone, télécharger `ManageEverything.apk` dans la plus récente des [releases Android](https://github.com/jstlexium/manage-everything/releases?q=Android&expanded=true) (titre « Manage Everything Android … »).
2. L'ouvrir ; Android demande d'autoriser « Installer des apps inconnues » pour le navigateur : accepter, puis *Installer*.
3. Mise à jour : installer le nouvel APK par-dessus (les connexions sont gardées).

## Compilation

`.github/workflows/android.yml` (Ubuntu de GitHub, Gradle), à chaque push qui touche `android/` ou `ios/App/web/`.
APK signé avec la clé des secrets `ANDROID_KEYSTORE` (PKCS12 en base64) et `ANDROID_KEYSTORE_PASSWORD`.
Ne jamais changer cette clé : Android refuserait d'installer les mises à jour par-dessus.
