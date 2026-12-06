using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AppBureau.Games;

namespace AppBureau.Shell;

/// <summary>
/// Mises à jour : compare la version de l'app (date-heure posée par install.ps1) au tag de la dernière
/// GitHub Release, puis télécharge le setup de cette release et le lance en silencieux.
/// Le setup ferme l'app, remplace les fichiers au même endroit et l'app est relancée derrière.
/// </summary>
internal static class Updater
{
    private const string LatestRelease = "https://api.github.com/repos/jstlexium/manage-everything/releases/latest";
    private const string SetupName = "ManageEverything-Setup.exe";

    // Avant Http : les champs statiques s'initialisent dans l'ordre du fichier, et CreateClient lit Current.
    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    // Pas de délai global : le setup fait ~80 Mo, une connexion lente dépasse vite 30 s.
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ManageEverything/" + Current); // exigé par l'API GitHub
        return client;
    }

    /// <summary>Version plus récente publiée et lien de son setup, ou null (à jour, hors ligne, build de dev).</summary>
    public static async Task<(Version Version, string Url)?> CheckAsync()
    {
        // Compilé sans install.ps1 (1.0.0.0) : rien de comparable, pas de proposition de mise à jour.
        if (!IsRelease)
            return null;
        try
        {
            var (latest, url) = await LatestAsync();
            return latest > Current && url is not null ? (latest, url) : null;
        }
        catch
        {
            return null; // hors ligne, limite de l'API atteinte… : on réessaiera au prochain lancement
        }
    }

    /// <summary>Faux pour un build compilé sans install.ps1 (version 1.0.0.0).</summary>
    public static bool IsRelease => Current.Major >= 2000;

    /// <summary>Dernière release GitHub et lien de son setup (null si absent). Lève une exception si GitHub est injoignable.</summary>
    public static async Task<(Version Version, string? Url)> LatestAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await Http.GetStreamAsync(LatestRelease, cts.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
        var root = doc.RootElement;
        if (!Version.TryParse(root.Str("tag_name")?.TrimStart('v'), out var latest))
            throw new InvalidDataException("Tag de release illisible.");
        return (latest, root.Arr("assets").FirstOrDefault(a => a.Str("name") == SetupName).Str("browser_download_url"));
    }

    /// <summary>Points du changelog de la version installée (notes de sa release GitHub, une ligne = un point), null si GitHub est injoignable.</summary>
    public static async Task<List<string>?> NotesAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var stream = await Http.GetStreamAsync(LatestRelease.Replace("latest", "tags/v" + Current), cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            return (doc.RootElement.Str("body") ?? "").Split('\n')
                .Select(l => l.Trim().TrimStart('-', '*', '•').Trim())
                .Where(l => l.Length > 0).ToList();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Télécharge le setup puis le lance en silencieux, suivi d'un redémarrage de l'app. L'appelant quitte ensuite.</summary>
    public static async Task InstallAsync(string url)
    {
        var setup = Path.Combine(Path.GetTempPath(), SetupName);
        using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(setup);
            await response.Content.CopyToAsync(file);
        }

        // cmd survit à la fermeture de l'app ; « & » relance l'app même si le setup échoue (ancienne version intacte).
        // « start /wait » : sans lui, cmd /c n'attend pas un programme fenêtré → l'app était relancée avant d'être fermée par le setup.
        var exe = Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c \"start \"\" /wait \"{setup}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART & start \"\" \"{exe}\"\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
    }
}
