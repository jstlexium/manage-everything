using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AppBureau.Games;

namespace AppBureau.Shell;

/// <summary>
/// Mises à jour : compare la version de l'app (1.0, 1.1, 1.1.1… du fichier VERSION, posée par install.ps1) au tag de la dernière
/// GitHub Release, puis télécharge le setup de cette release et le lance en silencieux.
/// Le setup ferme l'app, remplace les fichiers au même endroit et l'app est relancée derrière.
/// </summary>
internal static class Updater
{
    private const string LatestRelease = "https://api.github.com/repos/jstlexium/manage-everything/releases/latest";
    private const string SetupName = "ManageEverything-Setup.exe";

    // Avant Http : les champs statiques s'initialisent dans l'ordre du fichier, et CreateClient lit Current.
    public static Version Current { get; } = Short(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    /// <summary>1.1.0.0 → 1.1 et 1.1.1.0 → 1.1.1 : même forme que les tags (v1.1), pour comparer, afficher et retrouver les notes.</summary>
    public static Version Short(Version v) =>
        v.Revision > 0 ? v : v.Build > 0 ? new(v.Major, v.Minor, v.Build) : new(v.Major, v.Minor);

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
        // Compilé sans install.ps1 (0.0, voir AppBureau.csproj) : rien de comparable, pas de proposition de mise à jour.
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

    /// <summary>Faux pour un build compilé sans install.ps1 (version 0.0).</summary>
    public static bool IsRelease => Current > new Version(0, 0);

    /// <summary>Dernière release GitHub et lien de son setup (null si absent). Lève une exception si GitHub est injoignable.</summary>
    public static async Task<(Version Version, string? Url)> LatestAsync()
    {
        try
        {
            return await LatestFromApiAsync();
        }
        catch
        {
            // API limitée à 60 requêtes/h par IP (box ou 4G partagée…) : la page web n'a pas cette limite.
            return await LatestFromWebAsync();
        }
    }

    /// <summary>github.com/…/releases/latest redirige vers …/releases/tag/v1.3 ; le setup a un lien fixe dans cette release.</summary>
    private static async Task<(Version Version, string? Url)> LatestFromWebAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head,
            "https://github.com/jstlexium/manage-everything/releases/latest"), cts.Token);
        response.EnsureSuccessStatusCode();
        var tag = response.RequestMessage?.RequestUri?.Segments.Last() ?? "";
        if (!Version.TryParse(tag.TrimStart('v'), out var latest))
            throw new InvalidDataException("Tag de release illisible.");
        return (Short(latest), $"https://github.com/jstlexium/manage-everything/releases/download/{tag}/{SetupName}");
    }

    private static async Task<(Version Version, string? Url)> LatestFromApiAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await Http.GetStreamAsync(LatestRelease, cts.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
        var root = doc.RootElement;
        if (!Version.TryParse(root.Str("tag_name")?.TrimStart('v'), out var latest))
            throw new InvalidDataException("Tag de release illisible.");
        return (Short(latest), root.Arr("assets").FirstOrDefault(a => a.Str("name") == SetupName).Str("browser_download_url"));
    }

    /// <summary>Notes de la release GitHub d'une version (« v… »), null si GitHub est injoignable.</summary>
    public static async Task<string?> NotesAsync(Version version)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var stream = await Http.GetStreamAsync(LatestRelease.Replace("latest", "tags/v" + version), cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            return doc.RootElement.Str("body") ?? "";
        }
        catch
        {
            return null;
        }
    }

    public sealed record ChangelogItem(string Title, string Text);

    /// <summary>
    /// Notes → pop-up « Nouveautés » : 1re ligne = titre de la version ; « - Titre : texte » = un encadré ;
    /// une ligne simple sous un point complète son texte. Ligne Co-Authored-By et ** ignorés.
    /// </summary>
    public static (string Title, List<ChangelogItem> Items) ParseNotes(string body)
    {
        var title = "";
        var items = new List<ChangelogItem>();
        foreach (var raw in body.Replace("**", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("Co-Authored-By:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (line[0] is '-' or '*' or '•')
            {
                var point = line.TrimStart('-', '*', '•').Trim();
                var colon = point.IndexOf(" : ", StringComparison.Ordinal);
                items.Add(colon > 0 ? new(point[..colon], point[(colon + 3)..]) : new(point, ""));
            }
            else if (items.Count > 0)
                items[^1] = items[^1] with { Text = (items[^1].Text + "\n" + line).Trim() };
            else if (title.Length == 0)
                title = line;
        }
        return (title, items);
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
