using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Games;

/// <summary>Un joueur de la partie en cours. Name est null quand le joueur cache son nom (mode incognito).</summary>
public sealed record ValorantLivePlayer(
    string Puuid,
    string? Name,
    bool IsMe,
    bool IsAlly,
    string AgentName,
    string? AgentIcon,
    int AccountLevel,
    int Tier,
    string TierName,
    string? TierIcon,
    string? TierColor,
    int RankedRating,
    int PeakTier,
    string PeakName,
    string? PeakIcon,
    string? PeakColor,
    int ActWins,
    int ActGames,
    // Sélection d'agents : false tant que l'agent n'est que survolé (il peut encore changer).
    bool Locked = true,
    // Nom caché par le joueur : on affiche son agent à la place.
    bool Hidden = false,
    // Agent joué (ou survolé) dans cette partie : la forme récente ne compte que ses parties avec lui.
    string AgentId = "");

/// <summary>Forme récente d'un joueur : moyenne de ses 5 dernières parties avec son agent ; Last = résultats (1 victoire, 0 nul, -1 défaite).</summary>
public sealed record ValorantLiveStats(int Games, double Kd, int Acs, int Hs, IReadOnlyList<int> Last);

/// <summary>Un skin équipé par un joueur de la partie.</summary>
public sealed record ValorantLiveSkin(string Name, string WeaponName, string? Image, string? TierColor);

/// <summary>Partie en cours : sélection d'agents (seule ton équipe est connue) ou partie lancée (les deux équipes).</summary>
public sealed record ValorantLiveMatch(string MatchId, bool InAgentSelect, string MapName, string? MapImage, string QueueName,
    IReadOnlyList<ValorantLivePlayer> Players, bool OnConsole = false);

/// <summary>
/// Tracker live : joueurs de la partie en cours (rang, RR, pic, victoires de l'acte), lus en lecture seule à travers le
/// Riot Client de ce PC (API non officielles du jeu, serveur glz). Les noms cachés par leur joueur restent cachés.
/// </summary>
public static class ValorantLiveService
{
    // Rangs déjà lus (puuid → réponse mmr), pour ne pas tout redemander à chaque actualisation de la même partie.
    private static readonly Dictionary<string, (DateTimeOffset At, ValorantLivePlayer Rank)> Ranks = [];

    /// <summary>Partie en cours du compte connecté ; null s'il n'est ni en sélection d'agents ni en partie.</summary>
    public static async Task<ValorantLiveMatch?> FetchAsync(string language, CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);
        var catalog = await CareerCatalog.GetAsync(language, ct);

        // En partie (core-game), sinon en sélection d'agents (pregame) : 404 si le joueur n'y est pas.
        var inGame = true;
        var matchId = await MatchIdAsync(api, $"{api.Glz}/core-game/v1/players/{api.Puuid}", ct);
        if (matchId is null)
        {
            inGame = false;
            matchId = await MatchIdAsync(api, $"{api.Glz}/pregame/v1/players/{api.Puuid}", ct);
        }
        if (matchId is null)
            return null;

        using var match = await api.GetAsync($"{api.Glz}/{(inGame ? "core-game" : "pregame")}/v1/matches/{matchId}", ct);
        var root = match.RootElement;
        var mapId = root.Str("MapID");
        var queue = inGame ? root.Obj("MatchmakingData").Str("QueueID") ?? "" : root.Str("QueueID") ?? "";

        // Joueurs : en partie, tout le monde ; en sélection d'agents, seulement ton équipe.
        var raw = new List<(string Puuid, bool Ally, string Agent, JsonElement Identity, bool Locked)>();
        if (inGame)
        {
            var players = root.Arr("Players").ToList();
            var myTeam = players.FirstOrDefault(p => p.Str("Subject") == api.Puuid).Str("TeamID");
            foreach (var p in players)
                if (p.Str("Subject") is { } id)
                    raw.Add((id, p.Str("TeamID") == myTeam, p.Str("CharacterID") ?? "", p.Obj("PlayerIdentity"), true));
        }
        else
        {
            foreach (var p in root.Obj("AllyTeam").Arr("Players"))
                if (p.Str("Subject") is { } id)
                    raw.Add((id, true, p.Str("CharacterID") ?? "", p.Obj("PlayerIdentity"), p.Str("CharacterSelectionState") == "locked"));
        }

        // Partie console : file « console_… » ou joueurs Xbox / PlayStation. Les rangs console se lisent avec l'en-tête console
        // (avec celui du PC, tout le monde paraît non classé).
        var everyone = inGame ? root.Arr("Players").ToList() : root.Obj("AllyTeam").Arr("Players").ToList();
        var onConsole = queue.Contains("console", StringComparison.OrdinalIgnoreCase)
                        || everyone.Any(p => p.Str("PlatformType") is { } t && Regex.IsMatch(t, "xbox|playstation|ps[45]|console", RegexOptions.IgnoreCase));
        api = api with { Console = onConsole };

        var names = await NamesAsync(api, raw.Select(r => r.Puuid).ToList(), ct);

        // Rangs : 3 demandes à la fois ; un échec (débit limité…) laisse le joueur « Non classé ».
        using var gate = new SemaphoreSlim(3);
        var players2 = await Task.WhenAll(raw.Select(async r =>
        {
            var me = r.Puuid == api.Puuid;
            var agent = catalog.Agent(r.Agent);
            var rank = await RankAsync(api, catalog, r.Puuid, gate, ct);
            var hidden = r.Identity.Obj("Incognito").ValueKind == JsonValueKind.True && !me;
            return rank with
            {
                // Nom caché par le joueur : on ne le révèle pas (comme en jeu).
                Name = hidden ? null : names.GetValueOrDefault(r.Puuid),
                Hidden = hidden,
                Locked = r.Locked,
                IsMe = me,
                IsAlly = r.Ally,
                AgentName = agent.Name,
                AgentIcon = agent.Icon,
                AgentId = r.Agent,
                AccountLevel = r.Identity.Obj("HideAccountLevel").ValueKind == JsonValueKind.True && !me ? 0 : r.Identity.Int("AccountLevel"),
            };
        }));

        var map = catalog.Map(mapId);
        return new ValorantLiveMatch(matchId, !inGame, map.Name, map.Image, catalog.Queue(queue), players2, onConsole);
    }

    private static async Task<string?> MatchIdAsync(ValorantStoreService.RiotApi api, string url, CancellationToken ct)
    {
        try
        {
            using var request = api.Request(HttpMethod.Get, url);
            using var response = await GameHttp.Client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new ValorantException(ValorantError.Failed,
                    Loc.F("Riot a refusé la demande (code {0}). Relance le Riot Client puis réessaie.", (int)response.StatusCode));
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.Str("MatchID");
        }
        catch (HttpRequestException)
        {
            throw new ValorantException(ValorantError.Failed, Loc.T("Serveur de Riot injoignable. Vérifie ta connexion."));
        }
    }

    /// <summary>« Nom#TAG » de chaque joueur (name-service) ; vide si la demande échoue.</summary>
    private static async Task<Dictionary<string, string>> NamesAsync(ValorantStoreService.RiotApi api, List<string> puuids, CancellationToken ct)
    {
        var names = new Dictionary<string, string>();
        try
        {
            using var request = api.Request(HttpMethod.Put, $"{api.Pd}/name-service/v2/players");
            request.Content = new StringContent(JsonSerializer.Serialize(puuids), Encoding.UTF8, "application/json");
            using var response = await GameHttp.Client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return names;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            foreach (var p in doc.RootElement.EnumerateArray())
                if (p.Str("Subject") is { } id && p.Str("GameName") is { Length: > 0 } name)
                    names[id] = p.Str("TagLine") is { Length: > 0 } tag ? $"{name}#{tag}" : name;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
        }
        return names;
    }

    private static async Task<ValorantLivePlayer> RankAsync(ValorantStoreService.RiotApi api, CareerCatalog catalog, string puuid,
        SemaphoreSlim gate, CancellationToken ct)
    {
        var key = (api.Console ? "console:" : "pc:") + puuid;
        lock (Ranks)
            if (Ranks.TryGetValue(key, out var known) && DateTimeOffset.UtcNow - known.At < TimeSpan.FromMinutes(10))
                return known.Rank;

        var unranked = catalog.Tier(catalog.CurrentActId ?? "", 0);
        var player = new ValorantLivePlayer(puuid, null, false, false, "", null, 0, 0, unranked.Name, unranked.Icon, unranked.Color,
            0, 0, "", null, null, 0, 0);
        await gate.WaitAsync(ct);
        try
        {
            using var request = api.Request(HttpMethod.Get, $"{api.Pd}/mmr/v1/players/{puuid}");
            using var response = await GameHttp.Client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return player; // pas gardé : relu à la prochaine actualisation
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var (tier, rr, info) = ValorantCareerService.Current(doc.RootElement, catalog);
            var (peakTier, peakSeason) = ValorantCareerService.Peak(doc.RootElement, catalog);
            var current = catalog.Tier(catalog.CurrentActId ?? "", tier);
            var peak = catalog.Tier(peakSeason, peakTier);
            player = player with
            {
                Tier = tier, TierName = current.Name, TierIcon = current.Icon, TierColor = current.Color, RankedRating = rr,
                PeakTier = peakTier, PeakName = peak.Name, PeakIcon = peak.Icon, PeakColor = peak.Color,
                ActWins = info.Int("NumberOfWinsWithPlacements") is > 0 and var w ? w : info.Int("NumberOfWins"),
                ActGames = info.Int("NumberOfGames"),
            };
            lock (Ranks)
                Ranks[key] = (DateTimeOffset.UtcNow, player);
            return player;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return player;
        }
        finally
        {
            gate.Release();
        }
    }

    // Forme récente (puuid → stats), gardée le temps de la session ; 2 joueurs à la fois pour ménager le débit de Riot.
    private static readonly Dictionary<string, ValorantLiveStats> Stats = [];
    private static readonly SemaphoreSlim StatsGate = new(2);

    /// <summary>
    /// K/D, ACS, HS % et résultats des 5 dernières parties d'un joueur avec <paramref name="agentId"/> (toutes ses parties
    /// si l'agent n'est pas encore choisi), cherchées dans ses 10 dernières parties (détails gardés sur disque comme ceux de la carrière).
    /// Si Riot limite le débit : parties déjà trouvées, non gardées en mémoire, donc complétées à la prochaine actualisation.
    /// </summary>
    public static async Task<ValorantLiveStats?> StatsAsync(string puuid, string agentId, bool console, string language, CancellationToken ct)
    {
        var key = $"{puuid}:{agentId}".ToLowerInvariant();
        lock (Stats)
            if (Stats.TryGetValue(key, out var known))
                return known;
        await StatsGate.WaitAsync(ct);
        try
        {
            var api = (await ValorantStoreService.ConnectAsync(ct)) with { Console = console };
            var catalog = await CareerCatalog.GetAsync(language, ct);
            using var history = await api.GetAsync($"{api.Pd}/match-history/v1/history/{puuid}?startIndex=0&endIndex=10", ct); // 20 : ~200 détails pour 10 joueurs, Riot bloque (429)
            var games = new List<ValorantMatch>();
            var limited = false;
            foreach (var id in history.RootElement.Arr("History").Select(h => h.Str("MatchID")).OfType<string>())
            {
                if (games.Count == 5)
                    break;
                var json = ValorantMatchService.Read(id);
                if (json is null)
                {
                    using var request = api.Request(HttpMethod.Get, $"{api.Pd}/match-details/v1/matches/{id}");
                    using var response = await GameHttp.Client.SendAsync(request, ct);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        limited = true;
                        break;
                    }
                    if (!response.IsSuccessStatusCode)
                        continue;
                    json = await response.Content.ReadAsStringAsync(ct);
                    ValorantMatchService.Save(id, json);
                }
                using var doc = JsonDocument.Parse(json);
                if (ValorantCareerService.ParseMatch(doc.RootElement, puuid, catalog) is { } m
                    && (agentId.Length == 0 || string.Equals(m.AgentId, agentId, StringComparison.OrdinalIgnoreCase)))
                    games.Add(m);
            }
            int kills = games.Sum(g => g.Kills), deaths = games.Sum(g => g.Deaths);
            var shots = games.Sum(g => g.Headshots + g.Bodyshots + g.Legshots);
            var stats = new ValorantLiveStats(games.Count, deaths > 0 ? (double)kills / deaths : kills,
                games.Count > 0 ? (int)Math.Round(games.Average(g => (double)g.Score / Math.Max(1, g.Rounds))) : 0,
                shots > 0 ? (int)Math.Round(100.0 * games.Sum(g => g.Headshots) / shots) : 0,
                games.Select(g => g.Result).ToList());
            if (!limited)
                lock (Stats)
                    Stats[key] = stats;
            return stats;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ValorantException)
        {
            return null;
        }
        finally
        {
            StatsGate.Release();
        }
    }

    // Emplacements (sockets) d'une arme dans un loadout de partie : skin et variante.
    private const string SkinSocket = "bcef87d6-209b-46c6-8b19-fbe40bd95abc";
    private const string ChromaSocket = "3ad1b2b2-acdb-4524-852f-954a76ddae0a";

    /// <summary>Skins équipés (hors standard) par un joueur de la partie en cours (core-game, ou pregame pour ton équipe).</summary>
    public static async Task<IReadOnlyList<ValorantLiveSkin>> SkinsAsync(string matchId, bool inAgentSelect, string puuid, string language,
        CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);
        var catalog = await ValorantWeaponCatalog.GetAsync(language, ct);
        using var doc = await api.GetAsync($"{api.Glz}/{(inAgentSelect ? "pregame" : "core-game")}/v1/matches/{matchId}/loadouts", ct);
        var skins = new List<ValorantLiveSkin>();
        foreach (var entry in doc.RootElement.Arr("Loadouts"))
        {
            // core-game : { CharacterID, Loadout } ; pregame : le loadout directement.
            var loadout = entry.Obj("Loadout").ValueKind == JsonValueKind.Object ? entry.Obj("Loadout") : entry;
            if (loadout.Str("Subject") != puuid)
                continue;
            var items = loadout.Obj("Items");
            foreach (var weapon in catalog.Weapons)
            {
                var item = items.ValueKind == JsonValueKind.Object
                    ? items.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, weapon.Id, StringComparison.OrdinalIgnoreCase)).Value
                    : default;
                var sockets = item.Obj("Sockets");
                if (sockets.Obj(SkinSocket).Obj("Item").Str("ID") is not { } skinId || catalog.Skin(skinId) is not { } skin
                    || string.Equals(skinId, weapon.DefaultSkinId, StringComparison.OrdinalIgnoreCase))
                    continue;
                var chroma = sockets.Obj(ChromaSocket).Obj("Item").Str("ID");
                skins.Add(new ValorantLiveSkin(skin.Name, weapon.Name, (chroma is null ? null : catalog.ChromaImage(chroma)) ?? skin.Image,
                    catalog.Tier(skin.TierId).Color));
            }
        }
        return skins;
    }
}
