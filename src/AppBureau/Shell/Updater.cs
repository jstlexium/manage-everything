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

    // Pas de délai global : le setup fait ~80 Mo, une connexion lente dépasse vite 30 s.
    private static readonly HttpClient Http = CreateClient();

    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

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
        if (Current.Major < 2000)
            return null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var stream = await Http.GetStreamAsync(LatestRelease, cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            var root = doc.RootElement;
            if (!Version.TryParse(root.Str("tag_name")?.TrimStart('v'), out var latest) || latest <= Current)
                return null;
            var url = root.Arr("assets").FirstOrDefault(a => a.Str("name") == SetupName).Str("browser_download_url");
            return url is null ? null : (latest, url);
        }
        catch
        {
            return null; // hors ligne, limite de l'API atteinte… : on réessaiera au prochain lancement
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
        var exe = Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c \"\"{setup}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART & start \"\" \"{exe}\"\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
    }
}
