using System.Text.Json;

namespace AppBureau.Games;

/// <summary>Client HTTP partagé par la page Jeux, et dossier de cache sur disque.</summary>
internal static class GameHttp
{
    public static HttpClient Client { get; } = Create();

    /// <summary>%LOCALAPPDATA%\ManageEverything\cache : dernière boutique connue, catalogues de skins.</summary>
    public static string CacheDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "cache");

    private static HttpClient Create()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ManageEverything/1.0");
        return client;
    }

    public static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await Client.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public static string CachePath(string name) => Path.Combine(CacheDir, name);

    public static void WriteCache(string name, string text)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            File.WriteAllText(CachePath(name), text);
        }
        catch
        {
            // Pas de cache : la prochaine ouverture retéléchargera, c'est tout.
        }
    }

    public static string? ReadCache(string name)
    {
        try
        {
            var path = CachePath(name);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    // ---- Lecture JSON tolérante (champs absents ou d'un autre type = null) ----

    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    public static int Int(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out var i) ? i : 0;

    public static JsonElement Obj(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    public static IEnumerable<JsonElement> Arr(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray() : [];

    public static JsonElement First(this JsonElement e, string name) => e.Arr(name).FirstOrDefault();
}
