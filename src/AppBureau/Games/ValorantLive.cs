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
    // Groupe (party) lu dans la présence Riot du joueur ; null si inconnu.
    string? PartyId = null);

/// <summary>Stats de l'acte en cours (compétition) : Games parties lues sur Total ; Last = 5 derniers résultats (1 victoire, 0 nul, -1 défaite).</summary>
public sealed record ValorantLiveStats(int Games, int Total, bool Complete, double Kd, int Acs, int Hs, IReadOnlyList<int> Last);

/// <summary>Un skin équipé par un joueur de la partie.</summary>
public sealed record ValorantLiveSkin(string SkinId, string Name, string WeaponName, string? Image, string? TierColor);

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
        var parties = await PartiesAsync(api, ct);

        // Rangs : 3 demandes à la fois ; un échec (débit limité…) laisse le joueur « Non classé ».
        using var gate = new SemaphoreSlim(3);
        var players2 = await Task.WhenAll(raw.Select(async r =>
        {
            var me = r.Puuid == api.Puuid;
            var agent = catalog.Agent(r.Agent);
            var rank = await RankAsync(api, catalog, r.Puuid, gate, ct);
            // Groupe probable dès le premier affichage (sélection d'agents comprise), pas après les stats.
            await ReadPartyAsync(api, catalog, r.Puuid, gate, ct);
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
                PartyId = parties.GetValueOrDefault(r.Puuid),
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

    /// <summary>
    /// Groupe de chaque joueur (puuid → partyId) lu dans les présences du chat du Riot Client (JSON base64 du champ private).
    /// Vide si le chat ne répond pas ; un joueur dont la présence n'arrive pas au chat n'a pas de groupe.
    /// Ton propre groupe est relu sur le serveur des groupes (glz), plus fiable que les présences.
    /// </summary>
    private static async Task<Dictionary<string, string>> PartiesAsync(ValorantStoreService.RiotApi api, CancellationToken ct)
    {
        var parties = new Dictionary<string, string>();
        try
        {
            using var presences = await ValorantStoreService.LocalAsync(HttpMethod.Get, "/chat/v4/presences", null, ct);
            foreach (var p in presences.RootElement.Arr("presences"))
            {
                if (p.Str("product") != "valorant" || p.Str("puuid") is not { } puuid || p.Str("private") is not { Length: > 0 } data)
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(data)));
                    if ((doc.RootElement.Obj("partyPresenceData").Str("partyId") ?? doc.RootElement.Str("partyId")) is { Length: > 0 } party)
                        parties[puuid] = party;
                }
                catch (Exception ex) when (ex is FormatException or JsonException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is ValorantException or HttpRequestException or JsonException)
        {
        }
        try
        {
            using var me = await api.GetAsync($"{api.Glz}/parties/v1/players/{api.Puuid}", ct);
            if (me.RootElement.Str("CurrentPartyID") is { Length: > 0 } myParty)
            {
                using var party = await api.GetAsync($"{api.Glz}/parties/v1/parties/{myParty}", ct);
                foreach (var m in party.RootElement.Arr("Members"))
                    if (m.Str("Subject") is { } id)
                        parties[id] = myParty;
                parties[api.Puuid] = myParty;
            }
        }
        catch (Exception ex) when (ex is ValorantException or HttpRequestException or JsonException)
        {
        }
        return parties;
    }

    /// <summary>« Nom#TAG » de chaque joueur (name-service) ; vide si la demande échoue.</summary>
    internal static async Task<Dictionary<string, string>> NamesAsync(ValorantStoreService.RiotApi api, List<string> puuids, CancellationToken ct)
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
        // Échec (débit limité…) : dernier rang connu plutôt que « Non classé ».
        ValorantLivePlayer? previous = null;
        lock (Ranks)
            if (Ranks.TryGetValue(key, out var known))
            {
                if (DateTimeOffset.UtcNow - known.At < TimeSpan.FromMinutes(10))
                    return known.Rank;
                previous = known.Rank;
            }

        var unranked = catalog.Tier(catalog.CurrentActId ?? "", 0);
        var player = new ValorantLivePlayer(puuid, null, false, false, "", null, 0, 0, unranked.Name, unranked.Icon, unranked.Color,
            0, 0, "", null, null, 0, 0);
        await gate.WaitAsync(ct);
        try
        {
            using var request = api.Request(HttpMethod.Get, $"{api.Pd}/mmr/v1/players/{puuid}");
            using var response = await GameHttp.Client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                PauseStats(); // les rangs passent avant les stats
            if (!response.IsSuccessStatusCode)
                return previous ?? player; // pas gardé : relu à la prochaine actualisation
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
            return previous ?? player;
        }
        finally
        {
            gate.Release();
        }
    }

    // Riot limite le débit pour tout le compte (~40 s mesurées) : après un 429, aucune stat lue pendant 60 s.
    private static DateTimeOffset _statsPausedUntil;
    private static void PauseStats() => _statsPausedUntil = DateTimeOffset.UtcNow.AddSeconds(60);

    // Stats sur les 20 dernières parties classées de l'acte : l'acte entier des 10 joueurs = des centaines de demandes,
    // Riot bloquait alors aussi les rangs (« Non classé », K/D « — »).
    private const int StatsGames = 20;

    // Stats de l'acte (puuid → progression), gardées le temps de la session ; 2 joueurs à la fois pour ménager le débit de Riot.
    private sealed class ActProgress
    {
        public List<string>? Ids;
        public int Next;
        public bool Busy;
        public readonly List<ValorantMatch> Games = [];
        // Coéquipiers du même groupe (partyId) dans sa dernière partie classée : groupe probable.
        public List<string> Party = [];
        public bool PartyRead;
    }
    private static readonly Dictionary<string, ActProgress> Act = [];
    private static readonly SemaphoreSlim StatsGate = new(2);

    /// <summary>
    /// K/D, ACS, HS % des 20 dernières parties compétitives de l'acte en cours (tous agents) et résultats des 5 dernières.
    /// Riot ne donne pas ces totaux : chaque partie de l'acte est lue (détails gardés sur disque comme ceux de la carrière).
    /// Si Riot limite le débit (429), on renvoie ce qui est déjà lu (Games &lt; Total) et on reprend à l'appel suivant.
    /// </summary>
    public static async Task<ValorantLiveStats?> StatsAsync(string puuid, bool console, string language, CancellationToken ct)
    {
        ActProgress act;
        lock (Act)
        {
            if (!Act.TryGetValue(puuid, out act!))
                Act[puuid] = act = new ActProgress();
            if (act.Busy || (act.Ids is not null && act.Next == act.Ids.Count) || DateTimeOffset.UtcNow < _statsPausedUntil)
                return Snapshot(act);
            act.Busy = true;
        }
        await StatsGate.WaitAsync(ct);
        try
        {
            var api = (await ValorantStoreService.ConnectAsync(ct)) with { Console = console };
            var catalog = await CareerCatalog.GetAsync(language, ct);
            if (act.Ids is null)
            {
                var (ids, limited) = await ActIdsAsync(api, catalog, puuid, ct);
                if (ids is null)
                    return limited ? Snapshot(act) : null;
                lock (Act)
                    act.Ids ??= ids;
            }
            for (; act.Next < act.Ids.Count; act.Next++)
            {
                var (json, limited) = await MatchJsonAsync(api, act.Ids[act.Next], ct);
                if (limited)
                    break;
                if (json is null)
                    continue;
                using var doc = JsonDocument.Parse(json);
                if (act.Next == 0)
                    lock (Act)
                    {
                        act.Party = PartyOf(doc.RootElement, puuid);
                        act.PartyRead = true;
                    }
                if (ValorantCareerService.ParseMatch(doc.RootElement, puuid, catalog) is { } m)
                    lock (Act)
                        act.Games.Add(m);
            }
            return Snapshot(act);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ValorantException)
        {
            return act.Games.Count > 0 ? Snapshot(act) : null;
        }
        finally
        {
            lock (Act)
                act.Busy = false;
            StatsGate.Release();
        }
    }

    /// <summary>Groupe probable d'un joueur (coéquipiers de sa dernière partie classée) ; vide tant qu'il n'est pas lu.</summary>
    public static IReadOnlyList<string> LikelyParty(string puuid)
    {
        lock (Act)
            return Act.TryGetValue(puuid, out var act) ? act.Party : [];
    }

    /// <summary>Groupe probable déjà lu (même vide) ; false tant que Riot ne l'a pas donné.</summary>
    public static bool PartyKnown(string puuid)
    {
        lock (Act)
            return Act.TryGetValue(puuid, out var act) && act.PartyRead;
    }

    /// <summary>
    /// Groupe probable lu tout de suite, avec le rang (2 demandes : parties de l'acte puis la dernière), sans attendre
    /// les stats (lues 2 joueurs à la fois, le dernier joueur aurait attendu des minutes). Une seule fois par joueur ;
    /// échec ou débit limité : réessayé à l'actualisation suivante.
    /// </summary>
    private static async Task ReadPartyAsync(ValorantStoreService.RiotApi api, CareerCatalog catalog, string puuid, SemaphoreSlim gate,
        CancellationToken ct)
    {
        ActProgress act;
        lock (Act)
        {
            if (!Act.TryGetValue(puuid, out act!))
                Act[puuid] = act = new ActProgress();
            // Pas de pause des stats ici : prioritaire, comme les rangs (2 demandes par joueur).
            if (act.PartyRead)
                return;
        }
        await gate.WaitAsync(ct);
        try
        {
            var ids = act.Ids;
            if (ids is null)
            {
                (ids, _) = await ActIdsAsync(api, catalog, puuid, ct);
                if (ids is null)
                    return;
                lock (Act)
                    act.Ids ??= ids;
            }
            var json = ids.Count == 0 ? null : (await MatchJsonAsync(api, ids[0], ct)).Json;
            if (ids.Count > 0 && json is null)
                return;
            using var doc = json is null ? null : JsonDocument.Parse(json);
            lock (Act)
            {
                act.Party = doc is null ? [] : PartyOf(doc.RootElement, puuid);
                act.PartyRead = true;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ValorantException)
        {
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Coéquipiers du joueur dans le même groupe (partyId) d'une partie (match-details).</summary>
    private static List<string> PartyOf(JsonElement match, string puuid) =>
        match.Arr("players").FirstOrDefault(x => x.Str("subject") == puuid).Str("partyId") is { Length: > 0 } partyId
            ? match.Arr("players").Where(x => x.Str("partyId") == partyId && x.Str("subject") != puuid)
                .Select(x => x.Str("subject")).OfType<string>().ToList()
            : [];

    /// <summary>
    /// Parties compétitives de l'acte en cours (competitiveupdates, du plus récent au plus ancien, arrêt au premier match
    /// d'un autre acte). Ids null : échec, Limited = débit limité par Riot (stats en pause 60 s).
    /// </summary>
    private static async Task<(List<string>? Ids, bool Limited)> ActIdsAsync(ValorantStoreService.RiotApi api, CareerCatalog catalog,
        string puuid, CancellationToken ct)
    {
        if (catalog.CurrentActId is not { } current)
            return (null, false);
        using var request = api.Request(HttpMethod.Get,
            $"{api.Pd}/mmr/v1/players/{puuid}/competitiveupdates?startIndex=0&endIndex={StatsGames}{(api.Console ? "" : "&queue=competitive")}");
        using var response = await GameHttp.Client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            PauseStats();
            return (null, true);
        }
        if (!response.IsSuccessStatusCode)
            return (null, false);
        using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return (page.RootElement.Arr("Matches").TakeWhile(m => m.Str("SeasonID") == current)
            .Select(m => m.Str("MatchID")).OfType<string>().Distinct().ToList(), false);
    }

    /// <summary>Détails d'une partie (cache disque partagé avec la carrière). Json null : échec, Limited = débit limité.</summary>
    private static async Task<(string? Json, bool Limited)> MatchJsonAsync(ValorantStoreService.RiotApi api, string id, CancellationToken ct)
    {
        if (ValorantMatchService.Read(id) is { } cached)
            return (cached, false);
        using var request = api.Request(HttpMethod.Get, $"{api.Pd}/match-details/v1/matches/{id}");
        using var response = await GameHttp.Client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            PauseStats();
            return (null, true);
        }
        if (!response.IsSuccessStatusCode)
            return (null, false);
        var json = await response.Content.ReadAsStringAsync(ct);
        ValorantMatchService.Save(id, json);
        return (json, false);
    }

    private static ValorantLiveStats Snapshot(ActProgress act)
    {
        List<ValorantMatch> games;
        lock (Act)
            games = [.. act.Games];
        int kills = games.Sum(g => g.Kills), deaths = games.Sum(g => g.Deaths);
        var shots = games.Sum(g => g.Headshots + g.Bodyshots + g.Legshots);
        var rounds = games.Sum(g => g.Rounds);
        return new ValorantLiveStats(games.Count, act.Ids?.Count ?? 0, act.Ids is not null && act.Next == act.Ids.Count,
            deaths > 0 ? (double)kills / deaths : kills,
            rounds > 0 ? (int)Math.Round((double)games.Sum(g => g.Score) / rounds) : 0,
            shots > 0 ? (int)Math.Round(100.0 * games.Sum(g => g.Headshots) / shots) : 0,
            games.Take(5).Select(g => g.Result).ToList());
    }

    // Emplacements (sockets) d'une arme dans un loadout de partie : skin et variante.
    private const string SkinSocket = "bcef87d6-209b-46c6-8b19-fbe40bd95abc";
    private const string ChromaSocket = "3ad1b2b2-acdb-4524-852f-954a76ddae0a";

    /// <summary>Skins équipés (hors standard) par un joueur de la partie en cours (core-game, ou pregame pour ton équipe).</summary>
    public static async Task<IReadOnlyList<ValorantLiveSkin>> SkinsAsync(string matchId, bool inAgentSelect, string puuid, string language,
        CancellationToken ct) =>
        (await AllSkinsAsync(matchId, inAgentSelect, language, ct)).GetValueOrDefault(puuid) ?? [];

    /// <summary>Skins équipés (hors standard) de chaque joueur dont Riot donne le loadout, par puuid (une seule requête).</summary>
    public static async Task<Dictionary<string, List<ValorantLiveSkin>>> AllSkinsAsync(string matchId, bool inAgentSelect, string language,
        CancellationToken ct)
    {
        var api = await ValorantStoreService.ConnectAsync(ct);
        var catalog = await ValorantWeaponCatalog.GetAsync(language, ct);
        using var doc = await api.GetAsync($"{api.Glz}/{(inAgentSelect ? "pregame" : "core-game")}/v1/matches/{matchId}/loadouts", ct);
        var all = new Dictionary<string, List<ValorantLiveSkin>>();
        foreach (var entry in doc.RootElement.Arr("Loadouts"))
        {
            // core-game : { CharacterID, Loadout } ; pregame : le loadout directement.
            var loadout = entry.Obj("Loadout").ValueKind == JsonValueKind.Object ? entry.Obj("Loadout") : entry;
            if (loadout.Str("Subject") is not { } puuid)
                continue;
            var skins = all[puuid] = [];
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
                skins.Add(new ValorantLiveSkin(skin.Id, skin.Name, weapon.Name, (chroma is null ? null : catalog.ChromaImage(chroma)) ?? skin.Image,
                    catalog.Tier(skin.TierId).Color));
            }
        }
        return all;
    }
}
