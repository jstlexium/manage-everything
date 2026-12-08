using System.Net;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>Une partie jouée, du point de vue du joueur (tout est déjà calculé : rien à relire chez Riot).</summary>
public sealed record ValorantMatch(
    string Id,
    DateTimeOffset Start,
    int DurationSeconds,
    string QueueId,
    string QueueName,
    string MapName,
    string? MapImage,
    string AgentId,
    string AgentName,
    string? AgentIcon,
    // 1 victoire, 0 égalité, -1 défaite.
    int Result,
    int TeamRounds,
    int EnemyRounds,
    // Place au tableau des scores (1 = meilleur score de la partie).
    int Placement,
    int PlayerCount,
    bool IsTeamMvp,
    int Kills,
    int Deaths,
    int Assists,
    int Score,
    int Rounds,
    int Damage,
    int Headshots,
    int Bodyshots,
    int Legshots,
    int Tier,
    int? RrChange,
    bool IsDeathmatch,
    string? MapId = null);

/// <summary>Rang d'un acte classé.</summary>
public sealed record ValorantActRank(string SeasonId, string Name, DateTimeOffset Start, int Tier, string TierName, string? TierIcon,
    string? TierColor, int Wins, int Games, int LeaderboardRank);

/// <summary>Carrière d'un compte : rang, actes passés, dernières parties. Gardée sur disque par compte (aucun jeton).</summary>
public sealed record ValorantCareer(
    string Puuid,
    string Player,
    DateTimeOffset FetchedAt,
    int AccountLevel,
    string? CardWide,
    string? CardSmall,
    string? Title,
    // Rang de l'acte en cours (0 = non classé ou placements).
    int Tier,
    string TierName,
    string? TierIcon,
    string? TierColor,
    int RankedRating,
    int LeaderboardRank,
    int PlacementsLeft,
    int PeakTier,
    string PeakName,
    string? PeakIcon,
    string? PeakColor,
    string PeakAct,
    string CurrentAct,
    IReadOnlyList<ValorantActRank> Acts,
    IReadOnlyList<ValorantMatch> Matches,
    // Parties disponibles chez Riot (l'historique remonte à environ 100 parties).
    int TotalMatches,
    // Top 5 de la maîtrise des agents (null dans les carrières gardées avant son ajout).
    IReadOnlyList<ValorantMastery>? Masteries = null,
    // Début de l'acte en cours (null dans les carrières gardées avant son ajout).
    DateTimeOffset? CurrentActStart = null);

/// <summary>Maîtrise d'un agent (bloomline) : niveau et points ; portrait, fond et couleurs pour la grande carte (façon écran Riot).</summary>
public sealed record ValorantMastery(string AgentName, string? AgentIcon, int Level, int Points,
    string? Portrait = null, string? Background = null, string? Color1 = null, string? Color2 = null);

/// <summary>
/// Carrière Valorant (type tracker) : rang et RR, pic de rang, rang de chaque acte, historique détaillé des parties
/// (K/D/A, ACS, ADR, HS %, RR gagné). Lu à travers la session du Riot Client de ce PC (mêmes jetons que la boutique),
/// en lecture seule. API non officielles du jeu ; noms et images : valorant-api.com.
/// </summary>
public static class ValorantCareerService
{
    private const int Page = 20;
    private const int KeepMatches = 100;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    // PC et console : même compte, historique et rangs séparés chez Riot.
    private static string CacheName(string puuid, bool console = false) => $"valorant-career-{puuid}{(console ? "-console" : "")}.json";

    /// <summary>Dernière carrière lue pour ce compte (même Riot Client fermé).</summary>
    public static ValorantCareer? Load(string puuid, bool console = false)
    {
        try
        {
            if (GameHttp.ReadCache(CacheName(puuid, console)) is { } text)
                return JsonSerializer.Deserialize<ValorantCareer>(text, Json);
        }
        catch
        {
            // Ancien format ou fichier abîmé : relu à la prochaine connexion.
        }
        return null;
    }

    /// <summary>Efface la carrière gardée des comptes qui ne sont plus dans la liste.</summary>
    public static void Prune(IEnumerable<string> keep)
    {
        try
        {
            if (!Directory.Exists(GameHttp.CacheDir))
                return;
            var names = keep.SelectMany(p => new[] { CacheName(p), CacheName(p, true) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(GameHttp.CacheDir, "valorant-career-*.json"))
                if (!names.Contains(Path.GetFileName(file)))
                    File.Delete(file);
            // Détails des parties : seulement celles encore dans une carrière gardée.
            ValorantMatchService.Prune(keep.SelectMany(p => (Load(p)?.Matches ?? []).Concat(Load(p, true)?.Matches ?? []))
                .Select(m => m.Id).ToHashSet());
        }
        catch
        {
        }
    }

    /// <summary>
    /// Lit la carrière du compte connecté. <paramref name="more"/> : charge en plus les {Page} parties suivantes de l'historique.
    /// Les parties déjà lues ne sont pas redemandées (une partie terminée ne change plus).
    /// </summary>
    public static async Task<ValorantCareer> FetchAsync(string language, bool more, bool console, IProgress<string>? progress, CancellationToken ct,
        (string Puuid, string Player)? target = null)
    {
        // console : l'en-tête de plateforme console fait renvoyer à Riot l'historique et les rangs console.
        var api = (await ValorantStoreService.ConnectAsync(ct)) with { Console = console };
        // Autre joueur (Tracker) : mêmes jetons, son puuid dans les adresses. Carte/titre/niveau : 403 chez Riot, lus dans ses parties.
        if (target is { } other)
            api = api with { Puuid = other.Puuid, Player = other.Player };
        var catalog = await CareerCatalog.GetAsync(language, ct);
        var previous = Load(api.Puuid, console);
        var known = previous?.Matches.ToDictionary(m => m.Id) ?? [];

        // 1. Rang par acte et dernière mise à jour classée.
        progress?.Report(Loc.T("Rang…"));
        using var mmr = await api.GetAsync($"{api.Pd}/mmr/v1/players/{api.Puuid}", ct);
        var competitive = Competitive(mmr.RootElement);
        var acts = new List<ValorantActRank>();
        var seasons = competitive.Obj("SeasonalInfoBySeasonID");
        if (seasons.ValueKind == JsonValueKind.Object)
            foreach (var season in seasons.EnumerateObject())
            {
                var info = season.Value;
                var id = info.Str("SeasonID") ?? season.Name;
                var tier = info.Int("CompetitiveTier");
                var games = info.Int("NumberOfGames");
                if (games == 0 && tier == 0)
                    continue;
                var t = catalog.Tier(id, tier);
                var act = catalog.Act(id);
                acts.Add(new ValorantActRank(id, act.Name, act.Start, tier, t.Name, t.Icon, t.Color,
                    info.Int("NumberOfWinsWithPlacements") is > 0 and var w ? w : info.Int("NumberOfWins"), games,
                    info.Int("LeaderboardRank")));
            }
        acts.Sort((a, b) => b.Start.CompareTo(a.Start));

        var (peakTier, peakSeason) = Peak(mmr.RootElement, catalog);
        var peak = catalog.Tier(peakSeason, peakTier);

        var current = catalog.CurrentActId;
        var (currentTier, rr, currentInfo) = Current(mmr.RootElement, catalog);
        var placementsLeft = currentTier == 0 && currentInfo.ValueKind == JsonValueKind.Object
            ? Math.Max(0, currentInfo.Int("GamesNeededForRating")) : 0;
        var currentRank = catalog.Tier(current ?? "", currentTier);

        // 2. Niveau, carte et titre du joueur (facultatifs).
        var level = 0;
        string? cardId = null, titleId = null;
        try
        {
            using var xp = await api.GetAsync($"{api.Pd}/account-xp/v1/players/{api.Puuid}", ct);
            level = xp.RootElement.Obj("Progress").Int("Level");
        }
        catch (ValorantException)
        {
        }
        // Maîtrise des agents, top 5 (bloomline : BonsaiID = id de l'agent, Flourish.LongLevel = niveau). Facultative.
        List<ValorantMastery>? masteries = null;
        try
        {
            using var bloom = await api.GetAsync($"{api.Pd}/bloomline/v0/players/{api.Puuid}", ct);
            masteries = bloom.RootElement.Arr("Bonsais")
                .Select(b => (Id: b.Str("BonsaiID") ?? "", Level: b.Obj("Flourish").Int("LongLevel"), Points: b.Obj("Flourish").Int("Points")))
                .Select(m => (m.Id, Agent: catalog.Agent(m.Id), m.Level, m.Points))
                .Where(m => m.Level > 0 && m.Agent.Icon is not null) // sans icône = agent inconnu du catalogue
                .OrderByDescending(m => m.Level).ThenByDescending(m => m.Points).Take(5)
                .Select(m =>
                {
                    var art = catalog.AgentArt(m.Id);
                    return new ValorantMastery(m.Agent.Name, m.Agent.Icon, m.Level, m.Points, art.Portrait, art.Background, art.Color1, art.Color2);
                }).ToList();
        }
        catch (Exception ex) when (ex is ValorantException or JsonException)
        {
        }
        // Carte et titre : personalization v3 (v2 répond 404 depuis fin 2026), v2 en secours.
        foreach (var version in target is null ? new[] { "v3", "v2" } : [])
        {
            try
            {
                using var loadout = await api.GetAsync($"{api.Pd}/personalization/{version}/players/{api.Puuid}/playerloadout", ct);
                var identity = loadout.RootElement.Obj("Identity");
                cardId = identity.Str("PlayerCardID");
                titleId = identity.Str("PlayerTitleID");
                if (level == 0)
                    level = identity.Int("AccountLevel");
                break;
            }
            catch (Exception ex) when (ex is ValorantException or JsonException)
            {
            }
        }
        // 3. Historique : les {Page} dernières parties, ou les suivantes avec « more ».
        var start = more && previous is not null ? previous.Matches.Count : 0;
        progress?.Report(Loc.T("Historique…"));
        // 404 RESOURCE_NOT_FOUND = aucune partie sur cette plateforme (ex. Console sans partie console) : historique vide.
        using var history = await api.GetOrNullAsync(
            $"{api.Pd}/match-history/v1/history/{api.Puuid}?startIndex={start}&endIndex={start + Page}", ct);
        var total = history?.RootElement.Int("Total") ?? 0;
        var ids = history?.RootElement.Arr("History").Select(h => h.Str("MatchID")).OfType<string>().ToList() ?? [];

        // RR gagnés : mises à jour classées couvrant ces parties.
        var rrByMatch = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var compStart = more && previous is not null ? previous.Matches.Count(m => m.QueueId == "competitive") : 0;
            using var updates = await api.GetAsync(
                $"{api.Pd}/mmr/v1/players/{api.Puuid}/competitiveupdates?startIndex={compStart}&endIndex={compStart + Page}{(console ? "" : "&queue=competitive")}", ct);
            foreach (var u in updates.RootElement.Arr("Matches"))
                if (u.Str("MatchID") is { } id && u.Int("TierAfterUpdate") > 0)
                    rrByMatch[id] = u.Int("RankedRatingEarned");
        }
        catch (ValorantException)
        {
        }

        // Détails des parties pas encore lues, 4 à la fois (Riot limite le débit : on s'arrête net si c'est le cas).
        var fresh = new Dictionary<string, ValorantMatch>();
        var todo = ids.Where(id => !known.ContainsKey(id)).ToList();
        var done = 0;
        using var gate = new SemaphoreSlim(4);
        var limited = false;
        await Task.WhenAll(todo.Select(async id =>
        {
            await gate.WaitAsync(ct);
            try
            {
                if (limited)
                    return;
                using var request = api.Request(HttpMethod.Get, $"{api.Pd}/match-details/v1/matches/{id}");
                using var response = await GameHttp.Client.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    limited = true;
                    return;
                }
                if (!response.IsSuccessStatusCode)
                    return;
                var json = await response.Content.ReadAsStringAsync(ct);
                ValorantMatchService.Save(id, json); // détail manche par manche, sans redemander à Riot
                using var doc = JsonDocument.Parse(json);
                if (ParseMatch(doc.RootElement, api.Puuid, catalog) is { } match)
                    lock (fresh)
                    {
                        fresh[id] = match;
                        if (target is not null && cardId is null
                            && doc.RootElement.Arr("players").FirstOrDefault(p => p.Str("subject") == api.Puuid) is { ValueKind: JsonValueKind.Object } self)
                            (cardId, titleId, level) = (self.Str("playerCard"), self.Str("playerTitle"), Math.Max(level, self.Int("accountLevel")));
                    }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
            }
            finally
            {
                gate.Release();
                progress?.Report(Loc.F("Parties {0}/{1}…", Interlocked.Increment(ref done), todo.Count));
            }
        }));

        // Fusion : nouvelles parties + parties déjà connues, RR complétés quand on les apprend.
        // Parties déjà lues : noms remis dans la langue actuelle de l'app (elle a pu changer depuis).
        var all = known.ToDictionary(k => k.Key, k => catalog.Rename(k.Value));
        foreach (var (id, match) in fresh)
            all[id] = match;
        foreach (var (id, earned) in rrByMatch)
            if (all.TryGetValue(id, out var m) && m.RrChange is null)
                all[id] = m with { RrChange = earned };
        var matches = all.Values.OrderByDescending(m => m.Start).Take(KeepMatches).ToList();

        var card = await catalog.CardAsync(cardId, ct);
        var title = await catalog.TitleAsync(titleId, ct);
        if (level == 0)
            level = previous?.AccountLevel ?? 0;
        var player = !string.IsNullOrEmpty(api.Player) ? api.Player : previous?.Player ?? "";
        var career = new ValorantCareer(api.Puuid, player, DateTimeOffset.UtcNow, level,
            card.Wide ?? previous?.CardWide, card.Small ?? previous?.CardSmall, title ?? previous?.Title,
            currentTier, currentRank.Name, currentRank.Icon, currentRank.Color, rr, currentInfo.Int("LeaderboardRank"), placementsLeft,
            peakTier, peak.Name, peak.Icon, peak.Color, peakSeason.Length > 0 ? catalog.Act(peakSeason).Name : "",
            current is not null ? catalog.Act(current).Name : "",
            acts, matches, Math.Max(total, matches.Count), masteries ?? previous?.Masteries,
            current is not null ? catalog.Act(current).Start : null);
        GameHttp.WriteCache(CacheName(api.Puuid, console), JsonSerializer.Serialize(career, Json));
        if (limited && fresh.Count < todo.Count)
            throw new ValorantRateLimitedException(career);
        return career;
    }

    /// <summary>Riot ID « Pseudo#TAG » → puuid et nom exact, via l'API locale du Riot Client. Null : joueur introuvable.</summary>
    public static async Task<(string Puuid, string Player)?> LookupAsync(string riotId, CancellationToken ct)
    {
        var parts = riotId.Trim().Split('#', 2);
        if (parts.Length < 2 || parts[0].Trim().Length == 0 || parts[1].Trim().Length == 0)
            return null;
        using var doc = await ValorantStoreService.LocalAsync(HttpMethod.Get,
            $"/player-account/aliases/v1/lookup?gameName={Uri.EscapeDataString(parts[0].Trim())}&tagLine={Uri.EscapeDataString(parts[1].Trim())}", null, ct);
        var hit = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().FirstOrDefault() : default;
        return hit.Str("puuid") is { Length: > 0 } puuid
            ? (puuid, $"{hit.Obj("alias").Str("game_name")}#{hit.Obj("alias").Str("tag_line")}")
            : null;
    }

    /// <summary>File classée d'une réponse mmr/v1/players ; lue avec l'en-tête console, elle peut s'appeler « console_competitive ».</summary>
    internal static JsonElement Competitive(JsonElement mmr)
    {
        var queues = mmr.Obj("QueueSkills");
        var pc = queues.Obj("competitive");
        return pc.ValueKind == JsonValueKind.Object ? pc : queues.Obj("console_competitive");
    }

    /// <summary>Pic (réponse mmr/v1/players) : le plus haut rang auquel une partie a été gagnée (WinsByTier), sur tous les actes.</summary>
    internal static (int Tier, string Season) Peak(JsonElement mmr, CareerCatalog catalog)
    {
        var seasons = Competitive(mmr).Obj("SeasonalInfoBySeasonID");
        int peakTier = 0, peakNormalized = 0;
        string peakSeason = "";
        if (seasons.ValueKind == JsonValueKind.Object)
            foreach (var season in seasons.EnumerateObject())
            {
                var id = season.Value.Str("SeasonID") ?? season.Name;
                var tiers = season.Value.Obj("WinsByTier");
                var candidates = new List<int> { season.Value.Int("CompetitiveTier") };
                if (tiers.ValueKind == JsonValueKind.Object)
                    foreach (var p in tiers.EnumerateObject())
                        if (int.TryParse(p.Name, out var n))
                            candidates.Add(n);
                foreach (var tier in candidates)
                {
                    var normalized = catalog.Normalize(id, tier);
                    if (normalized > peakNormalized)
                        (peakNormalized, peakTier, peakSeason) = (normalized, tier, id);
                }
            }
        return (peakTier, peakSeason);
    }

    /// <summary>Acte en cours (réponse mmr/v1/players) : son rang, ses RR et ses infos brutes (parties, victoires…).</summary>
    internal static (int Tier, int Rr, JsonElement Info) Current(JsonElement mmr, CareerCatalog catalog)
    {
        var seasons = Competitive(mmr).Obj("SeasonalInfoBySeasonID");
        var current = catalog.CurrentActId;
        var latest = mmr.Obj("LatestCompetitiveUpdate");
        var info = current is not null && seasons.ValueKind == JsonValueKind.Object && seasons.TryGetProperty(current, out var ci) ? ci : default;
        var tier = info.Int("CompetitiveTier");
        var rr = info.Int("RankedRating");
        if (latest.Str("SeasonID") == current && latest.Int("TierAfterUpdate") > 0)
            (tier, rr) = (latest.Int("TierAfterUpdate"), latest.Int("RankedRatingAfterUpdate"));
        return (tier, rr, info);
    }

    /// <summary>Une partie (match-details) vue par <paramref name="me"/> ; null si le joueur n'y figure pas.</summary>
    internal static ValorantMatch? ParseMatch(JsonElement root, string me, CareerCatalog catalog)
    {
        var info = root.Obj("matchInfo");
        var players = root.Arr("players").ToList();
        var self = players.FirstOrDefault(p => p.Str("subject") == me);
        if (self.ValueKind != JsonValueKind.Object)
            return null;

        var queue = info.Str("queueID") ?? info.Str("queueId") ?? "";
        var myTeam = self.Str("teamId") ?? "";
        var teams = root.Arr("teams").ToList();
        var mine = teams.FirstOrDefault(t => t.Str("teamId") == myTeam);
        var others = teams.Where(t => t.Str("teamId") != myTeam).ToList();
        var deathmatch = teams.Count > 2 || queue is "deathmatch";

        var stats = self.Obj("stats");
        int Score(JsonElement p) => p.Obj("stats").Int("score");
        var ordered = players.OrderByDescending(Score).ToList();
        var placement = ordered.FindIndex(p => p.Str("subject") == me) + 1;
        var teamBest = players.Where(p => p.Str("teamId") == myTeam).Select(Score).DefaultIfEmpty(0).Max();

        int result;
        int teamRounds = mine.Int("roundsWon"), enemyRounds = others.Select(t => t.Int("roundsWon")).DefaultIfEmpty(0).Max();
        if (deathmatch)
        {
            teamRounds = stats.Int("kills");
            result = placement == 1 ? 1 : -1;
        }
        else if (mine.ValueKind == JsonValueKind.Object && mine.TryGetProperty("won", out var won) && won.ValueKind == JsonValueKind.True)
            result = 1;
        else
            result = teamRounds == enemyRounds ? 0 : -1;

        // Dégâts et zones touchées : somme sur toutes les manches.
        int damage = 0, head = 0, body = 0, legs = 0;
        foreach (var round in root.Arr("roundResults"))
            foreach (var ps in round.Arr("playerStats"))
            {
                if (ps.Str("subject") != me)
                    continue;
                foreach (var d in ps.Arr("damage"))
                {
                    damage += d.Int("damage");
                    head += d.Int("headshots");
                    body += d.Int("bodyshots");
                    legs += d.Int("legshots");
                }
            }

        var rounds = stats.Int("roundsPlayed");
        if (rounds == 0)
            rounds = root.Arr("roundResults").Count();
        var startMs = info.TryGetProperty("gameStartMillis", out var sm) && sm.TryGetInt64(out var ms) ? ms : 0;
        var lengthMs = info.TryGetProperty("gameLengthMillis", out var lm) && lm.TryGetInt64(out var len) ? len : 0;
        var map = catalog.Map(info.Str("mapId"));
        var agentId = self.Str("characterId") ?? "";
        var agent = catalog.Agent(agentId);

        return new ValorantMatch(
            info.Str("matchId") ?? "", DateTimeOffset.FromUnixTimeMilliseconds(startMs), (int)(lengthMs / 1000),
            queue, catalog.Queue(queue), map.Name, map.Image, agentId.ToLowerInvariant(), agent.Name, agent.Icon,
            result, teamRounds, enemyRounds, placement, players.Count,
            !deathmatch && Score(self) == teamBest && teamBest > 0,
            stats.Int("kills"), stats.Int("deaths"), stats.Int("assists"), stats.Int("score"), rounds,
            damage, head, body, legs, self.Int("competitiveTier"), null, deathmatch, info.Str("mapId"));
    }
}

/// <summary>Le serveur de Riot a limité le débit : la carrière est enregistrée avec ce qui a pu être lu.</summary>
public sealed class ValorantRateLimitedException(ValorantCareer partial)
    : Exception(Loc.T("Riot limite le nombre de demandes : une partie de l'historique sera lue au prochain actualiser."))
{
    public ValorantCareer Partial { get; } = partial;
}

/// <summary>Noms et images (rangs, actes, cartes, agents, modes) d'après valorant-api.com, en mémoire.</summary>
internal sealed class CareerCatalog
{
    private static readonly Dictionary<string, CareerCatalog> Loaded = [];

    private readonly string _language;
    private readonly Dictionary<string, Dictionary<int, (string Name, string? Icon, string? Color)>> _tierSets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _seasonTiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, DateTimeOffset Start, DateTimeOffset End, string? Parent, string Type)> _seasons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string? Image)> _maps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string? Icon)> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Portrait, string? Background, string? Color1, string? Color2)> _agentArt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string? Icon)> _abilities = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _queues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string? Icon)> _weapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Wide, string? Small)> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _titles = new(StringComparer.OrdinalIgnoreCase);
    private string? _latestTierSet;

    private CareerCatalog(string language) => _language = language;

    public static async Task<CareerCatalog> GetAsync(string language, CancellationToken ct)
    {
        if (Loaded.TryGetValue(language, out var ready))
            return ready;
        var catalog = new CareerCatalog(language);
        var q = $"?language={language}";
        await Task.WhenAll(
            Try(catalog.LoadTiersAsync(q, ct)),
            Try(catalog.LoadSeasonsAsync(q, ct)),
            Try(catalog.LoadMapsAsync(q, ct)),
            Try(catalog.LoadAgentsAsync(q, ct)),
            Try(catalog.LoadQueuesAsync(q, ct)),
            Try(catalog.LoadWeaponsAsync(q, ct)));
        if (catalog._tierSets.Count > 0)
            Loaded[language] = catalog; // sinon on retentera à la prochaine lecture
        return catalog;
    }

    private static async Task Try(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Sans le catalogue, les noms bruts restent affichés.
        }
    }

    private async Task LoadTiersAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/competitivetiers{q}", ct);
        foreach (var set in doc.RootElement.Arr("data"))
        {
            if (set.Str("uuid") is not { } id)
                continue;
            var tiers = new Dictionary<int, (string, string?, string?)>();
            foreach (var t in set.Arr("tiers"))
                tiers[t.Int("tier")] = (Cap(t.Str("tierName") ?? ""), t.Str("largeIcon") ?? t.Str("smallIcon"), t.Str("color"));
            _tierSets[id] = tiers;
            _latestTierSet = id; // la liste va du plus ancien au plus récent
        }
        using var comp = await GameHttp.GetJsonAsync("https://valorant-api.com/v1/seasons/competitive", ct);
        foreach (var s in comp.RootElement.Arr("data"))
            if (s.Str("seasonUuid") is { } season && s.Str("competitiveTiersUuid") is { } set)
                _seasonTiers[season] = set;
    }

    private async Task LoadSeasonsAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/seasons{q}", ct);
        foreach (var s in doc.RootElement.Arr("data"))
            if (s.Str("uuid") is { } id)
                _seasons[id] = (s.Str("displayName") ?? "", Date(s.Str("startTime")), Date(s.Str("endTime")), s.Str("parentUuid"), s.Str("type") ?? "");
    }

    private async Task LoadMapsAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/maps{q}", ct);
        foreach (var m in doc.RootElement.Arr("data"))
            if (m.Str("mapUrl") is { } url)
                _maps[url] = (m.Str("displayName") ?? "", m.Str("listViewIcon") ?? m.Str("splash"));
    }

    private async Task LoadAgentsAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/agents{q}&isPlayableCharacter=true", ct);
        foreach (var a in doc.RootElement.Arr("data"))
            if (a.Str("uuid") is { } id)
            {
                _agents[id] = (a.Str("displayName") ?? "", a.Str("displayIconSmall") ?? a.Str("displayIcon"));
                var colors = a.Arr("backgroundGradientColors").Select(c => c.GetString()).OfType<string>()
                    .ToList(); // « RRGGBBAA », lu par GameFormat.Hex
                _agentArt[id] = (a.Str("fullPortrait"), a.Str("background"), colors.ElementAtOrDefault(0), colors.ElementAtOrDefault(1));
                foreach (var ab in a.Arr("abilities"))
                    if (ab.Str("slot") is { } slot && ab.Str("displayName") is { Length: > 0 } name)
                        _abilities[$"{id}/{slot}"] = (name, ab.Str("displayIcon"));
            }
    }

    /// <summary>
    /// Capacité d'un agent d'après l'objet de dégâts de Riot (« Ability1 », « Ability2 », « GrenadeAbility », « Ultimate ») ;
    /// nom vide si inconnue.
    /// </summary>
    public (string Name, string? Icon) Ability(string agentId, string item) =>
        _abilities.TryGetValue($"{agentId}/{(item == "GrenadeAbility" ? "Grenade" : item)}", out var a) ? a : ("", null);

    private async Task LoadQueuesAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/gamemodes/queues{q}", ct);
        foreach (var x in doc.RootElement.Arr("data"))
            if (x.Str("queueId") is { Length: > 0 } id)
                _queues[id] = x.Str("dropdownText") ?? x.Str("displayName") ?? id;
    }

    private async Task LoadWeaponsAsync(string q, CancellationToken ct)
    {
        using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/weapons{q}", ct);
        foreach (var w in doc.RootElement.Arr("data"))
            if (w.Str("uuid") is { } id)
                _weapons[id] = (w.Str("displayName") ?? "", w.Str("killStreamIcon") ?? w.Str("displayIcon"));
    }

    /// <summary>Arme d'après son uuid (Riot l'écrit parfois en majuscules) ; nom vide si inconnue.</summary>
    public (string Name, string? Icon) Weapon(string? id) =>
        id is not null && _weapons.TryGetValue(id, out var w) ? w : ("", null);

    private static DateTimeOffset Date(string? s) =>
        DateTimeOffset.TryParse(s, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTimeOffset.MinValue;

    /// <summary>« ÉPISODE 9 » → « Épisode 9 », « ACTE VI » → « Acte VI », « IMMORTEL 2 » → « Immortel 2 » (chiffres romains et codes gardés).</summary>
    private static string Cap(string s) =>
        string.Join(' ', s.Split(' ').Select(w =>
            w.Length <= 1 || w.Any(char.IsDigit) || w.All(c => "IVXLC".Contains(c))
                ? w
                : char.ToUpper(w[0], Loc.Culture) + w[1..].ToLower(Loc.Culture)));

    /// <summary>Acte classé en cours (d'après les dates de valorant-api).</summary>
    public string? CurrentActId
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return _seasons.Where(s => s.Value.Type.EndsWith("Act", StringComparison.Ordinal) && s.Value.Start <= now && now < s.Value.End)
                .Select(s => s.Key).FirstOrDefault();
        }
    }

    /// <summary>« Épisode 9 · Acte III » (ou le nom seul pour les saisons récentes).</summary>
    public (string Name, DateTimeOffset Start) Act(string seasonId)
    {
        if (!_seasons.TryGetValue(seasonId, out var s))
            return (Loc.T("Acte inconnu"), DateTimeOffset.MinValue);
        var name = Cap(s.Name);
        if (s.Parent is { } parent && _seasons.TryGetValue(parent, out var episode) && episode.Name.Length > 0)
            name = $"{Cap(episode.Name)} · {name}";
        return (name, s.Start);
    }

    /// <summary>Nom, icône et couleur d'un rang, dans la grille de rangs de cet acte.</summary>
    public (string Name, string? Icon, string? Color) Tier(string seasonId, int tier)
    {
        var set = TierSet(seasonId) ?? _latestTierSet;
        if (set is not null && _tierSets[set].TryGetValue(tier, out var t))
            return tier == 0 ? (Loc.T("Non classé"), t.Icon, t.Color) : t;
        return (tier == 0 ? Loc.T("Non classé") : Loc.F("Rang {0}", tier), null, null);
    }

    /// <summary>
    /// Rang ramené à la grille actuelle pour comparer les actes : avant l'Épisode 5 il n'y avait pas Ascendant
    /// (Immortel commençait au rang 21), on décale donc de 3 les rangs Immortel/Radiant des anciennes grilles.
    /// </summary>
    public int Normalize(string seasonId, int tier)
    {
        if (tier < 21 || TierSet(seasonId) is not { } set)
            return tier;
        return _tierSets[set].Keys.Max() <= 24 ? tier + 3 : tier;
    }

    /// <summary>Grille de rangs d'un acte (valorant-api la range par acte, ou par épisode pour les saisons récentes).</summary>
    private string? TierSet(string seasonId)
    {
        if (_seasonTiers.TryGetValue(seasonId, out var id) && _tierSets.ContainsKey(id))
            return id;
        if (_seasons.TryGetValue(seasonId, out var s) && s.Parent is { } parent
            && _seasonTiers.TryGetValue(parent, out id) && _tierSets.ContainsKey(id))
            return id;
        return null;
    }

    public (string Name, string? Image) Map(string? mapUrl) =>
        mapUrl is not null && _maps.TryGetValue(mapUrl, out var m) ? m
            : (mapUrl?.Split('/').LastOrDefault() ?? Loc.T("Carte inconnue"), null);

    /// <summary>Partie gardée, avec les noms (mode, carte, agent) dans la langue de ce catalogue.</summary>
    public ValorantMatch Rename(ValorantMatch m)
    {
        var agent = _agents.TryGetValue(m.AgentId, out var a) ? a.Name : m.AgentName;
        // Parties gardées avant l'ajout de MapId : carte retrouvée par son image.
        var map = m.MapId is not null && _maps.TryGetValue(m.MapId, out var mp) ? mp.Name
            : _maps.Values.FirstOrDefault(x => x.Image is not null && x.Image == m.MapImage).Name ?? m.MapName;
        return m with { QueueName = Queue(m.QueueId), AgentName = agent, MapName = map };
    }

    public (string Name, string? Icon) Agent(string id) =>
        _agents.TryGetValue(id, out var a) ? a : (Loc.T("Agent"), null);

    public (string? Portrait, string? Background, string? Color1, string? Color2) AgentArt(string id) =>
        _agentArt.TryGetValue(id, out var a) ? a : default;

    public string Queue(string id)
    {
        if (id.Length == 0)
            return Loc.T("Personnalisée");
        if (_queues.TryGetValue(id, out var name))
            return Cap(name);
        return id switch
        {
            "competitive" => Loc.T("Compétition"),
            "unrated" => Loc.T("Non classé"),
            "swiftplay" => "Swiftplay",
            "spikerush" => "Spike Rush",
            "deathmatch" => "Deathmatch",
            "hurm" => Loc.T("Deathmatch par équipe"),
            "premier" => "Premier",
            "ggteam" => Loc.T("Escalade"),
            "onefa" => Loc.T("Réplication"),
            _ => id,
        };
    }

    public async Task<(string? Wide, string? Small)> CardAsync(string? id, CancellationToken ct)
    {
        if (id is null)
            return (null, null);
        if (_cards.TryGetValue(id, out var known))
            return known;
        try
        {
            using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/playercards/{id}", ct);
            var data = doc.RootElement.Obj("data");
            return _cards[id] = (data.Str("wideArt"), data.Str("smallArt"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return (null, null);
        }
    }

    public async Task<string?> TitleAsync(string? id, CancellationToken ct)
    {
        if (id is null)
            return null;
        if (_titles.TryGetValue(id, out var known))
            return known;
        try
        {
            using var doc = await GameHttp.GetJsonAsync($"https://valorant-api.com/v1/playertitles/{id}?language={_language}", ct);
            return _titles[id] = doc.RootElement.Obj("data").Str("titleText");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return null;
        }
    }
}
