using System.Text.Json;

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
                            catalog._chromaImages[chromaId] = ch.Str("fullRender") ?? ch.Str("displayIcon");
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
