# Contribuer à Manage Everything

Merci de ton aide ! Quelques règles pour que tout reste simple.

## Signaler un bug ou proposer une idée

Ouvre une [issue](../../issues/new/choose) avec le modèle qui correspond. Pour un bug, donne ta version de Windows, la version de l'app et les étapes pour le reproduire.

## Proposer du code

1. Fais un fork, puis une branche depuis `main`.
2. Compile avec `dotnet build src/AppBureau/AppBureau.csproj -c Release -p:Platform=x64` et teste ta modification dans l'app.
3. Ouvre une pull request qui explique **ce qui change** et **pourquoi**.

Une seule instance de l'app peut tourner à la fois : ferme la version installée avant de lancer ton build.

## Conventions du code

- **Texte de l'interface** : le texte français sert de clé de traduction. En XAML, utilise `l:Tr.Text="…"` (ou `Tr.Content`, `Tr.Header`…) ; en C#, `Loc.T("…")`. Ajoute la traduction anglaise dans `Shell/Strings.En.cs` (ou le fichier `*Strings.cs` de la page).
- **Couleurs** : toujours `{ThemeResource …}` en XAML, et `AppTheme.Brush("…")` en C#, pour que les thèmes clair et sombre marchent.
- **Secrets** : ne mets jamais de jeton, de mot de passe ou de clé personnelle dans le code. Ce qui doit être gardé l'est avec DPAPI dans `%LOCALAPPDATA%\ManageEverything`.
- Garde les modifications petites et ciblées : une PR = un sujet.
