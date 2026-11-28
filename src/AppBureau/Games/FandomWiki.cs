using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Games;

/// <summary>
/// Lecture d'un wiki Fandom par l'API MediaWiki publique, sans clé (bannières de Wuthering Waves et de ZZZ).
/// Les pages de bannière s'appellent « Nom/AAAA-MM-JJ » et portent leurs données en champs « |nom = valeur ».
/// </summary>
internal static partial class FandomWiki
{
    /// <summary>Champs « |nom = valeur » des modèles de la page (le premier gagne).</summary>
    public static Dictionary<string, string> Fields(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Field().Matches(text))
            if (m.Groups[2].Value.Trim() is { Length: > 0 } value && !value.StartsWith("<!--"))
                fields.TryAdd(m.Groups[1].Value, value);
        return fields;
    }

    public static string? DateSuffix(string title) => TitleDate().Match(title) is { Success: true } m ? m.Groups[1].Value : null;

    public static async Task<Dictionary<string, string>> ContentsAsync(string api, IReadOnlyList<string> titles, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var chunk in titles.Chunk(50))
        {
            using var doc = await GetAsync(api, "action=query&prop=revisions&rvprop=content&rvslots=main&titles="
                                           + Uri.EscapeDataString(string.Join('|', chunk)), ct);
            foreach (var page in doc.RootElement.Obj("query").Arr("pages"))
                if (page.Str("title") is { } title
                    && page.First("revisions").Obj("slots").Obj("main").Str("content") is { } content)
                    result[title] = content;
        }
        return result;
    }

    public static async Task<Dictionary<string, string>> ImageUrlsAsync(string api, IReadOnlyList<string> files, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in files.Chunk(50))
        {
            using var doc = await GetAsync(api, "action=query&prop=imageinfo&iiprop=url&titles="
                                           + Uri.EscapeDataString(string.Join('|', chunk.Select(f => "File:" + f))), ct);
            foreach (var page in doc.RootElement.Obj("query").Arr("pages"))
                if (page.Str("title") is { } title && page.First("imageinfo").Str("url") is { } url)
                    result[title["File:".Length..]] = url;
        }
        // Le wiki renvoie les titres avec « _ » remplacés par des espaces : même clé que nos noms de fichier.
        return result;
    }

    public static Task<JsonDocument> GetAsync(string api, string query, CancellationToken ct) =>
        GameHttp.GetJsonAsync($"{api}?format=json&formatversion=2&{query}", ct);

    // « - » pour les champs de ZZZ (« w-engine_S_F »).
    [GeneratedRegex(@"^\s*\|\s*([\w-]+)\s*=(.*)$", RegexOptions.Multiline)]
    private static partial Regex Field();

    [GeneratedRegex(@"\{\{Change History\|([\d.]+)")]
    public static partial Regex ChangeHistory();

    [GeneratedRegex(@"/(\d{4}-\d{2}-\d{2})$")]
    private static partial Regex TitleDate();
}
