using System.Net.Http.Json;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>
/// Trouve la vidéo de présentation d'un objet (skin Valorant, personnage Wuthering Waves) sur YouTube.
/// Pas d'API publique sans clé : on interroge la recherche interne du site (« InnerTube », comme le lecteur de
/// musique de l'app), filtrée sur les vidéos. Résultats gardés en mémoire le temps de la session.
/// </summary>
internal static class YouTubeSearch
{
    private const string Endpoint = "https://www.youtube.com/youtubei/v1/search?prettyPrint=false";

    // Filtre « Type : Vidéo » de la recherche.
    private const string VideosFilter = "EgIQAQ%3D%3D";

    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, string?> Cache = [];

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        return client;
    }

    /// <summary>
    /// Identifiant de la première vidéo trouvée, en préférant celles de la chaîne <paramref name="preferChannel"/>
    /// parmi les 5 premières (la chaîne officielle du jeu). Null si rien ou YouTube injoignable.
    /// </summary>
    public static async Task<string?> FirstVideoAsync(string query, string? preferChannel, CancellationToken ct)
    {
        var key = query + "|" + preferChannel;
        if (Cache.TryGetValue(key, out var known))
            return known;

        string? found = null;
        try
        {
            var body = new
            {
                context = new { client = new { clientName = "WEB", clientVersion = "2.20251110.01.00", hl = "en", gl = "FR" } },
                query,
                @params = VideosFilter,
            };
            using var response = await Http.PostAsJsonAsync(Endpoint, body, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var videos = new List<(string Id, string Channel)>();
            Collect(doc.RootElement, videos);
            found = (preferChannel is null ? null : videos.Take(5).FirstOrDefault(v =>
                        v.Channel.Equals(preferChannel, StringComparison.OrdinalIgnoreCase)).Id)
                    ?? videos.FirstOrDefault().Id;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null; // pas gardé : on retentera au prochain clic
        }

        Cache[key] = found;
        return found;
    }

    /// <summary>Miniature 16:9 (320×180, toujours présente) de la première vidéo trouvée ; null si rien.</summary>
    public static async Task<string?> ThumbnailAsync(string query, string? preferChannel, CancellationToken ct) =>
        await FirstVideoAsync(query, preferChannel, ct) is { } id ? $"https://i.ytimg.com/vi/{id}/mqdefault.jpg" : null;

    /// <summary>Les « videoRenderer » dans l'ordre des résultats (la réponse est profondément imbriquée).</summary>
    private static void Collect(JsonElement e, List<(string, string)> videos)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("videoRenderer", out var v) && v.Str("videoId") is { } id)
            {
                var channel = v.Obj("ownerText").First("runs").Str("text") ?? "";
                videos.Add((id, channel));
                return;
            }
            foreach (var p in e.EnumerateObject())
                Collect(p.Value, videos);
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
                Collect(item, videos);
        }
    }
}
