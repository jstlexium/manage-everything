using System.Text.Json;
using System.Text.Json.Nodes;

namespace AppBureau.Games;

/// <summary>Une arme et le skin qui y est équipé.</summary>
public sealed record ValorantEquipped(string WeaponId, string SkinId, string ChromaId);

/// <summary>
/// Casier Valorant d'un compte, tel que Riot le donne : identifiants seulement (noms et images viennent du catalogue).
/// Gardé sur disque par compte, pour l'afficher même quand le Riot Client est fermé.
/// </summary>
public sealed record ValorantLocker(
    string Puuid,
    DateTimeOffset FetchedAt,
    IReadOnlyList<string> OwnedLevels,
    IReadOnlyList<string> OwnedChromas,
    IReadOnlyList<ValorantEquipped> Equipped,
    string? PlayerCardId,
    int AccountLevel);

/// <summary>Un skin possédé, prêt à afficher.</summary>
public sealed record ValorantOwnedSkin(
    string SkinId, string Name, string WeaponId, string WeaponName, int WeaponOrder, string? ImageUrl,
    string? TierIcon, string? TierColor, int TierRank, int LevelsOwned, int LevelsTotal, int ChromasOwned, int ChromasTotal,
    bool IsEquipped, string? FirstLevelId = null);

/// <summary>Une arme du casier avec son skin équipé.</summary>
public sealed record ValorantLoadoutSlot(string WeaponId, string WeaponName, int WeaponOrder, string SkinName, string? ImageUrl,
    string? TierColor, bool IsStandard, string Category = "");

/// <summary>
/// Casier (collection) Valorant : skins possédés et skins équipés, lus à travers le Riot Client de ce PC
/// (mêmes jetons que la boutique, en lecture seule). Noms, images et éditions : valorant-api.com.
/// </summary>
public static class ValorantLockerService
{
    private const string SkinLevelType = "e7c63390-eda7-46e0-bb7a-a6abdacd2433";
    private const string ChromaType = "3ad1b2b2-acdb-4524-852f-954a76ddae0a";
    private const string CacheName = "valorant-lockers.json";

    /// <summary>Casiers déjà lus, par compte.</summary>
    public static ValorantLocker? Load(string puuid)
    {
        try
        {
            if (GameHttp.ReadCache(CacheName) is { } text
                && JsonSerializer.Deserialize<List<ValorantLocker>>(text) is { } list)
                return list.FirstOrDefault(l => l.Puuid == puuid);
        }
        catch
        {
        }
        return null;
    }

    public static void Forget(string puuid) => Save(All().Where(l => l.Puuid != puuid));

    private static List<ValorantLocker> All()
    {
        try
        {
            if (GameHttp.ReadCache(CacheName) is { } text
                && JsonSerializer.Deserialize<List<ValorantLocker>>(text) is { } list)
                return list;
        }
        catch
        {
        }
        return [];
    }

    private static void Save(IEnumerable<ValorantLocker> lockers) =>
        GameHttp.WriteCache(CacheName, JsonSerializer.Serialize(lockers.ToList()));

    /// <summary>Lit le casier du compte connecté dans le Riot Client.</summary>
    public static async Task<ValorantLocker> FetchAsync(CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);

        async Task<List<string>> Owned(string type)
        {
            using var doc = await api.GetAsync($"{api.Pd}/store/v1/entitlements/{api.Puuid}/{type}", ct);
            return doc.RootElement.Arr("Entitlements").Select(e => e.Str("ItemID")).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var levels = await Owned(SkinLevelType);
        var chromas = await Owned(ChromaType);

        var equipped = new List<ValorantEquipped>();
        string? card = null;
        var accountLevel = 0;
        // Équipement : v3 (v2 répond 404 depuis fin 2026), v2 en secours. Facultatif : sans lui, les skins s'affichent quand même.
        foreach (var version in new[] { "v3", "v2" })
        {
            try
            {
                using var loadout = await api.GetAsync($"{api.Pd}/personalization/{version}/players/{api.Puuid}/playerloadout", ct);
                foreach (var gun in loadout.RootElement.Arr("Guns"))
                    if (gun.Str("ID") is { } weapon)
                        equipped.Add(new ValorantEquipped(weapon, gun.Str("SkinID") ?? "", gun.Str("ChromaID") ?? ""));
                var identity = loadout.RootElement.Obj("Identity");
                card = identity.Str("PlayerCardID");
                accountLevel = identity.Int("AccountLevel");
                break;
            }
            catch (Exception ex) when (ex is ValorantException or JsonException)
            {
            }
        }

        var locker = new ValorantLocker(api.Puuid, DateTimeOffset.UtcNow, levels, chromas, equipped, card, accountLevel);
        Save(All().Where(l => l.Puuid != locker.Puuid).Prepend(locker));
        return locker;
    }

    /// <summary>
    /// Objets possédés (ids) du compte connecté dans le Riot Client, pour les types donnés (skins, cartes, tags…).
    /// Null si le Riot Client est fermé ou connecté sur un autre compte que <paramref name="puuid"/>.
    /// </summary>
    public static async Task<HashSet<string>?> OwnedAsync(string puuid, IEnumerable<string> types, CancellationToken ct)
    {
        try
        {
            var api = await ValorantStoreService.ConnectAsync(ct);
            if (api.Puuid != puuid)
                return null;
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in types.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                using var doc = await api.GetAsync($"{api.Pd}/store/v1/entitlements/{api.Puuid}/{type}", ct);
                owned.UnionWith(doc.RootElement.Arr("Entitlements").Select(e => e.Str("ItemID")).OfType<string>());
            }
            return owned;
        }
        catch (Exception ex) when (ex is ValorantException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Skins possédés (un par skin, toutes armes), triés par arme puis par édition.</summary>
    public static List<ValorantOwnedSkin> OwnedSkins(ValorantLocker locker, ValorantWeaponCatalog catalog)
    {
        var levels = locker.OwnedLevels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chromas = locker.OwnedChromas.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var equipped = locker.Equipped.Select(e => e.SkinId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = new List<ValorantOwnedSkin>();
        foreach (var skin in catalog.Skins)
        {
            var owned = skin.Levels.Count(levels.Contains);
            if (owned == 0)
                continue;
            var weapon = catalog.Weapon(skin.WeaponId);
            var tier = catalog.Tier(skin.TierId);
            // Le 1er chroma est la version de base (toujours possédée avec le skin).
            var chromasOwned = 1 + skin.Chromas.Skip(1).Count(chromas.Contains);
            result.Add(new ValorantOwnedSkin(skin.Id, skin.Name, skin.WeaponId, weapon.Name, weapon.Order, skin.Image,
                tier.Icon, tier.Color, tier.Rank, owned, skin.Levels.Count, chromasOwned, Math.Max(1, skin.Chromas.Count),
                equipped.Contains(skin.Id), skin.Levels.FirstOrDefault()));
        }
        return result.OrderBy(s => s.WeaponOrder).ThenByDescending(s => s.TierRank).ThenBy(s => s.Name).ToList();
    }

    /// <summary>
    /// Toutes les armes du jeu, dans l'ordre du casier, avec le skin équipé (standard si le casier ne dit rien).
    /// </summary>
    public static List<ValorantLoadoutSlot> Loadout(ValorantLocker locker, ValorantWeaponCatalog catalog)
    {
        var equipped = locker.Equipped.ToDictionary(e => e.WeaponId, StringComparer.OrdinalIgnoreCase);
        return catalog.Weapons.Select(weapon =>
        {
            var e = equipped.GetValueOrDefault(weapon.Id);
            var skin = e is null ? null : catalog.Skin(e.SkinId);
            var image = (e is null ? null : catalog.ChromaImage(e.ChromaId)) ?? skin?.Image ?? weapon.Image;
            var standard = skin is null || skin.TierId is null;
            return new ValorantLoadoutSlot(weapon.Id, weapon.Name, weapon.Order, skin?.Name ?? weapon.Name, image,
                skin is null ? null : catalog.Tier(skin.TierId).Color, standard, weapon.Category);
        }).ToList();
    }

    /// <summary>Le skin standard d'une arme (toujours possédé), pour la liste des skins de cette arme.</summary>
    public static ValorantOwnedSkin? StandardSkin(ValorantLocker locker, ValorantWeaponCatalog catalog, string weaponId)
    {
        var weapon = catalog.Weapon(weaponId);
        if (weapon.DefaultSkinId is not { } id || catalog.Skin(id) is not { } skin)
            return null;
        var equipped = locker.Equipped.FirstOrDefault(e => string.Equals(e.WeaponId, weaponId, StringComparison.OrdinalIgnoreCase));
        var isEquipped = equipped is null || string.Equals(equipped.SkinId, id, StringComparison.OrdinalIgnoreCase)
                         || catalog.Skin(equipped.SkinId) is null;
        // L'icône du skin standard est un « X » générique chez valorant-api : on prend celle de l'arme.
        return new ValorantOwnedSkin(skin.Id, skin.Name, weaponId, weapon.Name, weapon.Order, weapon.Image ?? skin.Image,
            null, null, -1, 1, 1, 1, 1, isEquipped, skin.Levels.FirstOrDefault());
    }
}

/// <summary>Un cosmétique possédé (carte, titre, tag, flex) et s'il est équipé.</summary>
public sealed record ValorantCosmetic(string Id, string Name, string? Image, bool IsEquipped);

/// <summary>Un genre de cosmétiques possédés ; Slots = noms des emplacements de la roue (tags, flex), vide pour carte et titre.</summary>
public sealed record ValorantCosmeticGroup(string Kind, string TypeId, string Title, IReadOnlyList<ValorantCosmetic> Items,
    IReadOnlyList<string> Slots)
{
    /// <summary>Objet équipé (carte, titre), sinon le nombre possédé.</summary>
    public string Current => Kind is "card" or "title" && Items.FirstOrDefault(i => i.IsEquipped) is { } on
        ? on.Name
        : Loc.Plural(Items.Count, "{0} possédé", "{0} possédés");
}

/// <summary>
/// Changer le casier comme dans le salon du jeu (sans lancer le jeu, Riot Client connecté) : on relit playerloadout,
/// on le modifie et on le renvoie (PUT, même version). Cosmétiques possédés : entitlements + valorant-api.com.
/// Favoris (liste de souhaits) : skins choisis, possédés ou non, gardés sur ce PC.
/// </summary>
public static class ValorantLoadoutService
{
    private const string WishlistName = "valorant-wishlist.json";

    // [genre, type Riot, titre, chemin valorant-api] : cartes, titres, tags, flex.
    private static readonly (string Kind, string Type, string Title, string Path)[] Kinds =
    [
        ("card", "3f296c07-64c3-494c-923b-fe692a4fa1bd", "Cartes de joueur", "playercards"),
        ("title", "de7caa6b-adf7-4588-bbd1-143831e786c6", "Titres", "playertitles"),
        ("spray", "d5f120f8-ff8c-4aac-92ea-f2b5acbe9475", "Tags", "sprays"),
        ("flex", "03a572de-4234-31ed-d344-ababa488f981", "Flex", "flex"),
    ];

    // Ancien « skin tracker » (liste séparée), fusionné dans les favoris une fois au lancement.
    private const string TrackedName = "valorant-tracked.json";

    static ValorantLoadoutService()
    {
        var old = ReadSet(TrackedName);
        if (old.Count == 0)
            return;
        var wish = ReadSet(WishlistName);
        wish.UnionWith(old);
        // Une exception ici rendrait la classe inutilisable (TypeInitializationException) : réessayé au lancement suivant.
        try
        {
            GameHttp.WriteCache(WishlistName, JsonSerializer.Serialize(wish.ToList()));
            GameHttp.WriteCache(TrackedName, "[]");
        }
        catch
        {
        }
    }

    public static HashSet<string> Wishlist() => ReadSet(WishlistName);

    /// <summary>Ajoute ou retire un skin des favoris ; vrai s'il y est maintenant.</summary>
    public static bool ToggleWish(string skinId) => ToggleSet(WishlistName, skinId);

    private static HashSet<string> ReadSet(string name)
    {
        try
        {
            if (GameHttp.ReadCache(name) is { } text && JsonSerializer.Deserialize<List<string>>(text) is { } list)
                return new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static bool ToggleSet(string name, string skinId)
    {
        var set = ReadSet(name);
        var now = set.Add(skinId) || !set.Remove(skinId);
        GameHttp.WriteCache(name, JsonSerializer.Serialize(set.ToList()));
        return now;
    }

    /// <summary>Équipe un skin (niveau et variante donnés) sur son arme.</summary>
    public static Task EquipSkinAsync(string weaponId, string skinId, string levelId, string chromaId, CancellationToken ct) =>
        UpdateAsync(loadout =>
        {
            var gun = loadout["Guns"]?.AsArray().OfType<JsonObject>()
                          .FirstOrDefault(g => string.Equals((string?)g["ID"], weaponId, StringComparison.OrdinalIgnoreCase))
                      ?? throw new ValorantException(ValorantError.Failed, Loc.T("Arme absente du casier renvoyé par Riot."));
            gun["SkinID"] = skinId;
            gun["SkinLevelID"] = levelId;
            gun["ChromaID"] = chromaId;
        }, ct);

    /// <summary>Équipe une carte ou un titre ; un tag ou un flex à l'emplacement <paramref name="slot"/> de la roue.</summary>
    public static Task EquipCosmeticAsync(ValorantCosmeticGroup group, string itemId, int slot, CancellationToken ct) =>
        UpdateAsync(loadout =>
        {
            switch (group.Kind)
            {
                case "card":
                    loadout["Identity"]!["PlayerCardID"] = itemId;
                    break;
                case "title":
                    loadout["Identity"]!["PlayerTitleID"] = itemId;
                    break;
                default:
                    var (list, idKey) = Expressions(loadout, group.Kind);
                    if (list is null || slot < 0 || slot >= list.Count || list[slot] is not JsonObject entry)
                        throw new ValorantException(ValorantError.Failed, Loc.T("Emplacement introuvable dans le casier renvoyé par Riot."));
                    entry[idKey] = itemId;
                    if (idKey == "AssetID")
                        entry["TypeID"] = group.TypeId;
                    else
                        entry["SprayLevelID"] = null;
                    break;
            }
        }, ct);

    /// <summary>Roue des expressions : ActiveExpressions (v3, tags et flex), sinon les tags de v2.</summary>
    private static (JsonArray? List, string IdKey) Expressions(JsonObject loadout, string kind)
    {
        if (loadout["ActiveExpressions"] is JsonArray { Count: > 0 } active)
            return (active, "AssetID");
        if (kind != "spray")
            return (null, "");
        if (loadout["Sprays"] is JsonObject sprays && sprays["SpraySelections"] is JsonArray selections)
            return (selections, "SprayID");
        return (loadout["Sprays"] as JsonArray, "SprayID");
    }

    private static async Task UpdateAsync(Action<JsonObject> change, CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);
        foreach (var version in new[] { "v3", "v2" })
        {
            var url = $"{api.Pd}/personalization/{version}/players/{api.Puuid}/playerloadout";
            string text;
            try
            {
                using var doc = await api.GetAsync(url, ct);
                text = doc.RootElement.GetRawText();
            }
            catch (ValorantException) when (version == "v3")
            {
                continue;
            }
            var loadout = JsonNode.Parse(text)!.AsObject();
            change(loadout);
            using var _ = await ValorantStoreService.SendJsonAsync(api, HttpMethod.Put, url, loadout.ToJsonString(), ct);
            return;
        }
    }

    /// <summary>Cartes, titres, tags et flex possédés par le compte connecté, avec ceux équipés (Riot Client ouvert).</summary>
    public static async Task<(string Puuid, List<ValorantCosmeticGroup> Groups)> CosmeticsAsync(string language, CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);
        JsonElement loadout = default;
        JsonDocument? doc = null;
        foreach (var version in new[] { "v3", "v2" })
        {
            try
            {
                doc = await api.GetAsync($"{api.Pd}/personalization/{version}/players/{api.Puuid}/playerloadout", ct);
                loadout = doc.RootElement;
                break;
            }
            catch (ValorantException) when (version == "v3")
            {
            }
        }
        using var owner = doc;
        var identity = loadout.Obj("Identity");
        var equipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in new[] { identity.Str("PlayerCardID"), identity.Str("PlayerTitleID") })
            if (id is not null)
                equipped.Add(id);
        // Roue : noms des emplacements remplis plus tard (id → nom).
        var wheel = new List<string>();
        var active = loadout.Arr("ActiveExpressions").ToList();
        if (active.Count > 0)
            wheel = active.Select(e => e.Str("AssetID") ?? "").ToList();
        else
            wheel = loadout.Obj("Sprays").Arr("SpraySelections").Concat(loadout.Arr("Sprays")).Select(e => e.Str("SprayID") ?? "").ToList();
        equipped.UnionWith(wheel.Where(w => w.Length > 0));

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = new List<ValorantCosmeticGroup>();
        foreach (var (kind, type, title, path) in Kinds)
        {
            HashSet<string> owned;
            try
            {
                using var ent = await api.GetAsync($"{api.Pd}/store/v1/entitlements/{api.Puuid}/{type}", ct);
                owned = ent.RootElement.Arr("Entitlements").Select(e => e.Str("ItemID")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (ValorantException)
            {
                continue;
            }
            var list = await CachedListAsync(path, language, ct);
            if (list is null)
                continue;
            using var data = JsonDocument.Parse(list);
            var items = new List<ValorantCosmetic>();
            foreach (var d in data.RootElement.Arr("data"))
            {
                if (d.Str("uuid") is not { } id)
                    continue;
                var name = d.Str("titleText") ?? d.Str("displayName");
                if (name is not null)
                    names[id] = name;
                if (!owned.Contains(id) || string.IsNullOrEmpty(name))
                    continue;
                var image = kind switch
                {
                    "card" => d.Str("smallArt") ?? d.Str("displayIcon"),
                    "spray" => d.Str("fullTransparentIcon") ?? d.Str("displayIcon"),
                    "flex" => d.Str("displayIcon"),
                    _ => null,
                };
                items.Add(new ValorantCosmetic(id, name, image, equipped.Contains(id)));
            }
            if (items.Count == 0)
                continue;
            var slots = kind is "spray" or "flex" && (active.Count > 0 || kind == "spray")
                ? wheel.Select((w, i) => Loc.F("Emplacement {0} : {1}", i + 1, names.GetValueOrDefault(w) ?? (w.Length > 0 ? Loc.T("Autre") : Loc.T("Vide")))).ToList()
                : [];
            groups.Add(new ValorantCosmeticGroup(kind, type, Loc.T(title),
                items.OrderByDescending(i => i.IsEquipped).ThenBy(i => i.Name).ToList(), slots));
        }
        // Noms de la roue : les listes sont lues après la roue, on refait les libellés avec tous les noms.
        return (api.Puuid, groups.Select(g => g.Slots.Count == 0 ? g : g with
        {
            Slots = wheel.Select((w, i) => Loc.F("Emplacement {0} : {1}", i + 1, names.GetValueOrDefault(w) ?? (w.Length > 0 ? Loc.T("Autre") : Loc.T("Vide")))).ToList(),
        }).ToList());
    }

    private static async Task<string?> CachedListAsync(string path, string language, CancellationToken ct)
    {
        var name = $"valorant-{path}-{language}.json";
        var file = GameHttp.CachePath(name);
        if (File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-3))
            return GameHttp.ReadCache(name);
        try
        {
            var text = await GameHttp.Client.GetStringAsync($"https://valorant-api.com/v1/{path}?language={language}", ct);
            GameHttp.WriteCache(name, text);
            return text;
        }
        catch (HttpRequestException)
        {
            return GameHttp.ReadCache(name);
        }
    }
}

/// <summary>Armes, skins, chromas et éditions de valorant-api.com (gardés 3 jours sur disque).</summary>
public sealed class ValorantWeaponCatalog
{
    /// <summary>Une arme : catégorie du casier (Sidearm, SMG, Rifle…) et skin standard.</summary>
    public sealed record WeaponInfo(string Id, string Name, int Order, string? Image, string Category = "", string? DefaultSkinId = null);

    public sealed record SkinInfo(string Id, string Name, string WeaponId, string? TierId, string? Image,
        IReadOnlyList<string> Levels, IReadOnlyList<string> Chromas);

    public sealed record TierInfo(string? Icon, string? Color, int Rank);

    private static readonly Dictionary<string, ValorantWeaponCatalog> Loaded = [];

    // Ordre des catégories dans le casier du jeu.
    private static readonly string[] CategoryOrder =
        ["Sidearm", "SMG", "Shotgun", "Rifle", "Sniper", "Heavy", "Melee"];

    private readonly Dictionary<string, WeaponInfo> _weapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SkinInfo> _skins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _chromaImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _chromaNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TierInfo> _tiers = new(StringComparer.OrdinalIgnoreCase);
    private string? _cardImage;
    private string? _cardId;

    public IEnumerable<SkinInfo> Skins => _skins.Values;

    /// <summary>Toutes les armes, dans l'ordre du casier du jeu.</summary>
    public IEnumerable<WeaponInfo> Weapons => _weapons.Values.OrderBy(w => w.Order);

    public WeaponInfo Weapon(string id) =>
        _weapons.TryGetValue(id, out var w) ? w : new WeaponInfo(id, Loc.T("Arme"), 99999, null);

    public SkinInfo? Skin(string id) => _skins.GetValueOrDefault(id);

    public string? ChromaImage(string id) => _chromaImages.GetValueOrDefault(id);

    /// <summary>Nom court d'une variante (« Rouge » pour « Vandal Prime (Rouge) ») ; « Base » sans parenthèses.</summary>
    public string ChromaName(string id)
    {
        var n = _chromaNames.GetValueOrDefault(id) ?? "";
        var open = n.LastIndexOf('(');
        return open >= 0 && n.EndsWith(')') ? n[(open + 1)..^1].Trim() : Loc.T("Base");
    }

    /// <summary>« Skin favori aléatoire » de chaque arme : pas un vrai skin.</summary>
    public bool IsRandom(string skinId) => _random.Contains(skinId);
    private readonly HashSet<string> _random = new(StringComparer.OrdinalIgnoreCase);

    public TierInfo Tier(string? id) => id is not null && _tiers.TryGetValue(id, out var t) ? t : new TierInfo(null, null, 0);

    public static async Task<ValorantWeaponCatalog> GetAsync(string language, CancellationToken ct)
    {
        if (Loaded.TryGetValue(language, out var ready))
            return ready;

        var catalog = new ValorantWeaponCatalog();
        var weapons = await CachedAsync($"valorant-weapons-{language}.json", $"https://valorant-api.com/v1/weapons?language={language}", ct);
        if (weapons is not null)
        {
            using var doc = JsonDocument.Parse(weapons);
            foreach (var w in doc.RootElement.Arr("data"))
            {
                if (w.Str("uuid") is not { } weaponId)
                    continue;
                var category = (w.Str("category") ?? "").Split("::").Last();
                // Dans une catégorie, le jeu range les armes par prix (Classic, Shorty, Frenzy, Ghost, Sheriff).
                var cost = w.Obj("shopData").Int("cost");
                var order = (Array.IndexOf(CategoryOrder, category) is var c and >= 0 ? c : 9) * 10000 + cost;
                catalog._weapons[weaponId] = new WeaponInfo(weaponId, w.Str("displayName") ?? "", order, w.Str("displayIcon"),
                    category, w.Str("defaultSkinUuid"));

                foreach (var s in w.Arr("skins"))
                {
                    if (s.Str("uuid") is not { } skinId)
                        continue;
                    var chromas = s.Arr("chromas").ToList();
                    foreach (var ch in chromas)
                        if (ch.Str("uuid") is { } chromaId)
                        {
                            catalog._chromaImages[chromaId] = ch.Str("fullRender") ?? ch.Str("displayIcon");
                            catalog._chromaNames[chromaId] = ch.Str("displayName") ?? "";
                        }
                    if ((s.Str("assetPath") ?? "").Contains("Random", StringComparison.OrdinalIgnoreCase))
                        catalog._random.Add(skinId);
                    var levels = s.Arr("levels").ToList();
                    var image = s.Str("displayIcon")
                                ?? levels.Select(l => l.Str("displayIcon")).FirstOrDefault(i => i is not null)
                                ?? chromas.Select(ch => ch.Str("fullRender")).FirstOrDefault(i => i is not null);
                    catalog._skins[skinId] = new SkinInfo(skinId, s.Str("displayName") ?? "", weaponId, s.Str("contentTierUuid"), image,
                        levels.Select(l => l.Str("uuid")).OfType<string>().ToList(),
                        chromas.Select(ch => ch.Str("uuid")).OfType<string>().ToList());
                }
            }
        }

        var tiers = await CachedAsync("valorant-tiers.json", "https://valorant-api.com/v1/contenttiers", ct);
        if (tiers is not null)
        {
            using var doc = JsonDocument.Parse(tiers);
            foreach (var t in doc.RootElement.Arr("data"))
                if (t.Str("uuid") is { } id)
                    catalog._tiers[id] = new TierInfo(t.Str("displayIcon"), t.Str("highlightColor"), t.Int("rank"));
        }

        Loaded[language] = catalog;
        return catalog;
    }

    /// <summary>Image large de la carte de joueur (bandeau du casier).</summary>
    public async Task<string?> CardImageAsync(string? cardId, CancellationToken ct)
    {
        if (cardId is null)
            return null;
        if (cardId == _cardId)
            return _cardImage;
        try
        {
            using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/playercards/{cardId}", ct);
            _cardImage = doc.RootElement.Obj("data").Str("wideArt");
            _cardId = cardId;
            return _cardImage;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    private static async Task<string?> CachedAsync(string name, string url, CancellationToken ct)
    {
        var path = GameHttp.CachePath(name);
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-3))
            return GameHttp.ReadCache(name);
        try
        {
            var text = await GameHttp.Client.GetStringAsync(url, ct);
            GameHttp.WriteCache(name, text);
            return text;
        }
        catch (HttpRequestException)
        {
            return GameHttp.ReadCache(name);
        }
    }
}
