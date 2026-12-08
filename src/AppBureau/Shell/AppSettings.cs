using System.Text.Json;

namespace AppBureau.Shell;

/// <summary>
/// Préférences de l'utilisateur (thème, langue), gardées entre deux lancements dans
/// %LOCALAPPDATA%\ManageEverything\settings.json.
/// </summary>
public sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "settings.json");

    /// <summary>« Dark » ou « Light ».</summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>Thème de couleurs choisi (identifiant de <see cref="AppPalettes"/>) ; vide = selon <see cref="Theme"/>.</summary>
    public string Palette { get; set; } = "";

    /// <summary>« fr » ou « en ».</summary>
    public string Language { get; set; } = "fr";

    /// <summary>Page Fond d'écran sans Wallpaper Engine : « builtin » une fois les fonds intégrés choisis, sinon vide.</summary>
    public string WallpaperMode { get; set; } = "";

    /// <summary>Carrière Valorant : vrai = historique et rangs console (Xbox / PlayStation), sinon PC.</summary>
    public bool ValorantConsole { get; set; }

    /// <summary>Carrière Valorant : vrai = stats de tous les actes (lifetime), sinon l'acte en cours.</summary>
    public bool ValorantLifetime { get; set; }

    /// <summary>Routes des jeux du menu Jeux, dans l'ordre du menu.</summary>
    public static readonly string[] GameRoutes = ["Fortnite", "Valorant", "Wuwa", "Zzz"];

    /// <summary>Jeux affichés dans le menu Jeux (et la recherche) ; les autres sont cachés.</summary>
    public List<string> ShownGames { get; set; } = ["Fortnite", "Valorant"];

    /// <summary>Ordre du menu Jeux choisi en glissant les entrées (routes de <see cref="GameRoutes"/>).</summary>
    public List<string> GameOrder { get; set; } = [.. GameRoutes];

    /// <summary>Vrai une fois <see cref="ShownGames"/> rempli par le scan des jeux installés (premier lancement).</summary>
    public bool GamesScanned { get; set; }

    /// <summary>Version dont le changelog a déjà été montré ; différente de la version installée = pop-up « Nouveautés ».</summary>
    public string? LastVersion { get; set; }

    /// <summary>Vrai si la route est un jeu que l'utilisateur a caché.</summary>
    public bool IsHiddenGame(string? route) => route is not null && GameRoutes.Contains(route) && !ShownGames.Contains(route);

    /// <summary>Cartes du marché nocturne déjà retournées (« puuid:marché:skin »).</summary>
    public List<string> NightRevealed { get; set; } = [];

    /// <summary>Favoris en boutique déjà signalés (« puuid:fin de l'offre:skin »).</summary>
    public List<string> FavoritesNotified { get; set; } = [];

    /// <summary>Compte Discord lié (MP des favoris en boutique) et jeton du relais (ne permet que d'écrire à ce compte).</summary>
    public string? DiscordId { get; set; }
    public string? DiscordToken { get; set; }

    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Fichier abîmé : on repart des valeurs par défaut.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Pas d'accès en écriture : le réglage vaut pour cette session seulement.
        }
    }
}
