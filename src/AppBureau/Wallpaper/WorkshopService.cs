using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Wallpaper;

public enum WorkshopSort { Trend, Popular, Recent, TopRated, Relevance }

/// <summary>Un fond du Workshop Steam (pas forcément téléchargé).</summary>
public sealed record WorkshopResult(
    string Id,
    string Title,
    string? PreviewUrl,
    string Type,          // "scene", "video", "web", "application" ou ""
    long Subscriptions,
    long FileSize,
    string[] Tags);

public sealed record WorkshopPage(List<WorkshopResult> Results, int Total, int TotalPages);

/// <summary>
/// Recherche dans le Workshop de Wallpaper Engine (appid 431960) en lisant la page publique
/// steamcommunity.com/workshop/browse : elle embarque ses résultats en JSON (bloc « valve-ssr-data »).
/// Aucune clé ni connexion. Le téléchargement, lui, ne peut passer que par Steam (abonnement).
/// </summary>
public static partial class WorkshopService
{
    public const string AppId = "431960";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return http;
    }

    /// <param name="type">"Scene", "Video", "Web" (tag Steam) ou null pour tous.</param>
    public static async Task<WorkshopPage> SearchAsync(string text, WorkshopSort sort, string? type, int page, CancellationToken ct)
    {
        var q = new List<string>
        {
            $"appid={AppId}",
            "section=readytouseitems",
            $"p={page}",
        };
        if (!string.IsNullOrWhiteSpace(text))
            q.Add("searchtext=" + Uri.EscapeDataString(text.Trim()));
        q.Add(sort switch
        {
            WorkshopSort.Popular => "browsesort=totaluniquesubscribers",
            WorkshopSort.Recent => "browsesort=mostrecent",
            WorkshopSort.TopRated => "browsesort=toprated",
            WorkshopSort.Relevance when !string.IsNullOrWhiteSpace(text) => "browsesort=textsearch",
            _ => "browsesort=trend&days=7",
        });
        if (type is not null)
            q.Add("requiredtags%5B%5D=" + Uri.EscapeDataString(type));

        var url = "https://steamcommunity.com/workshop/browse/?" + string.Join("&", q);
        // Titres, tags et dates dans la langue de l'app.
        using var request = new HttpRequestMessage(HttpMethod.Get, url + (Loc.IsEnglish ? "&l=english" : "&l=french"));
        request.Headers.AcceptLanguage.ParseAdd(Loc.IsEnglish ? "en-US,en;q=0.9" : "fr-FR,fr;q=0.9,en;q=0.8");
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(ct);

        var m = SsrData().Match(html);
        if (!m.Success)
            throw new InvalidOperationException(Loc.T("La page du Workshop a changé de format : résultats introuvables."));

        using var doc = JsonDocument.Parse(m.Groups[1].Value);
        var found = FindResults(doc.RootElement, 0)
            ?? throw new InvalidOperationException(Loc.T("La page du Workshop a changé de format : résultats introuvables."));
        return found;
    }

    /// <summary>Parcourt le JSON (dont les chaînes qui contiennent elles-mêmes du JSON) jusqu'à la liste de résultats.</summary>
    private static WorkshopPage? FindResults(JsonElement e, int depth)
    {
        if (depth > 40)
            return null;

        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
                    && e.TryGetProperty("total_count", out var total)
                    && (results.GetArrayLength() == 0
                        || results[0].ValueKind == JsonValueKind.Object && results[0].TryGetProperty("publishedfileid", out _)))
                {
                    var list = results.EnumerateArray().Select(Parse).Where(r => r is not null).Select(r => r!).ToList();
                    var pages = e.TryGetProperty("total_pages", out var tp) && tp.TryGetInt32(out var p) ? p : 1;
                    return new WorkshopPage(list, total.TryGetInt32(out var t) ? t : list.Count, pages);
                }
                foreach (var prop in e.EnumerateObject())
                    if (FindResults(prop.Value, depth + 1) is { } r)
                        return r;
                break;

            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    if (FindResults(item, depth + 1) is { } r)
                        return r;
                break;

            case JsonValueKind.String:
                var s = e.GetString();
                if (s is { Length: > 2 } && (s[0] == '{' || s[0] == '[') && s.Contains("publishedfileid"))
                {
                    try
                    {
                        using var inner = JsonDocument.Parse(s);
                        return FindResults(inner.RootElement, depth + 1);
                    }
                    catch (JsonException) { }
                }
                break;
        }
        return null;
    }

    private static WorkshopResult? Parse(JsonElement r)
    {
        if (Str(r, "publishedfileid") is not { Length: > 0 } id)
            return null;

        var tags = r.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => Str(x, "tag") ?? "").Where(x => x.Length > 0).ToArray()
            : [];
        var type = tags.FirstOrDefault(x => x is "Scene" or "Video" or "Web" or "Application")?.ToLowerInvariant() ?? "";

        return new WorkshopResult(
            id,
            System.Net.WebUtility.HtmlDecode(Str(r, "title") ?? id),
            Str(r, "preview_url"),
            type,
            Num(r, "subscriptions"),
            Num(r, "file_size"),
            tags);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static long Num(JsonElement e, string name) =>
        long.TryParse(Str(e, name), out var n) ? n : 0;

    [GeneratedRegex("<script[^>]*id=\"valve-ssr-data\"[^>]*>(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex SsrData();

    /// <summary>Page du fond dans le client Steam (c'est là qu'on s'abonne).</summary>
    public static Uri SteamPage(string id) => new($"steam://url/CommunityFilePage/{id}");

    public static Uri WebPage(string id) => new($"https://steamcommunity.com/sharedfiles/filedetails/?id={id}");
}
