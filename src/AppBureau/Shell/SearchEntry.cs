using System.Globalization;

namespace AppBureau.Shell;

/// <summary>
/// Un résultat de la recherche de la barre de titre : une page de l'app
/// (Route) ou une page des Paramètres Windows (SettingsUri).
/// </summary>
public sealed record SearchEntry(
    string Title,
    string Description,
    string Category,
    string Glyph,
    string? Route = null,
    string? SettingsUri = null,
    string Keywords = "")
{
    private static readonly CompareInfo Compare = CultureInfo.GetCultureInfo("fr-FR").CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public override string ToString() => Title;

    /// <summary>Chaque mot tapé doit se retrouver quelque part (accents et casse ignorés).</summary>
    public bool Matches(string query)
    {
        var haystack = $"{Title} {Description} {Category} {Keywords}";
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => Compare.IndexOf(haystack, word, Loose) >= 0);
    }

    /// <summary>
    /// Entrées dans la langue de l'app. En anglais, les mots français restent dans les mots-clés :
    /// « son » comme « sound » trouvent la page.
    /// </summary>
    public static IReadOnlyList<SearchEntry> All => Loc.IsEnglish
        ? _english ??= French.Select(e => e with
        {
            Title = Loc.T(e.Title),
            Description = Loc.T(e.Description),
            Category = Loc.T(e.Category),
            Keywords = $"{Loc.T(e.Keywords)} {e.Keywords} {e.Title} {e.Description}",
        }).ToList()
        : French;

    private static List<SearchEntry>? _english;

    private static readonly IReadOnlyList<SearchEntry> French =
    [
        new("Profils", "Presets Jeu, Bureau, Film… et tes réglages enregistrés", "Page", "\uE77B", "Profiles", Keywords: "preset sauvegarde mode jeu bureau film soirée économie"),
        new("Son", "Sortie, volume général et mélangeur par application", "Page", "", "Sound", Keywords: "audio volume"),
        new("Sortie audio", "Choisir la sortie par défaut de Windows", "Son", "", "Sound", Keywords: "casque haut-parleurs enceintes périphérique"),
        new("Mélangeur", "Volume de chaque application", "Son", "", "Sound", Keywords: "application volume sourdine muet"),

        new("Écran", "Disposition, résolution, fréquence, HDR", "Page", "", "Display", Keywords: "moniteur affichage"),
        new("Résolution", "Définition de chaque écran", "Écran", "", "Display", Keywords: "taille pixels"),
        new("Fréquence de rafraîchissement", "Hz de chaque écran", "Écran", "", "Display", Keywords: "hz taux"),
        new("Luminosité et contraste", "DDC/CI, ou voile logiciel", "Écran", "", "Display", Keywords: "brightness atténuation"),
        new("HDR", "Couleurs et luminosité étendues", "Écran", "", "Display"),
        new("Échelle et orientation", "Taille du texte, paysage ou portrait", "Écran", "", "Display", Keywords: "zoom portrait paysage rotation"),
        new("Écran principal", "Choisir l'écran principal", "Écran", "", "Display", Keywords: "principal"),

        new("Réseau", "Wi-Fi, connexion actuelle et test de débit", "Page", "", "Network", Keywords: "internet"),
        new("Wi-Fi", "Réseaux enregistrés et à proximité", "Réseau", "", "Network", Keywords: "wifi sans fil connexion mot de passe"),
        new("Test de débit", "Speedtest by Ookla : ping, descendant, montant", "Réseau", "", "Network", Keywords: "speedtest vitesse ping débit"),

        new("Fond d'écran", "Bibliothèque Wallpaper Engine", "Page", "", "Wallpaper", Keywords: "wallpaper engine animé"),
        new("Workshop Steam", "Trouver de nouveaux fonds", "Fond d'écran", "", "Wallpaper", Keywords: "steam télécharger abonner"),

        new("Applications", "Programmes en cours, zone de notification, démarrage", "Page", "", "Apps", Keywords: "gestionnaire tâches processus fermer"),
        new("Zone de notification", "Fermer les programmes cachés derrière la flèche", "Applications", "", "Apps", Keywords: "tray icônes cachées quitter"),
        new("Programmes au démarrage", "Activer ou désactiver le lancement à l'ouverture de session", "Applications", "", "Apps", Keywords: "startup démarrage automatique"),
        new("Optimisation", "Profils performance et réseau, avec sauvegarde", "Page", "", "Optimization", Keywords: "optimiser fps latence animations nvidia boost"),
        new("Applications de démarrage de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:startupapps", Keywords: "startup démarrage"),

        new("Jeux", "Boutiques Fortnite et Valorant, bannières Wuthering Waves et Zenless Zone Zero", "Page", "", "Games", Keywords: "jeux games boutique shop"),
        new("Boutique Fortnite", "Toute la boutique du jour, mise à jour à minuit UTC", "Jeux", "", "Games", Keywords: "fortnite shop skins vbucks v-bucks"),
        new("Boutique Valorant", "Tes 4 skins du jour, packs et marché nocturne", "Jeux", "", "Games", Keywords: "valorant riot shop skins vp marché nocturne night market"),
        new("Sauver le monde", "Missions V-Bucks de Fortnite", "Jeux", "", "Games", Keywords: "fortnite stw save the world vbucks missions"),
        new("Wuthering Waves", "Bannières en cours, à venir et version du jeu", "Jeux", "", "Games", Keywords: "wuwa gacha bannière banner convene invocation"),
        new("Zenless Zone Zero", "Bannières en cours, à venir et version du jeu", "Jeux", "", "Games", Keywords: "zzz gacha bannière banner signal search recherche agent w-engine"),

        new("Musique", "Spotify, ou le lecteur intégré YouTube Music", "Page", "", "Music", Keywords: "music spotify youtube lecteur écouter chanson titre playlist"),
        new("Lecteur intégré", "YouTube Music en direct, radio, préchargement", "Musique", "", "Music", Keywords: "youtube music yt-dlp radio file d'attente"),
        new("Spotify", "Piloter Spotify : playlists, titres likés, appareils", "Musique", "", "Music", Keywords: "spotify connect premium playlist"),
        new("Télécharger de la musique", "Titres en m4a dans le dossier Musique, avec pochette", "Musique", "", "Music", Keywords: "download yt-dlp hors ligne mp3 m4a"),

        new("Paramètres son de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:sound", Keywords: "audio"),
        new("Mélangeur de volume de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:apps-volume", Keywords: "audio"),
        new("Paramètres d'affichage de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:display", Keywords: "écran"),
        new("Paramètres réseau de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:network-status", Keywords: "wifi internet"),
        new("Personnalisation de Windows", "Ouvre les Paramètres Windows", "Windows", "", SettingsUri: "ms-settings:personalization-background", Keywords: "fond d'écran"),
    ];
}
