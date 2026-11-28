using System.Text.Json;

namespace AppBureau.Music;

/// <summary>
/// Réglages de la page Musique, à part de settings.json (d'autres pages l'écrivent) :
/// %LOCALAPPDATA%\ManageEverything\music.json. Les jetons Spotify, eux, sont chiffrés (DPAPI) dans spotify-token.bin.
/// </summary>
public sealed class MusicSettings
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything");

    private static readonly string FilePath = Path.Combine(Dir, "music.json");

    /// <summary>Client ID de l'app Spotify créée par l'utilisateur sur developer.spotify.com (pas un secret).</summary>
    public string SpotifyClientId { get; set; } = "";

    /// <summary>Nombre de titres suivants copiés en cache à l'avance.</summary>
    public int PrefetchCount { get; set; } = 3;

    /// <summary>Taille maximale du cache de préchargement, en Mo.</summary>
    public int CacheLimitMb { get; set; } = 500;

    /// <summary>Enchaîner sur la radio YouTube Music quand la file est finie.</summary>
    public bool AutoRadio { get; set; } = true;

    /// <summary>Compléter les infos (pochette HD, album, année) avec Spotify quand il est connecté.</summary>
    public bool SpotifyMetadata { get; set; } = true;

    /// <summary>Playlists Spotify ajoutées par lien (identifiants), affichées en tête de la bibliothèque.</summary>
    public List<string> ImportedPlaylists { get; set; } = [];

    public double Volume { get; set; } = 0.8;

    /// <summary>Le conseil « télécharge tes titres » a été fermé (« Compris »).</summary>
    public bool HideDownloadTip { get; set; }

    public string DownloadFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Manage Everything");

    /// <summary>Dernière source affichée : « player », « spotify » ou « downloads ».</summary>
    public string LastTab { get; set; } = "";

    public static MusicSettings Current { get; } = Load();

    private static MusicSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<MusicSettings>(File.ReadAllText(FilePath)) ?? new MusicSettings();
        }
        catch
        {
        }
        return new MusicSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // Une autre copie de l'app a pu enregistrer le Client ID entre-temps : on ne l'efface pas.
            if (SpotifyClientId.Length == 0 && Load().SpotifyClientId is { Length: > 0 } kept)
                SpotifyClientId = kept;
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }
}
