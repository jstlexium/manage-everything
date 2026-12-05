using System.Text.Json;

namespace AppBureau.Games;

/// <summary>Un niveau ou une variante (chroma) d'un skin : son image et sa vidéo d'aperçu si Riot en fournit une.</summary>
public sealed record ValorantVariant(string Name, string? Image, string? Video, string? Swatch, bool IsChroma);

/// <summary>Fiche d'un skin Valorant : niveaux (effets, animations) et variantes de couleur.</summary>
public sealed record ValorantSkinPreview(string Name, string? Image, IReadOnlyList<ValorantVariant> Levels, IReadOnlyList<ValorantVariant> Chromas);

/// <summary>Un objet d'un pack Valorant (skin, porte-bonheur, carte, tag…).</summary>
public sealed record ValorantBundleEntry(string Id, string Kind, string Name, string? Image, int Price, bool IsSkin);

/// <summary>Aperçus des skins et du contenu des packs, d'après valorant-api.com (base publique de fans).</summary>
public static class ValorantPreviewService
{
    // Types d'objets du serveur de boutique de Riot.
    public const string SkinLevelType = "e7c63390-eda7-46e0-bb7a-a6abdacd2433";
    private const string BuddyType = "dd3bf334-87f3-40bd-b043-682a57a8dc3a";
    private const string CardType = "3f296c07-64c3-494c-923b-fe692a4fa1bd";
    private const string SprayType = "d5f120f8-ff8c-4aac-92ea-f2b5acbe9475";
    private const string TitleType = "de7caa6b-adf7-4588-bbd1-143831e786c6";
    private const string StandardTheme = "5a629df4-4765-0214-bd40-fbb96542941f"; // thème « Standard » (skins par défaut)

    /// <summary>Skin auquel appartient ce niveau (l'identifiant que donne la boutique).</summary>
    public static async Task<ValorantSkinPreview?> SkinAsync(string levelId, string language, CancellationToken ct)
    {
        await ValorantCatalog.GetAsync(language, ct); // garantit le cache des skins
        if (GameHttp.ReadCache($"valorant-skins-{language}.json") is not { } text)
            return null;

        using var doc = JsonDocument.Parse(text);
        foreach (var skin in doc.RootElement.Arr("data"))
        {
            if (!skin.Arr("levels").Any(l => string.Equals(l.Str("uuid"), levelId, StringComparison.OrdinalIgnoreCase)))
                continue;

            var name = skin.Str("displayName") ?? "";
            var chromas = skin.Arr("chromas").Select(c => new ValorantVariant(
                Chroma(c.Str("displayName"), name), c.Str("fullRender") ?? c.Str("displayIcon"), c.Str("streamedVideo"), c.Str("swatch"), true)).ToList();
            // Skins Standard : l'icône du niveau est un « X » générique chez valorant-api → rendu de la variante.
            var standard = string.Equals(skin.Str("themeUuid"), StandardTheme, StringComparison.OrdinalIgnoreCase);
            var levels = skin.Arr("levels").Select((l, i) => new ValorantVariant(
                Level(l.Str("levelItem"), i), standard ? chromas.FirstOrDefault()?.Image : l.Str("displayIcon"), l.Str("streamedVideo"), null, false)).ToList();
            var image = chromas.FirstOrDefault()?.Image ?? skin.Str("displayIcon") ?? levels.FirstOrDefault()?.Image;
            return new ValorantSkinPreview(name, image, levels, chromas.Count > 1 ? chromas : []);
        }
        return null;
    }

    /// <summary>Nom d'un pack dans une langue (null si valorant-api.com ne répond pas).</summary>
    public static async Task<string?> BundleNameAsync(string bundleId, string language, CancellationToken ct)
    {
        try
        {
            using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/bundles/{bundleId}?language={language}", ct);
            return doc.RootElement.Obj("data").Str("displayName");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Nom lisible d'un niveau : « Niveau 1 », puis l'effet qu'il ajoute (VFX, animation, finisher…).</summary>
    private static string Level(string? item, int index)
    {
        var label = Loc.F("Niveau {0}", index + 1);
        var effect = item?.Split("::").LastOrDefault() switch
        {
            "VFX" => Loc.T("effets visuels"),
            "Animation" => Loc.T("animation"),
            "Finisher" => Loc.T("finisher"),
            "SoundEffects" => Loc.T("sons"),
            "KillCounter" => Loc.T("compteur d'éliminations"),
            "KillBanner" => Loc.T("bannière d'élimination"),
            "InspectAndKill" => Loc.T("inspection et éliminations"),
            "Randomizer" => Loc.T("aléatoire"),
            "TopFrag" => Loc.T("top frag"),
            "AttackerDefenderSwap" => Loc.T("change selon le camp"),
            _ => null,
        };
        return effect is null ? label : $"{label} · {effect}";
    }

    /// <summary>« Vandal Prime (Variante 2 Bleu) » → « Variante 2 Bleu ».</summary>
    private static string Chroma(string? name, string skin)
    {
        if (string.IsNullOrEmpty(name))
            return Loc.T("Variante");
        var open = name.LastIndexOf('(');
        return open >= 0 && name.EndsWith(')') ? name[(open + 1)..^1].Trim() : name.Replace(skin, "").Trim() is { Length: > 0 } rest ? rest : Loc.T("Base");
    }

    /// <summary>Contenu d'un pack (objets donnés par la boutique) avec noms et images.</summary>
    public static async Task<List<ValorantBundleEntry>> BundleAsync(IReadOnlyList<ValorantBundleItemRef> items, string language, CancellationToken ct)
    {
        var catalog = await ValorantCatalog.GetAsync(language, ct);
        var result = new List<ValorantBundleEntry>();
        foreach (var (type, id, price) in items.Select(i => (i.Type, i.Id, i.Price)))
        {
            if (type.Equals(SkinLevelType, StringComparison.OrdinalIgnoreCase))
            {
                var skin = catalog.Skin(id, price, price, 0);
                result.Add(new ValorantBundleEntry(id, Loc.T("Skin"), skin.Name, skin.ImageUrl, price, true));
                continue;
            }

            var (kind, path, imageField) = type.ToLowerInvariant() switch
            {
                BuddyType => (Loc.T("Porte-bonheur"), "buddies/levels", "displayIcon"),
                CardType => (Loc.T("Carte de joueur"), "playercards", "largeArt"),
                SprayType => (Loc.T("Tag"), "sprays", "fullTransparentIcon"),
                TitleType => (Loc.T("Titre"), "playertitles", ""),
                _ => (Loc.T("Objet"), "", ""),
            };
            string name = kind;
            string? image = null;
            if (path.Length > 0)
            {
                try
                {
                    using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/{path}/{id}?language={language}", ct);
                    var data = doc.RootElement.Obj("data");
                    name = data.Str("titleText") ?? data.Str("displayName") ?? kind;
                    image = imageField.Length > 0 ? data.Str(imageField) ?? data.Str("displayIcon") : null;
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException)
                {
                }
            }
            result.Add(new ValorantBundleEntry(id, kind, name, image, price, false));
        }
        // Skins d'abord (les plus chers en tête), puis le reste.
        return result.OrderByDescending(e => e.IsSkin).ThenByDescending(e => e.Price).ToList();
    }
}
