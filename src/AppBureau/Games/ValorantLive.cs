using System.Net;
using System.Text;
using System.Text.Json;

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
    int ActGames);

/// <summary>Partie en cours : sélection d'agents (seule ton équipe est connue) ou partie lancée (les deux équipes).</summary>
public sealed record ValorantLiveMatch(string MatchId, bool InAgentSelect, string MapName, string? MapImage, string QueueName,
    IReadOnlyList<ValorantLivePlayer> Players);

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
        var raw = new List<(string Puuid, bool Ally, string Agent, JsonElement Identity)>();
        if (inGame)
        {
            var players = root.Arr("Players").ToList();
            var myTeam = players.FirstOrDefault(p => p.Str("Subject") == api.Puuid).Str("TeamID");
            foreach (var p in players)
                if (p.Str("Subject") is { } id)
                    raw.Add((id, p.Str("TeamID") == myTeam, p.Str("CharacterID") ?? "", p.Obj("PlayerIdentity")));
        }
        else
        {
            foreach (var p in root.Obj("AllyTeam").Arr("Players"))
                if (p.Str("Subject") is { } id)
                    raw.Add((id, true, p.Str("CharacterID") ?? "", p.Obj("PlayerIdentity")));
        }

        var names = await NamesAsync(api, raw.Select(r => r.Puuid).ToList(), ct);

        // Rangs : 3 demandes à la fois ; un échec (débit limité…) laisse le joueur « Non classé ».
        using var gate = new SemaphoreSlim(3);
        var players2 = await Task.WhenAll(raw.Select(async r =>
        {
            var me = r.Puuid == api.Puuid;
            var agent = catalog.Agent(r.Agent);
            var rank = await RankAsync(api, catalog, r.Puuid, gate, ct);
            return rank with
            {
                // Nom caché par le joueur : on ne le révèle pas (comme en jeu).
                Name = r.Identity.Obj("Incognito").ValueKind == JsonValueKind.True && !me ? null : names.GetValueOrDefault(r.Puuid),
                IsMe = me,
                IsAlly = r.Ally,
                AgentName = agent.Name,
                AgentIcon = agent.Icon,
                AccountLevel = r.Identity.Obj("HideAccountLevel").ValueKind == JsonValueKind.True && !me ? 0 : r.Identity.Int("AccountLevel"),
            };
        }));

        var map = catalog.Map(mapId);
        return new ValorantLiveMatch(matchId, !inGame, map.Name, map.Image, catalog.Queue(queue), players2);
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
        lock (Ranks)
            if (Ranks.TryGetValue(puuid, out var known) && DateTimeOffset.UtcNow - known.At < TimeSpan.FromMinutes(10))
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
                Ranks[puuid] = (DateTimeOffset.UtcNow, player);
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
}
