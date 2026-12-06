using System.Text.Json;

namespace AppBureau.Games;

public enum FortniteKind
{
    Cosmetic,
    Track,
    Instrument,
    Vehicle,
}

/// <summary>Une offre de la boutique Fortnite (un objet ou un pack).</summary>
public sealed record FortniteOffer(
    string Id,
    string Name,
    string Type,
    FortniteKind Kind,
    string Section,
    int SectionRank,
    int SortPriority,
    int FinalPrice,
    int RegularPrice,
    string? ImageUrl,
    string? Banner,
    string? Color1,
    string? Color2,
    string Rarity)
{
    /// <summary>Texte de l'objet (« Un accessoire de haut vol. »).</summary>
    public string Description { get; init; } = "";

    /// <summary>« Légendaire », « Série Icônes »…</summary>
    public string RarityText { get; init; } = "";

    /// <summary>« Fait partie de l'ensemble … ».</summary>
    public string SetText { get; init; } = "";

    /// <summary>« Disponible depuis : Chapitre 1 - Saison 9 ».</summary>
    public string IntroText { get; init; } = "";

    /// <summary>Objets contenus (un seul, sauf pour un pack).</summary>
    public IReadOnlyList<FortniteItemInfo> Items { get; init; } = [];

    /// <summary>Vidéo de présentation (identifiant YouTube, donné par fortnite-api.com) : celle de la tenue d'abord.</summary>
    public string? VideoId { get; init; }
}

/// <summary>Un objet d'une offre, avec sa vidéo de présentation s'il en a une.</summary>
public sealed record FortniteItemInfo(string Name, string Type, string? Icon, string? VideoId)
{
    /// <summary>Type brut (« outfit », « emote »…), pour choisir la vidéo principale.</summary>
    public string Kind { get; init; } = "";
}

public sealed record FortniteShop(DateTimeOffset Date, string? VbuckIcon, IReadOnlyList<FortniteOffer> Offers, bool FromCache);

/// <summary>
/// Boutique Fortnite du jour, lue sur fortnite-api.com (API publique et gratuite, sans compte Epic).
/// Fortnite.gg n'a pas d'API publique : c'est la même boutique, prise à la source utilisée par la plupart des sites.
/// La boutique change chaque jour à 00:00 UTC.
/// </summary>
public static class FortniteShopService
{
    private const string Url = "https://fortnite-api.com/v2/shop?language=";

    /// <summary>Durée de validité du cache, et intervalle de relecture tant que l'appli reste ouverte.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(1);

    /// <summary>Prochain changement de boutique : minuit UTC.</summary>
    public static DateTimeOffset NextReset(DateTimeOffset now) =>
        new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);

    /// <summary>
    /// Boutique du jour. Sans <paramref name="force"/>, le cache du jour suffit. Si le réseau échoue,
    /// rend la dernière boutique connue (FromCache) plutôt qu'une erreur.
    /// </summary>
    public static async Task<FortniteShop> GetAsync(string language, bool force, CancellationToken ct)
    {
        var cacheName = $"fortnite-shop-{language}.json";
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);

        // Juste après minuit, l'API sert une boutique incomplète (packs sans leurs objets) : cache gardé 1 h seulement.
        var fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(GameHttp.CachePath(cacheName)) < CacheLifetime;
        if (!force && fresh && GameHttp.ReadCache(cacheName) is { } cached && TryParse(cached, true) is { } fromDisk && fromDisk.Date >= today)
            return fromDisk;

        try
        {
            using var response = await GameHttp.Client.GetAsync(Url + language, ct);
            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync(ct);
            var shop = TryParse(text, false) ?? throw new InvalidDataException("Réponse illisible");
            GameHttp.WriteCache(cacheName, text);
            return shop;
        }
        catch (Exception) when (!ct.IsCancellationRequested && GameHttp.ReadCache(cacheName) is { } old && TryParse(old, true) is { } stale)
        {
            return stale;
        }
    }

    private static FortniteShop? TryParse(string text, bool fromCache)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var data = doc.RootElement.Obj("data");
            if (data.ValueKind != JsonValueKind.Object)
                return null;

            var date = DateTimeOffset.TryParse(data.Str("date"), out var d) ? d : DateTimeOffset.MinValue;
            var offers = data.Arr("entries").Select(ParseEntry).OfType<FortniteOffer>().ToList();
            return new FortniteShop(date, data.Str("vbuckIcon"), offers, fromCache);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static FortniteOffer? ParseEntry(JsonElement e)
    {
        var br = e.First("brItems");
        var track = e.First("tracks");
        var instrument = e.First("instruments");
        var car = e.First("cars");
        var lego = e.First("legoKits");
        var bundle = e.Obj("bundle");

        var kind = br.ValueKind == JsonValueKind.Object ? FortniteKind.Cosmetic
            : track.ValueKind == JsonValueKind.Object ? FortniteKind.Track
            : instrument.ValueKind == JsonValueKind.Object ? FortniteKind.Instrument
            : car.ValueKind == JsonValueKind.Object ? FortniteKind.Vehicle
            : FortniteKind.Cosmetic;

        var name = bundle.Str("name") ?? br.Str("name") ?? track.Str("title") ?? instrument.Str("name")
            ?? car.Str("name") ?? lego.Str("name");
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string type = bundle.ValueKind == JsonValueKind.Object ? Loc.T("Pack")
            : track.ValueKind == JsonValueKind.Object ? (track.Str("artist") ?? Loc.T("Piste musicale"))
            : (br.ValueKind == JsonValueKind.Object ? br : instrument.ValueKind == JsonValueKind.Object ? instrument : car.ValueKind == JsonValueKind.Object ? car : lego)
                .Obj("type").Str("displayValue") ?? "";

        var rarity = (br.ValueKind == JsonValueKind.Object ? br : instrument.ValueKind == JsonValueKind.Object ? instrument : car)
            .Obj("rarity").Str("value") ?? "";

        var layout = e.Obj("layout");
        var colors = e.Obj("colors");

        // Contenu de l'offre : tous les objets (pack) ou l'objet seul.
        var items = e.Arr("brItems").Concat(e.Arr("instruments")).Concat(e.Arr("cars")).Concat(e.Arr("legoKits"))
            .Select(i => ItemInfo(i))
            .Concat(e.Arr("tracks").Select(t => ItemInfo(t)))
            .Where(i => i.Name.Length > 0)
            .ToList();
        var main = br.ValueKind == JsonValueKind.Object ? br
            : instrument.ValueKind == JsonValueKind.Object ? instrument
            : car.ValueKind == JsonValueKind.Object ? car
            : lego.ValueKind == JsonValueKind.Object ? lego : track;
        const string outfitType = "outfit";

        return new FortniteOffer(
            Id: e.Str("offerId") ?? Guid.NewGuid().ToString(),
            Name: name.Trim(),
            Type: type,
            Kind: kind,
            Section: (layout.Str("name") ?? Loc.T("Autres")).Trim(),
            SectionRank: layout.ValueKind == JsonValueKind.Object ? layout.Int("rank") : int.MinValue,
            SortPriority: e.Int("sortPriority"),
            FinalPrice: e.Int("finalPrice"),
            RegularPrice: e.Int("regularPrice"),
            ImageUrl: PickImage(e, br, track, instrument, car, lego, bundle),
            Banner: e.Obj("banner").Str("value"),
            Color1: colors.Str("color1"),
            Color2: colors.Str("color3") ?? colors.Str("color2"),
            Rarity: rarity)
        {
            Description = main.Str("description")?.Trim() ?? "",
            RarityText = main.Obj("rarity").Str("displayValue") ?? "",
            SetText = main.Obj("set").Str("text") ?? "",
            IntroText = main.Obj("introduction").Str("text") ?? "",
            Items = items,
            VideoId = items.FirstOrDefault(i => i.VideoId is not null && i.Kind == outfitType)?.VideoId
                ?? items.FirstOrDefault(i => i.VideoId is not null)?.VideoId,
        };
    }

    private static FortniteItemInfo ItemInfo(JsonElement item, string? fallbackName = null) => new(
        item.Str("name") ?? item.Str("title") ?? fallbackName ?? "",
        item.Obj("type").Str("displayValue") ?? (item.Str("artist") is { } artist ? artist : ""),
        item.Obj("images").Str("icon") ?? item.Obj("images").Str("smallIcon") ?? item.Obj("images").Str("small")
            ?? item.Obj("images").Str("large") ?? item.Str("albumArt"),
        item.Str("showcaseVideo") is { Length: > 0 } video ? video : null)
    {
        Kind = item.Obj("type").Str("value") ?? "",
    };

    private static string? PickImage(JsonElement e, JsonElement br, JsonElement track, JsonElement instrument,
        JsonElement car, JsonElement lego, JsonElement bundle)
    {
        // Rendu de la boutique (celui du jeu) d'abord, puis les images de l'objet.
        var renders = e.Obj("newDisplayAsset").Arr("renderImages").ToList();
        var render = renders.FirstOrDefault(r => r.Str("productTag") == "Product.BR");
        if (render.ValueKind != JsonValueKind.Object && renders.Count > 0)
            render = renders[0];

        return render.Str("image")
            ?? bundle.Str("image")
            ?? br.Obj("images").Str("featured") ?? br.Obj("images").Str("icon") ?? br.Obj("images").Str("smallIcon")
            ?? track.Str("albumArt")
            ?? instrument.Obj("images").Str("large") ?? instrument.Obj("images").Str("small")
            ?? car.Obj("images").Str("large") ?? car.Obj("images").Str("small")
            ?? lego.Obj("images").Str("large") ?? lego.Obj("images").Str("small");
    }
}
