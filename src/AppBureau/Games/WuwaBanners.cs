using System.Globalization;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>
/// Bannières de Wuthering Waves. Kuro ne publie pas d'API : on lit le wiki communautaire (wutheringwaves.fandom.com)
/// par l'API MediaWiki publique, sans clé. Chaque bannière y a sa page (« Nom/AAAA-MM-JJ ») avec le modèle {{Convene}}
/// (dates, type) et {{Convene/Pool}} (vedettes 5★ et 4★) ; la version a sa page « Version/3.8 ».
/// </summary>
public static class WuwaBannerService
{
    private const string Api = "https://wutheringwaves.fandom.com/api.php";
    private const string CacheName = "wuwa-banners.json";

    // Heures du wiki : début de version et maintenance = heure de Chine (UTC+8, mondial) ; le reste = « heure du serveur ».
    // shortcut: serveur Europe (UTC+1) supposé pour l'heure du serveur ; ajouter un choix de serveur si un ami joue en Amérique/Asie.
    private static readonly TimeSpan GlobalOffset = TimeSpan.FromHours(8);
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
        // Bannières récentes des deux catégories (dernières ajoutées) ; le titre porte la date de début.
        var since = DateTime.UtcNow.AddDays(-45).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var titles = new List<string>();
        foreach (var category in new[] { "Featured_Resonator_Convenes", "Featured_Weapon_Convenes" })
        {
            using var list = await FandomWiki.GetAsync(Api, $"action=query&list=categorymembers&cmtitle=Category:{category}&cmsort=timestamp&cmdir=desc&cmlimit=30", ct);
            titles.AddRange(list.RootElement.Obj("query").Arr("categorymembers").Select(m => m.Str("title")).OfType<string>()
                .Where(t => FandomWiki.DateSuffix(t) is { } d && string.CompareOrdinal(d, since) >= 0));
        }

        var pages = await FandomWiki.ContentsAsync(Api, titles, ct);
        var raw = pages.Select(p => Parse(p.Key, p.Value)).OfType<RawBanner>().ToList();

        // Version : celle de la bannière en cours (sinon la plus récente).
        var now = DateTimeOffset.UtcNow;
        var versionNumber = raw.Where(b => ParseTime(b.Start, GlobalOffset) <= now).MaxBy(b => b.Start)?.Version
                            ?? raw.MinBy(b => b.Start)?.Version;
        GachaVersion? version = null;
        string? versionImage = null;
        if (versionNumber is not null && (await FandomWiki.ContentsAsync(Api, [$"Version/{versionNumber}"], ct)).Values.FirstOrDefault() is { } vtext)
        {
            var f = FandomWiki.Fields(vtext);
            versionImage = f.GetValueOrDefault("image");
            version = new GachaVersion(versionNumber, f.GetValueOrDefault("title") ?? "",
                ParseTime(f.GetValueOrDefault("date"), GlobalOffset), ParseTime(f.GetValueOrDefault("date_end"), GlobalOffset),
                f.GetValueOrDefault("next"), null);
        }

        // Images : affiche de chaque bannière et icônes des vedettes, en une requête.
        var files = raw.SelectMany(b => new[] { b.Image, b.IsWeapon ? null : Sprite(b.Featured) }.Concat(b.All.Select(n => Icon(n, b.IsWeapon))))
            .Append(versionImage).OfType<string>().Distinct().ToList();
        var urls = await FandomWiki.ImageUrlsAsync(Api, files, ct);
        string? Url(string? file) => file is not null ? urls.GetValueOrDefault(file) : null;

        var banners = raw.Select(b =>
        {
            // Début/fin à l'heure mondiale quand ils tombent sur la mise à jour ou la maintenance de la version.
            var start = ParseTime(b.Start, version is not null && ParseTime(b.Start, GlobalOffset) == version.Start ? GlobalOffset : ServerOffset);
            var end = ParseTime(b.End, version is not null && ParseTime(b.End, GlobalOffset) == version.End ? GlobalOffset : ServerOffset);
            // Affiche pas encore sur le wiki (bannière à venir) : l'art du personnage, sinon son icône.
            var image = Url(b.Image) ?? (b.IsWeapon ? null : Url(Sprite(b.Featured))) ?? Url(Icon(b.Featured, b.IsWeapon));
            return new GachaBanner(b.Page, b.Title, b.IsWeapon, b.Version, start, end, image,
                [b.Featured], [Url(Icon(b.Featured, b.IsWeapon))], b.FourStars, b.FourStars.Select(n => Url(Icon(n, b.IsWeapon))).ToList());
        })
        .Where(b => b.End > now)
        .OrderBy(b => b.Start).ThenBy(b => b.IsWeapon).ThenBy(b => b.Page)
        .ToList();

        var schedule = new GachaSchedule(now, version is null ? null : version with { ImageUrl = Url(versionImage) }, banners);
        GameHttp.WriteCache(CacheName, JsonSerializer.Serialize(schedule));
        return schedule;
    }

    private sealed record RawBanner(string Page, string Title, bool IsWeapon, string Version, string Start, string End,
        string? Image, string Featured, IReadOnlyList<string> FourStars)
    {
        public IEnumerable<string> All => FourStars.Prepend(Featured);
    }

    private static RawBanner? Parse(string page, string text)
    {
        var f = FandomWiki.Fields(text);
        var type = f.GetValueOrDefault("type") ?? "";
        var weapon = type.Contains("Weapon", StringComparison.OrdinalIgnoreCase);
        var featured = f.GetValueOrDefault(weapon ? "weapon_5_F" : "resonator_5_F");
        if (featured is null || f.GetValueOrDefault("time_start") is not { } start || f.GetValueOrDefault("time_end") is not { } end)
            return null;
        var fours = (f.GetValueOrDefault(weapon ? "weapon_4_F" : "resonator_4_F") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var version = FandomWiki.ChangeHistory().Match(text) is { Success: true } m ? m.Groups[1].Value : "";
        return new RawBanner(page, page.Split('/')[0], weapon, version, start, end, f.GetValueOrDefault("image"), featured, fours);
    }

    /// <summary>Fichier d'icône du wiki : « Resonator Yangyang Xuanling.png », « Weapon Lullaby.png » (sans « : »).</summary>
    private static string Icon(string name, bool weapon) => $"{(weapon ? "Weapon" : "Resonator")} {name.Replace(":", "")}.png";

    /// <summary>Art en pied d'un personnage : « Lily Full Sprite.png ».</summary>
    private static string Sprite(string name) => $"{name.Replace(":", "")} Full Sprite.png";

    private static DateTimeOffset ParseTime(string? text, TimeSpan offset) =>
        DateTime.TryParseExact(text?.Trim(), ["yyyy-MM-dd HH:mm", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? new DateTimeOffset(t, offset)
            : DateTimeOffset.MaxValue;
}
