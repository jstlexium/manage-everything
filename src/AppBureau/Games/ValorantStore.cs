using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Games;

/// <summary>Offre de skin : <paramref name="Id"/> = niveau (ce que Riot vend), <paramref name="SkinId"/> = skin (favoris).</summary>
public sealed record ValorantSkin(string Id, string Name, string? ImageUrl, int Price, int BasePrice, int DiscountPercent,
    string? TierIcon, string? TierColor, string? SkinId = null);

/// <summary>Objet d'un pack, tel que la boutique le donne (type, identifiant, prix à l'unité).</summary>
public sealed record ValorantBundleItemRef(string Type, string Id, int Price);

public sealed record ValorantBundle(string Id, string Name, string? ImageUrl, int Price, int BasePrice, DateTimeOffset EndsAt,
    IReadOnlyList<ValorantBundleItemRef>? Items = null);

/// <summary>Boutique personnelle d'un joueur, telle que le Riot Client la donne. Ne contient aucun jeton.</summary>
public sealed record ValorantStorefront(
    string Puuid,
    string Player,
    DateTimeOffset FetchedAt,
    IReadOnlyList<ValorantSkin> Daily,
    DateTimeOffset DailyEndsAt,
    IReadOnlyList<ValorantBundle> Bundles,
    IReadOnlyList<ValorantSkin> NightMarket,
    DateTimeOffset? NightMarketEndsAt,
    int? ValorantPoints,
    int? Radianite,
    int? KingdomCredits);

public enum ValorantError
{
    /// <summary>Riot Client fermé (pas de lockfile).</summary>
    NotRunning,

    /// <summary>Riot Client ouvert mais aucun compte connecté.</summary>
    NotLoggedIn,
    Failed,
}

public sealed class ValorantException(ValorantError kind, string message) : Exception(message)
{
    public ValorantError Kind { get; } = kind;
}

/// <summary>
/// Boutique Valorant personnelle (4 skins du jour, packs, marché nocturne, porte-monnaie).
///
/// Comment : on lit le lockfile du Riot Client de CE PC (port + mot de passe de son API locale), on lui
/// demande les jetons de la session déjà ouverte, puis on interroge le serveur de boutique de Riot.
/// L'app ne voit ni ne stocke jamais le mot de passe du compte ; les jetons restent en mémoire.
/// Ce sont des API non officielles (celles qu'utilise le jeu) : en lecture seule, mais Riot peut les changer.
/// Noms et images des skins : valorant-api.com (base publique de fans).
/// </summary>
public static class ValorantStoreService
{
    private const string VpId = "85ad13f7-3d1b-5128-9eb2-7cd8ee0b5741";
    private const string RadianiteId = "e59aa87c-4cbf-517a-5983-6e81511be9b7";
    private const string KingdomId = "85ca954a-41f2-ce94-9b45-8ca3dd39a00d";
    private const string CacheName = "valorant-accounts.json";

    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string LockfilePath = Path.Combine(LocalAppData, "Riot Games", "Riot Client", "Config", "lockfile");
    private static readonly string ShooterLogPath = Path.Combine(LocalAppData, "VALORANT", "Saved", "Logs", "ShooterGame.log");

    // Plateforme annoncée au serveur, comme le fait le jeu (JSON en base 64).
    private static readonly string ClientPlatform = Convert.ToBase64String(Encoding.UTF8.GetBytes(
        """{"platformType":"PC","platformOS":"Windows","platformOSVersion":"10.0.19042.1.256.64bit","platformChipset":"Unknown"}"""));

    private static readonly string ConsolePlatform = Convert.ToBase64String(Encoding.UTF8.GetBytes(
        """{"platformType":"xbox","platformOS":"xbox","platformOSVersion":"10.0","platformChipset":"Unknown"}"""));

    // L'API locale du Riot Client a un certificat auto-signé : accepté pour 127.0.0.1 uniquement.
    private static readonly HttpClient Local = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, _) => request.RequestUri?.Host == "127.0.0.1",
    })
    { Timeout = TimeSpan.FromSeconds(10) };

    private static readonly JsonSerializerOptions CacheJson = new() { WriteIndented = false };

    /// <summary>Le Riot Client tourne-t-il (lockfile présent) ?</summary>
    public static bool IsRiotClientRunning => File.Exists(LockfilePath);

    /// <summary>
    /// Dernière boutique de chaque compte vu dans le Riot Client, la plus récente d'abord.
    /// L'app garde seulement ces boutiques (aucun jeton, aucun mot de passe).
    /// </summary>
    public static List<ValorantStorefront> LoadAccounts()
    {
        try
        {
            if (GameHttp.ReadCache(CacheName) is { } text
                && JsonSerializer.Deserialize<List<ValorantStorefront>>(text, CacheJson) is { } list)
                return list.Where(s => !string.IsNullOrEmpty(s.Puuid)).OrderByDescending(s => s.FetchedAt).ToList();
        }
        catch
        {
            // Fichier abîmé ou ancien format : on repart de zéro.
        }
        return [];
    }

    /// <summary>Retire un compte de la liste (sa boutique enregistrée est effacée).</summary>
    public static void Forget(string puuid) =>
        SaveAccounts(LoadAccounts().Where(s => s.Puuid != puuid));

    private static void Remember(ValorantStorefront store)
    {
        SaveAccounts(LoadAccounts().Where(s => s.Puuid != store.Puuid).Prepend(store));
        NotifyFavorites(store);
    }

    /// <summary>Favoris (casier) en vente dans cette boutique : offres du jour et marché nocturne ouvert.</summary>
    public static List<ValorantSkin> Favorites(ValorantStorefront store)
    {
        var wish = ValorantLoadoutService.Wishlist();
        var night = store.NightMarketEndsAt > DateTimeOffset.UtcNow ? store.NightMarket : [];
        return store.Daily.Concat(night).Where(s => s.SkinId is not null && wish.Contains(s.SkinId)).ToList();
    }

    /// <summary>Un favori vient d'arriver dans la boutique d'un compte (une fois par offre) : (boutique, favoris en vente).</summary>
    public static event Action<ValorantStorefront, List<ValorantSkin>>? FavoritesInShop;

    private static void NotifyFavorites(ValorantStorefront store)
    {
        var hits = Favorites(store);
        // Clé par offre : compte, fin de l'offre arrondie à l'heure (recalculée à chaque lecture), skin.
        var keys = hits.Select(s => $"{store.Puuid}:{Math.Round(store.DailyEndsAt.ToUnixTimeSeconds() / 3600.0)}:{s.Id}").ToList();
        var seen = AppSettings.Current.FavoritesNotified;
        if (keys.All(seen.Contains))
            return;
        seen.RemoveAll(k => k.StartsWith(store.Puuid + ":"));
        seen.AddRange(keys);
        AppSettings.Current.Save();
        FavoritesInShop?.Invoke(store, hits);
    }

    private static void SaveAccounts(IEnumerable<ValorantStorefront> stores) =>
        GameHttp.WriteCache(CacheName, JsonSerializer.Serialize(stores.ToList(), CacheJson));

    /// <summary>Riot Client de ce PC (pour le bouton « Ouvrir le Riot Client »), d'après RiotClientInstalls.json.</summary>
    public static string? RiotClientPath()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games", "RiotClientInstalls.json");
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var key in new[] { "rc_default", "rc_live" })
                    if (doc.RootElement.Str(key) is { } path && File.Exists(path))
                        return path;
            }
        }
        catch
        {
        }
        var fallback = @"C:\Riot Games\Riot Client\RiotClientServices.exe";
        return File.Exists(fallback) ? fallback : null;
    }

    /// <summary>Session du compte connecté dans le Riot Client : de quoi interroger les serveurs de Riot (jetons en mémoire seulement).</summary>
    internal sealed record RiotApi(string Puuid, string Player, string Pd, string AccessToken, string Entitlement, string Version, string Glz)
    {
        /// <summary>Vrai : en-tête de plateforme console → Riot renvoie l'historique et les rangs console (Xbox / PlayStation).</summary>
        public bool Console { get; init; }

        public HttpRequestMessage Request(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
            request.Headers.Add("X-Riot-Entitlements-JWT", Entitlement);
            request.Headers.Add("X-Riot-ClientPlatform", Console ? ConsolePlatform : ClientPlatform);
            request.Headers.Add("X-Riot-ClientVersion", Version);
            return request;
        }

        /// <summary>GET sur un serveur de Riot ; erreur lisible si la réponse n'est pas 2xx.</summary>
        public async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
        {
            using var response = await SendAsync(Request(HttpMethod.Get, url), ct);
            return await ReadStoreAsync(response, ct);
        }

        /// <summary>Comme GetAsync, mais null si Riot répond 404 (ressource absente).</summary>
        public async Task<JsonDocument?> GetOrNullAsync(string url, CancellationToken ct)
        {
            using var response = await SendAsync(Request(HttpMethod.Get, url), ct);
            return response.StatusCode == HttpStatusCode.NotFound ? null : await ReadStoreAsync(response, ct);
        }
    }

    /// <summary>
    /// Ouverture du prochain marché nocturne. Riot ne la donne pas avant l'ouverture : elle est tenue à la main dans
    /// docs/nightmarket.json du dépôt (« start » en ISO 8601, null si inconnue).
    /// </summary>
    public static async Task<DateTimeOffset?> NextNightMarketAsync(CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync("https://raw.githubusercontent.com/jstlexium/manage-everything/main/docs/nightmarket.json", ct);
        return doc.RootElement.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.String
               && DateTimeOffset.TryParse(start.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at : null;
    }

    public static async Task<ValorantStorefront> FetchAsync(string language, CancellationToken ct)
    {
        // 1. Session ouverte dans le Riot Client.
        var api = await ConnectAsync(ct);
        var (puuid, player, pd) = (api.Puuid, api.Player, api.Pd);
        HttpRequestMessage Request(HttpMethod method, string url) => api.Request(method, url);

        // 2. Boutique et porte-monnaie, sur le serveur de Riot de la région du compte.
        return await FetchStoreAsync(language, puuid, player, pd, Request, ct);
    }

    /// <summary>Lit la session ouverte dans le Riot Client de ce PC (lockfile → jetons → région → version).</summary>
    internal static async Task<RiotApi> ConnectAsync(CancellationToken ct)
    {
        var (port, password) = ReadLockfile()
            ?? throw new ValorantException(ValorantError.NotRunning, Loc.T("Le Riot Client n'est pas ouvert."));

        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + password));
        var localBase = $"https://127.0.0.1:{port}";

        string accessToken, entitlement, puuid;
        try
        {
            using var tokens = await LocalGetAsync($"{localBase}/entitlements/v1/token", basic, ct);
            accessToken = tokens.RootElement.Str("accessToken") ?? "";
            entitlement = tokens.RootElement.Str("token") ?? "";
            puuid = tokens.RootElement.Str("subject") ?? "";
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            throw new ValorantException(ValorantError.NotRunning, Loc.T("Le Riot Client ne répond pas. Ouvre-le puis réessaie."));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new ValorantException(ValorantError.NotLoggedIn, Loc.T("Connecte-toi à ton compte dans le Riot Client, puis réessaie."));
        }
        if (accessToken.Length == 0 || entitlement.Length == 0 || puuid.Length == 0)
            throw new ValorantException(ValorantError.NotLoggedIn, Loc.T("Connecte-toi à ton compte dans le Riot Client, puis réessaie."));

        var player = await PlayerNameAsync(localBase, basic, ct);
        var shard = await ShardAsync(localBase, basic, ct)
            ?? throw new ValorantException(ValorantError.Failed, Loc.T("Région du compte introuvable. Lance Valorant une fois, puis réessaie."));
        var version = await ClientVersionAsync(ct)
            ?? throw new ValorantException(ValorantError.Failed, Loc.T("Version de Valorant introuvable."));
        // Serveur des parties en cours (glz) : nommé dans le journal du jeu, sinon déduit de la région.
        var glz = ReadShooterLog() is { } log && Regex.Match(log, @"https://glz-(.+?)-1\.(.+?)\.a\.pvp\.net") is { Success: true } g
            ? g.Value
            : $"https://glz-{shard}-1.{shard}.a.pvp.net";
        return new RiotApi(puuid, player, $"https://pd.{shard}.a.pvp.net", accessToken, entitlement, version, glz);
    }

    private static async Task<ValorantStorefront> FetchStoreAsync(string language, string puuid, string player, string pd,
        Func<HttpMethod, string, HttpRequestMessage> Request, CancellationToken ct)
    {
        // Le jeu utilise POST v3 ; l'ancien GET v2 reste en secours.
        var storeRequest = Request(HttpMethod.Post, $"{pd}/store/v3/storefront/{puuid}");
        storeRequest.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var storeResponse = await SendAsync(storeRequest, ct);
        JsonDocument storeDoc;
        if (storeResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            using var v2 = await SendAsync(Request(HttpMethod.Get, $"{pd}/store/v2/storefront/{puuid}"), ct);
            storeDoc = await ReadStoreAsync(v2, ct);
        }
        else
        {
            storeDoc = await ReadStoreAsync(storeResponse, ct);
        }

        int? vp = null, radianite = null, kingdom = null;
        try
        {
            using var walletResponse = await SendAsync(Request(HttpMethod.Get, $"{pd}/store/v1/wallet/{puuid}"), ct);
            if (walletResponse.IsSuccessStatusCode)
            {
                using var wallet = JsonDocument.Parse(await walletResponse.Content.ReadAsStringAsync(ct));
                var balances = wallet.RootElement.Obj("Balances");
                vp = balances.ValueKind == JsonValueKind.Object ? balances.Int(VpId) : null;
                radianite = balances.ValueKind == JsonValueKind.Object ? balances.Int(RadianiteId) : null;
                kingdom = balances.ValueKind == JsonValueKind.Object ? balances.Int(KingdomId) : null;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            // Porte-monnaie facultatif.
        }

        // 3. Noms, images et rareté des skins.
        var catalog = await ValorantCatalog.GetAsync(language, ct);
        var now = DateTimeOffset.UtcNow;
        using (storeDoc)
        {
            var root = storeDoc.RootElement;
            var panel = root.Obj("SkinsPanelLayout");

            var daily = panel.Arr("SingleItemStoreOffers")
                .Select(o => catalog.Skin(OfferItemId(o), Cost(o.Obj("Cost")), Cost(o.Obj("Cost")), 0))
                .ToList();
            if (daily.Count == 0)
                daily = panel.Arr("SingleItemOffers").Select(id => catalog.Skin(id.GetString() ?? "", 0, 0, 0)).ToList();
            var dailyEnds = now.AddSeconds(Math.Max(60, panel.Int("SingleItemOffersRemainingDurationInSeconds")));

            var featured = root.Obj("FeaturedBundle");
            var bundleElements = featured.Arr("Bundles").ToList();
            if (bundleElements.Count == 0 && featured.Obj("Bundle").ValueKind == JsonValueKind.Object)
                bundleElements.Add(featured.Obj("Bundle"));
            var bundles = new List<ValorantBundle>();
            foreach (var b in bundleElements)
            {
                var id = b.Str("DataAssetID") ?? "";
                var info = await ValorantCatalog.BundleAsync(id, language, ct);
                // Toujours introuvable : reprendre le nom et l'image lus pour ce pack sur un autre compte.
                if (info.Image is null && LoadAccounts().SelectMany(s => s.Bundles ?? []).FirstOrDefault(x => x.Id == id && x.ImageUrl is not null) is { } known)
                    info = (known.Name, known.ImageUrl);
                var seconds = b.Int("DurationRemainingInSeconds");
                if (seconds <= 0)
                    seconds = featured.Int("BundleRemainingDurationInSeconds");
                bundles.Add(new ValorantBundle(id, info.Name, info.Image,
                    Cost(b.Obj("TotalDiscountedCost")) is var price and > 0 ? price : Cost(b.Obj("TotalBaseCost")),
                    Cost(b.Obj("TotalBaseCost")), now.AddSeconds(seconds),
                    b.Arr("Items").Select(i => new ValorantBundleItemRef(i.Obj("Item").Str("ItemTypeID") ?? "", i.Obj("Item").Str("ItemID") ?? "",
                        i.Int("DiscountedPrice") is var p and > 0 ? p : i.Int("BasePrice"))).Where(i => i.Id.Length > 0).ToList()));
            }

            var bonus = root.Obj("BonusStore");
            var night = bonus.Arr("BonusStoreOffers").Select(o =>
            {
                var offer = o.Obj("Offer");
                return catalog.Skin(OfferItemId(offer), Cost(o.Obj("DiscountCosts")), Cost(offer.Obj("Cost")), o.Int("DiscountPercent"));
            }).ToList();
            DateTimeOffset? nightEnds = bonus.ValueKind == JsonValueKind.Object
                ? now.AddSeconds(bonus.Int("BonusStoreRemainingDurationInSeconds")) : null;

            var store = new ValorantStorefront(puuid, player, now, daily, dailyEnds, bundles, night, nightEnds, vp, radianite, kingdom);
            Remember(store);
            return store;
        }
    }

    // ======================= Détails =======================

    private static (int Port, string Password)? ReadLockfile()
    {
        try
        {
            if (!File.Exists(LockfilePath))
                return null;
            // Le Riot Client garde le fichier ouvert : lecture partagée.
            using var stream = new FileStream(LockfilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var parts = reader.ReadToEnd().Trim().Split(':');
            return parts.Length >= 5 && int.TryParse(parts[2], out var port) ? (port, parts[3]) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>API locale du Riot Client (chat, amis) : GET, ou POST avec un corps JSON. Erreur lisible si le client est fermé.</summary>
    internal static async Task<JsonDocument> LocalAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        var (port, password) = ReadLockfile()
            ?? throw new ValorantException(ValorantError.NotRunning, Loc.T("Le Riot Client n'est pas ouvert."));
        using var request = new HttpRequestMessage(method, $"https://127.0.0.1:{port}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + password)));
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        try
        {
            using var response = await Local.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new ValorantException(ValorantError.NotLoggedIn, Loc.T("Chat Riot indisponible : connecte-toi dans le Riot Client."));
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException)
        {
            throw new ValorantException(ValorantError.NotRunning, Loc.T("Le Riot Client ne répond pas. Ouvre-le puis réessaie."));
        }
    }

    /// <summary>PUT ou POST JSON sur un serveur de Riot ; erreur lisible si la réponse n'est pas 2xx.</summary>
    internal static async Task<JsonDocument> SendJsonAsync(RiotApi api, HttpMethod method, string url, string json, CancellationToken ct)
    {
        var request = api.Request(method, url);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await SendAsync(request, ct);
        return await ReadStoreAsync(response, ct);
    }

    private static async Task<JsonDocument> LocalGetAsync(string url, string basic, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        using var response = await Local.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static async Task<string> PlayerNameAsync(string localBase, string basic, CancellationToken ct)
    {
        try
        {
            using var session = await LocalGetAsync($"{localBase}/chat/v1/session", basic, ct);
            var name = session.RootElement.Str("game_name");
            var tag = session.RootElement.Str("game_tag");
            return string.IsNullOrEmpty(name) ? "" : string.IsNullOrEmpty(tag) ? name : $"{name}#{tag}";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Serveur de la région du compte (eu, na, ap, kr).</summary>
    private static async Task<string?> ShardAsync(string localBase, string basic, CancellationToken ct)
    {
        // Le journal du jeu nomme le serveur utilisé à la dernière partie.
        if (ReadShooterLog() is { } log && Regex.Match(log, @"https://glz-(.+?)-1\.(.+?)\.a\.pvp\.net") is { Success: true } m)
            return m.Groups[2].Value;

        // Sinon : région du Riot Client.
        try
        {
            using var region = await LocalGetAsync($"{localBase}/riotclient/region-locale", basic, ct);
            return region.RootElement.Str("region")?.ToLowerInvariant() switch
            {
                "na" or "latam" or "br" => "na",
                "eu" => "eu",
                "ap" => "ap",
                "kr" => "kr",
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ClientVersionAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await GameHttp.GetJsonAsync("https://valorant-api.com/v1/version", ct);
            if (doc.RootElement.Obj("data").Str("riotClientVersion") is { Length: > 0 } version)
                return version;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
        }
        return ReadShooterLog() is { } log && Regex.Match(log, @"CI server version: (\S+)") is { Success: true } m
            ? m.Groups[1].Value : null;
    }

    private static string? ReadShooterLog()
    {
        try
        {
            if (!File.Exists(ShooterLogPath))
                return null;
            using var stream = new FileStream(ShooterLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using (request)
                return await GameHttp.Client.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new ValorantException(ValorantError.Failed, Loc.T("Serveur de Riot injoignable. Vérifie ta connexion."));
        }
    }

    private static async Task<JsonDocument> ReadStoreAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new ValorantException(ValorantError.Failed,
                Loc.F("Riot a refusé la demande (code {0}). Relance le Riot Client puis réessaie.", (int)response.StatusCode));
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static string OfferItemId(JsonElement offer) =>
        offer.First("Rewards").Str("ItemID") ?? offer.Str("OfferID") ?? "";

    private static int Cost(JsonElement cost) => cost.ValueKind == JsonValueKind.Object ? cost.Int(VpId) : 0;
}

/// <summary>Noms, images et rareté des skins, d'après valorant-api.com (gardés 3 jours sur disque).</summary>
internal sealed class ValorantCatalog
{
    private static readonly Dictionary<string, ValorantCatalog> Loaded = [];
    private readonly Dictionary<string, (string Name, string? Icon, string? Tier, string? SkinId)> _levels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Icon, string? Color)> _tiers = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<ValorantCatalog> GetAsync(string language, CancellationToken ct)
    {
        if (Loaded.TryGetValue(language, out var ready))
            return ready;

        var name = $"valorant-skins-{language}.json";
        var path = GameHttp.CachePath(name);
        var text = File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-3) ? GameHttp.ReadCache(name) : null;
        if (text is null)
        {
            try
            {
                text = await GameHttp.Client.GetStringAsync($"https://valorant-api.com/v1/weapons/skins?language={language}", ct);
                GameHttp.WriteCache(name, text);
            }
            catch (HttpRequestException)
            {
                text = GameHttp.ReadCache(name);
            }
        }

        var catalog = new ValorantCatalog();
        if (text is not null)
        {
            using var doc = JsonDocument.Parse(text);
            foreach (var skin in doc.RootElement.Arr("data"))
            {
                var skinName = skin.Str("displayName") ?? "";
                var skinIcon = skin.Str("displayIcon");
                var tier = skin.Str("contentTierUuid");
                foreach (var level in skin.Arr("levels"))
                    if (level.Str("uuid") is { } id)
                        catalog._levels[id] = (skinName, level.Str("displayIcon") ?? skinIcon, tier, skin.Str("uuid"));
            }
        }

        try
        {
            using var tiers = await GameHttp.GetJsonAsync("https://valorant-api.com/v1/contenttiers", ct);
            foreach (var t in tiers.RootElement.Arr("data"))
                if (t.Str("uuid") is { } id)
                    catalog._tiers[id] = (t.Str("displayIcon"), t.Str("highlightColor"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
        }

        Loaded[language] = catalog;
        return catalog;
    }

    public ValorantSkin Skin(string levelId, int price, int basePrice, int discount)
    {
        if (_levels.TryGetValue(levelId, out var level))
        {
            var tier = level.Tier is { } t && _tiers.TryGetValue(t, out var info) ? info : default;
            return new ValorantSkin(levelId, level.Name, level.Icon, price, basePrice, discount, tier.Icon, tier.Color, level.SkinId);
        }
        return new ValorantSkin(levelId, Loc.T("Skin inconnu"), null, price, basePrice, discount, null, null);
    }

    public static async Task<(string Name, string? Image)> BundleAsync(string id, string language, CancellationToken ct)
    {
        // Deux essais : un échec passager de valorant-api donnait « Pack » sans image, gardé ensuite dans le cache.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/bundles/{id}?language={language}", ct);
                var data = doc.RootElement.Obj("data");
                return (data.Str("displayName") ?? Loc.T("Pack"), data.Str("displayIcon") ?? data.Str("displayIcon2"));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException
                                       || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
            }
        }
        return (Loc.T("Pack"), null);
    }
}
