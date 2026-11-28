namespace AppBureau.Profiles;

/// <summary>
/// Preset fourni avec l'app : un seul, « Jeu ». Il ne connaît pas le matériel de chaque PC :
/// il utilise des règles (« fréquence la plus haute ») plutôt que des valeurs exactes.
/// Les profils, c'est l'utilisateur qui les fait.
/// </summary>
public static class BuiltInPresets
{
    /// <summary>Presets des anciennes versions, retirés des profils au chargement.</summary>
    public static readonly string[] Retired = ["work", "movie", "evening", "eco"];

    public static IEnumerable<Profile> All()
    {
        yield return new Profile
        {
            BuiltInKey = "game",
            IsBuiltIn = true,
            Name = "Jeu",
            Glyph = "",
            Power = new PowerPart { Include = true, PlanGuid = PowerPlans.HighPerformance, PlanName = "High performance" },
            Display = new DisplayPart { Include = true, RefreshRule = 1 },
            Wallpaper = new WallpaperPart { Include = true, Playback = 2 },
        };
    }
}
