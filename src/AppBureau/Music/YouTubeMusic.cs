using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Music;

/// <summary>
/// Recherche et radio de YouTube Music. Google ne publie pas d'API YouTube Music : on parle à l'API
/// interne du site (« InnerTube », celle qu'utilise music.youtube.com), sans clé ni compte —
/// la même approche que ytmusicapi. La lecture et le téléchargement passent par <see cref="YtDlp"/>.
/// </summary>
public static partial class YouTubeMusic
{
    private const string Endpoint = "https://music.youtube.com/youtubei/v1/";
    private const string ClientVersion = "1.20251110.01.00";

    // Filtre « Titres » de la recherche (sinon YouTube mélange vidéos, artistes, albums…).
    private const string SongsFilter = "EgWKAQIIAWoQEAMQBBAJEAoQBRAREBAQFQ%3D%3D";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Origin", "https://music.youtube.com");
        client.DefaultRequestHeaders.Referrer = new Uri("https://music.youtube.com/");
        return client;
    }

    public static async Task<IReadOnlyList<MusicTrack>> SearchAsync(string query, CancellationToken ct)
    {
        using var doc = await PostAsync("search", new Dictionary<string, object> { ["query"] = query, ["params"] = SongsFilter }, ct);
        var tracks = new List<MusicTrack>();
        foreach (var item in Find(doc.RootElement, "musicResponsiveListItemRenderer"))
            if (ParseListItem(item) is { } track && tracks.All(t => t.Id != track.Id))
                tracks.Add(track);
        return tracks;
    }

    /// <summary>
    /// « Radio » du titre : la file que YouTube Music enchaîne après lui (≈ 50 titres, le titre lui-même en premier).
    /// </summary>
    public static async Task<IReadOnlyList<MusicTrack>> RadioAsync(string videoId, CancellationToken ct)
    {
        using var doc = await PostAsync("next", new Dictionary<string, object>
        {
            ["videoId"] = videoId,
            ["playlistId"] = "RDAMVM" + videoId,
            ["isAudioOnly"] = true,
        }, ct);

        var tracks = new List<MusicTrack>();
        foreach (var item in Find(doc.RootElement, "playlistPanelVideoRenderer"))
            if (ParsePanelItem(item) is { } track && tracks.All(t => t.Id != track.Id))
                tracks.Add(track);
        return tracks;
    }

    private static async Task<JsonDocument> PostAsync(string method, Dictionary<string, object> body, CancellationToken ct)
    {
        body["context"] = new
        {
            client = new
            {
                clientName = "WEB_REMIX",
                clientVersion = ClientVersion,
                hl = Loc.IsEnglish ? "en" : "fr",
                gl = "FR",
            },
        };
        using var response = await Http.PostAsJsonAsync(Endpoint + method + "?prettyPrint=false", body, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    // ----------------------------------------------------------------- lecture du JSON

    private static MusicTrack? ParseListItem(JsonElement r)
    {
        var videoId = Path(r, "playlistItemData", "videoId")?.GetString()
            ?? Path(r, "overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer",
                "playNavigationEndpoint", "watchEndpoint", "videoId")?.GetString();
        if (videoId is null || !r.TryGetProperty("flexColumns", out var columns) || columns.GetArrayLength() < 2)
            return null;

        var title = Text(Path(columns[0], "musicResponsiveListItemFlexColumnRenderer", "text"));
        var (artist, album, duration) = Byline(Path(columns[1], "musicResponsiveListItemFlexColumnRenderer", "text"));
        return new MusicTrack
        {
            Source = TrackSource.YouTube,
            Id = videoId,
            Title = title,
            Artist = artist,
            Album = album,
            DurationSeconds = duration,
            CoverUrl = LastThumbnail(Path(r, "thumbnail", "musicThumbnailRenderer", "thumbnail")),
        };
    }

    private static MusicTrack? ParsePanelItem(JsonElement r)
    {
        if (Path(r, "videoId")?.GetString() is not { } videoId)
            return null;
        var (artist, album, _) = Byline(Path(r, "longBylineText"));
        var year = Runs(Path(r, "longBylineText")).Select(x => x.Text).LastOrDefault(t => YearRegex().IsMatch(t)) ?? "";
        return new MusicTrack
        {
            Source = TrackSource.YouTube,
            Id = videoId,
            Title = Text(Path(r, "title")),
            Artist = artist,
            Album = album,
            Year = year.Trim(),
            DurationSeconds = MusicTrack.ParseTime(Text(Path(r, "lengthText"))),
            CoverUrl = LastThumbnail(Path(r, "thumbnail")),
        };
    }

    /// <summary>Ligne « Artiste • Album • 3:45 » : chaque morceau est un lien typé (artiste, album) ou du texte.</summary>
    private static (string Artist, string Album, int Duration) Byline(JsonElement? text)
    {
        var runs = Runs(text).ToList();
        var artists = runs.Where(x => x.PageType == "MUSIC_PAGE_TYPE_ARTIST" || x.PageType == "MUSIC_PAGE_TYPE_USER_CHANNEL")
            .Select(x => x.Text).ToList();
        if (artists.Count == 0 && runs.Count > 0)
            artists.Add(runs[0].Text); // artiste sans page : premier morceau de texte

        var album = runs.FirstOrDefault(x => x.PageType == "MUSIC_PAGE_TYPE_ALBUM").Text ?? "";
        var duration = runs.Select(x => x.Text.Trim()).LastOrDefault(t => DurationRegex().IsMatch(t));
        return (string.Join(", ", artists.Where(a => a.Trim().Length > 0 && a.Trim() != "•")), album, MusicTrack.ParseTime(duration));
    }

    private static IEnumerable<(string Text, string? PageType)> Runs(JsonElement? text)
    {
        if (text is not { } t || !t.TryGetProperty("runs", out var runs))
            yield break;
        foreach (var run in runs.EnumerateArray())
        {
            var s = run.TryGetProperty("text", out var v) ? v.GetString() ?? "" : "";
            var page = Path(run, "navigationEndpoint", "browseEndpoint", "browseEndpointContextSupportedConfigs",
                "browseEndpointContextMusicConfig", "pageType")?.GetString();
            yield return (s, page);
        }
    }

    private static string Text(JsonElement? text) => string.Concat(Runs(text).Select(r => r.Text));

    private static string? LastThumbnail(JsonElement? container)
    {
        if (container is not { } c || !c.TryGetProperty("thumbnails", out var list) || list.GetArrayLength() == 0)
            return null;
        return list[list.GetArrayLength() - 1].TryGetProperty("url", out var url) ? url.GetString() : null;
    }

    private static JsonElement? Path(JsonElement e, params string[] names)
    {
        foreach (var name in names)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e))
                return null;
        }
        return e;
    }

    /// <summary>Tous les objets nommés <paramref name="key"/>, où qu'ils soient (la structure bouge souvent).</summary>
    private static IEnumerable<JsonElement> Find(JsonElement e, string key)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(e);
        var found = new List<JsonElement>();
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur.ValueKind == JsonValueKind.Object)
            {
                if (cur.TryGetProperty(key, out var hit) && hit.ValueKind == JsonValueKind.Object)
                {
                    found.Add(hit);
                    continue;
                }
                var props = cur.EnumerateObject().ToList();
                for (var i = props.Count - 1; i >= 0; i--)
                    stack.Push(props[i].Value);
            }
            else if (cur.ValueKind == JsonValueKind.Array)
            {
                // À l'envers : la pile ressort les éléments dans l'ordre d'origine.
                for (var i = cur.GetArrayLength() - 1; i >= 0; i--)
                    stack.Push(cur[i]);
            }
        }
        return found;
    }

    [GeneratedRegex(@"^\d{1,2}(:\d{2}){1,2}$")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"^\s*\d{4}\s*$")]
    private static partial Regex YearRegex();
}
