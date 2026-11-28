using System.Globalization;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>
/// Bannières (« Signal Search ») de Zenless Zone Zero, lues comme celles de Wuthering Waves sur le wiki communautaire
/// (zenless-zone-zero.fandom.com). Chaque bannière a sa page « Nom/AAAA-MM-JJ » avec {{Signal Search Infobox}}
/// (dates, type) et {{Signal Search Pool}} (vedettes S et A) ; la version a sa page « Version/3.3 ».
/// </summary>
public static class ZzzBannerService
{
    private const string Api = "https://zenless-zone-zero.fandom.com/api.php";
    private const string CacheName = "zzz-banners.json";

    // Le wiki note « time_start_offset = GMT+8 » quand l'heure est mondiale (début de version) ; sinon c'est l'heure du serveur.
    // shortcut: serveur Europe (UTC+1) supposé, comme pour Wuthering Waves.
    private static readonly TimeSpan ServerOffset = TimeSpan.FromHours(1);

    public static GachaSchedule? LoadCached()
    {
        try
        {
            return GameHttp.ReadCache(CacheName) is { } text ? JsonSerializer.Deserialize<GachaSchedule>(text) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<GachaSchedule> FetchAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-45).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var titles = new List<string>();
        foreach (var category in new[] { "Exclusive_Channel_Signal_Searches", "W-Engine_Channel_Signal_Searches" })
        {
            using var list = await FandomWiki.GetAsync(Api, $"action=query&list=categorymembers&cmtitle=Category:{category}&cmsort=timestamp&cmdir=desc&cmlimit=30", ct);
            titles.AddRange(list.RootElement.Obj("query").Arr("categorymembers").Select(m => m.Str("title")).OfType<string>()
                .Where(t => FandomWiki.DateSuffix(t) is { } d && string.CompareOrdinal(d, since) >= 0));
        }

        var pages = await FandomWiki.ContentsAsync(Api, titles.Distinct().ToList(), ct);
        var raw = pages.Select(p => Parse(p.Key, p.Value)).OfType<RawBanner>().ToList();

        // Version : celle de la bannière en cours (sinon la plus proche à venir).
        var now = DateTimeOffset.UtcNow;
        var versionNumber = raw.Where(b => b.Start <= now).MaxBy(b => b.Start)?.Version ?? raw.MinBy(b => b.Start)?.Version;
        GachaVersion? version = null;
        string? versionImage = null;
        if (versionNumber is { Length: > 0 } && (await FandomWiki.ContentsAsync(Api, [$"Version/{versionNumber}"], ct)).Values.FirstOrDefault() is { } vtext)
        {
            var f = FandomWiki.Fields(vtext);
            versionImage = f.GetValueOrDefault("image1");
            var start = DateTime.TryParseExact(f.GetValueOrDefault("date"), "MMMM d, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? new DateTimeOffset(d, TimeSpan.FromHours(8))
                : DateTimeOffset.MinValue;
            // shortcut: pas de date de fin sur le wiki : fin de la dernière bannière de la version (juste tant que la phase 2 n'est pas publiée).
            var end = raw.Where(b => b.Version == versionNumber).Select(b => b.End).DefaultIfEmpty(DateTimeOffset.MaxValue).Max();
            version = new GachaVersion(versionNumber, f.GetValueOrDefault("title") ?? "", start, end, f.GetValueOrDefault("next"), null);
        }

        // Images : affiche de chaque bannière, art de la vedette (affiche pas encore publiée) et icônes, en une requête.
        var files = raw.SelectMany(b => new[] { b.Image, Art(b.Featured[0], b.IsWeapon) }.Concat(b.All.Select(n => Icon(n, b.IsWeapon))))
            .Append(versionImage).OfType<string>().Distinct().ToList();
        var urls = await FandomWiki.ImageUrlsAsync(Api, files, ct);
        string? Url(string? file) => file is not null ? urls.GetValueOrDefault(file) : null;

        var banners = raw
            .Where(b => b.End > now)
            .Select(b => new GachaBanner(b.Page, b.Title, b.IsWeapon, b.Version, b.Start, b.End,
                Url(b.Image) ?? Url(Art(b.Featured[0], b.IsWeapon)) ?? Url(Icon(b.Featured[0], b.IsWeapon)),
                b.Featured, b.Featured.Select(n => Url(Icon(n, b.IsWeapon))).ToList(),
                b.FourStars, b.FourStars.Select(n => Url(Icon(n, b.IsWeapon))).ToList()))
            .OrderBy(b => b.Start).ThenBy(b => b.IsWeapon).ThenBy(b => b.Page)
            .ToList();

        // Pas encore d'image sur le wiki (W-Engine nouveau) : miniature de sa vidéo de présentation.
        for (var i = 0; i < banners.Count; i++)
            if (banners[i].ImageUrl is null && await YouTubeSearch.ThumbnailAsync(
                    GachaGame.Zzz.ShowcaseQuery(banners[i].Featured[0], banners[i].IsWeapon), GachaGame.Zzz.Name, ct) is { } thumb)
                banners[i] = banners[i] with { ImageUrl = thumb };

        var schedule = new GachaSchedule(now, version is null ? null : version with { ImageUrl = Url(versionImage) }, banners);
        GameHttp.WriteCache(CacheName, JsonSerializer.Serialize(schedule));
        return schedule;
    }

    private sealed record RawBanner(string Page, string Title, bool IsWeapon, string Version, DateTimeOffset Start, DateTimeOffset End,
        string? Image, IReadOnlyList<string> Featured, IReadOnlyList<string> FourStars)
    {
        public IEnumerable<string> All => Featured.Concat(FourStars);
    }

    private static RawBanner? Parse(string page, string text)
    {
        var f = FandomWiki.Fields(text);
        var weapon = (f.GetValueOrDefault("type") ?? "").Contains("W-Engine", StringComparison.OrdinalIgnoreCase);
        var kind = weapon ? "w-engine" : "agent";
        var featured = Names(f.GetValueOrDefault($"{kind}_S_F"));
        var start = ParseTime(f.GetValueOrDefault("time_start"), f.GetValueOrDefault("time_start_offset"));
        var end = ParseTime(f.GetValueOrDefault("time_end"), f.GetValueOrDefault("time_end_offset"));
        if (featured.Length == 0 || start is null || end is null)
            return null;
        var version = FandomWiki.ChangeHistory().Match(text) is { Success: true } m ? m.Groups[1].Value : "";
        return new RawBanner(page, page.Split('/')[0], weapon, version, start.Value, end.Value, f.GetValueOrDefault("image"),
            featured, Names(f.GetValueOrDefault($"{kind}_A_F")));
    }

    private static string[] Names(string? list) =>
        (list ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>« 2026-07-29 11:00:00 » à l'heure « GMT+8 », ou à l'heure du serveur sans décalage noté.</summary>
    private static DateTimeOffset? ParseTime(string? text, string? offset) =>
        DateTime.TryParseExact(text?.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var t)
            ? new DateTimeOffset(t, int.TryParse(offset?.Trim().Replace("GMT", "").Replace("UTC", ""), out var h) ? TimeSpan.FromHours(h) : ServerOffset)
            : null;

    /// <summary>Icône du wiki : « Agent Aria Icon.png », « W-Engine Plume of Rebirth Icon.png ».</summary>
    private static string Icon(string name, bool weapon) => $"{(weapon ? "W-Engine" : "Agent")} {name} Icon.png";

    /// <summary>Grande image : « Agent Aria Portrait.png », « W-Engine Plume of Rebirth.png ».</summary>
    private static string Art(string name, bool weapon) => weapon ? $"W-Engine {name}.png" : $"Agent {name} Portrait.png";
}
