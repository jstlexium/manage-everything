using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>Un joueur de la partie, avec ses stats calculées manche par manche et ses deux notes sur 10.</summary>
public sealed record MatchPlayerReport(
    string Puuid, string Name, string Tag, string TeamId, bool IsMe, bool IsAlly,
    string AgentName, string? AgentIcon, string TierName, string? TierIcon,
    int Kills, int Deaths, int Assists, int Score, int Rounds, int Damage, int DamageTaken,
    int Headshots, int Bodyshots, int Legshots, int FirstKills, int FirstDeaths, int KastRounds, int SurvivedRounds,
    int TwoKills, int ThreeKills, int FourKills, int Aces, int ClutchesWon, int ClutchesPlayed, int Plants, int Defuses,
    double Performance, double Tracker, int TrackerRank)
{
    public double Acs => Rounds > 0 ? Score / (double)Rounds : 0;
    public double Adr => Rounds > 0 ? Damage / (double)Rounds : 0;
    public double Kd => Kills / (double)Math.Max(1, Deaths);
    public double Kast => Rounds > 0 ? 100.0 * KastRounds / Rounds : 0;
    public double Hs => Headshots + Bodyshots + Legshots is var s and > 0 ? 100.0 * Headshots / s : 0;
}

/// <summary>Une victime (ou le tueur) : agent, joueur, arme, moment de la manche.</summary>
public sealed record MatchKill(int TimeMs, string Agent, string Player, string Weapon);

/// <summary>Une manche vue par le joueur.</summary>
public sealed record MatchRoundReport(
    int Number, bool Won, bool Attacking, string Outcome, int AllyScore, int EnemyScore,
    IReadOnlyList<MatchKill> Kills, MatchKill? Death, int Damage, bool FirstKill, bool FirstDeath, bool Kast,
    // « 1v3 » quand le joueur s'est retrouvé seul en vie face à 3 ennemis.
    string? Clutch, bool ClutchWon, int Loadout, string? Weapon, string AllyBuy, string EnemyBuy, bool Planted, bool Defused);

/// <summary>Bilan d'un camp, d'un type d'achat, d'une arme ou d'un adversaire.</summary>
public sealed record MatchTally(string Name, string? Icon, int Count, int Won, int Kills, int Deaths, int Damage, string? Detail = null);

/// <summary>Une remarque de l'analyse (point fort ou point à travailler).</summary>
public sealed record MatchInsight(bool Positive, string Text);

public sealed record ValorantMatchReport(
    string MatchId, string MapName, string? MapImage, string QueueName, DateTimeOffset Start, int DurationSeconds,
    int Result, int AllyRounds, int EnemyRounds, bool HasRounds, bool StartedAttack,
    MatchPlayerReport Me, IReadOnlyList<MatchPlayerReport> Players, IReadOnlyList<MatchRoundReport> Rounds,
    IReadOnlyList<MatchTally> Sides, IReadOnlyList<MatchTally> Economy, IReadOnlyList<MatchTally> Weapons,
    IReadOnlyList<MatchTally> Duels, IReadOnlyList<MatchInsight> Insights);

/// <summary>
/// Détail d'une partie (façon tracker) : manche par manche, camps, économie, armes, duels, tableau des scores,
/// note de performance et Tracker Score sur 10. Le JSON brut de Riot est gardé compressé sur disque
/// (une partie terminée ne change plus), lu pendant l'actualisation de la carrière ou à la demande.
/// </summary>
public static class ValorantMatchService
{
    private static string CacheName(string id) => $"valorant-match-{id}.json.gz";

    internal static void Save(string id, string json)
    {
        try
        {
            Directory.CreateDirectory(GameHttp.CacheDir);
            using var file = File.Create(GameHttp.CachePath(CacheName(id)));
            using var zip = new GZipStream(file, CompressionLevel.SmallestSize);
            zip.Write(Encoding.UTF8.GetBytes(json));
        }
        catch
        {
            // Pas de cache : la partie sera redemandée à Riot à l'ouverture.
        }
    }

    internal static string? Read(string id)
    {
        try
        {
            var path = GameHttp.CachePath(CacheName(id));
            if (!File.Exists(path))
                return null;
            using var zip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var reader = new StreamReader(zip, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Efface les parties gardées qui ne sont plus dans aucune carrière.</summary>
    internal static void Prune(IReadOnlySet<string> keepIds)
    {
        foreach (var file in Directory.EnumerateFiles(GameHttp.CacheDir, "valorant-match-*.json.gz"))
        {
            var id = Path.GetFileName(file)["valorant-match-".Length..^".json.gz".Length];
            if (!keepIds.Contains(id))
                File.Delete(file);
        }
    }

    /// <summary>Rapport de la partie <paramref name="matchId"/> vue par <paramref name="puuid"/>.</summary>
    public static async Task<ValorantMatchReport> GetAsync(string matchId, string puuid, string language, CancellationToken ct)
    {
        var catalog = await CareerCatalog.GetAsync(language, ct);
        var json = Read(matchId);
        if (json is null)
        {
            var api = await ValorantStoreService.ConnectAsync(ct);
            using var request = api.Request(HttpMethod.Get, $"{api.Pd}/match-details/v1/matches/{matchId}");
            using var response = await GameHttp.Client.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new ValorantException(ValorantError.Failed, Loc.T("Riot limite le nombre de demandes : réessaie dans une minute."));
            if (!response.IsSuccessStatusCode)
                throw new ValorantException(ValorantError.Failed, Loc.F("Détail de la partie indisponible (erreur {0}).", (int)response.StatusCode));
            json = await response.Content.ReadAsStringAsync(ct);
            Save(matchId, json);
        }
        using var doc = JsonDocument.Parse(json);
        return Analyze(doc.RootElement, puuid, catalog);
    }

    // ======================= Analyse =======================

    private sealed class Acc
    {
        public int Rounds, Damage, Taken, Head, Body, Legs, FirstKills, FirstDeaths, Kast, Survived, ClutchesWon, ClutchesPlayed, Plants, Defuses;
        public readonly int[] Multi = new int[6];
    }

    private sealed record Kill(int Time, string Killer, string Victim, IReadOnlyList<string> Assists, string Weapon, string? Icon);

    // Bornes des notes : en dessous de la première valeur 0, au-dessus de la seconde le maximum.
    // ACS, K/D, ADR, KAST %, impact par manche ((1ers kills − 1res morts + manches à 3 kills et plus + clutchs) / manches), HS %.
    private static readonly (double Low, double High, double Weight)[] Scale =
    [
        (100, 330, 0.30), (0.5, 1.8, 0.15), (60, 200, 0.15), (50, 90, 0.20), (-0.15, 0.25, 0.10), (8, 35, 0.10),
    ];

    private static double[] Metrics(Acc a, int kills, int deaths, int score)
    {
        var r = Math.Max(1, a.Rounds);
        var shots = a.Head + a.Body + a.Legs;
        return
        [
            score / (double)r, kills / (double)Math.Max(1, deaths), a.Damage / (double)r, 100.0 * a.Kast / r,
            (a.FirstKills - a.FirstDeaths + a.Multi[3] + a.Multi[4] + a.Multi[5] + a.ClutchesWon) / (double)r,
            shots > 0 ? 100.0 * a.Head / shots : 0,
        ];
    }

    /// <summary>Performance sur 10 : chaque stat comparée à des repères fixes (100 ACS = 0, 330 ACS = max…).</summary>
    internal static double Performance(double[] m) =>
        10 * m.Select((v, i) => Scale[i].Weight * Math.Clamp((v - Scale[i].Low) / (Scale[i].High - Scale[i].Low), 0, 1)).Sum();

    /// <summary>
    /// Tracker Score sur 10 : 60 % la place face aux autres joueurs de la partie (stat par stat), 40 % la performance,
    /// ± 0,3 selon victoire ou défaite.
    /// </summary>
    internal static double Tracker(double[] mine, IReadOnlyList<double[]> lobby, double performance, int result)
    {
        var others = lobby.Count - 1;
        var relative = others <= 0 ? 0.5 : mine.Select((v, i) =>
        {
            double below = lobby.Count(o => o[i] < v), same = lobby.Count(o => o[i] == v) - 1;
            return Scale[i].Weight * (below + same / 2) / others;
        }).Sum();
        return Math.Clamp(10 * (0.6 * relative + 0.04 * performance) + 0.3 * result, 0, 10);
    }

    internal static ValorantMatchReport Analyze(JsonElement root, string me, CareerCatalog catalog)
    {
        var info = root.Obj("matchInfo");
        var queue = info.Str("queueID") ?? info.Str("queueId") ?? "";
        var season = info.Str("seasonId") ?? "";
        var players = root.Arr("players").Where(p => p.Str("subject") is { Length: > 0 }).ToList();
        var self = players.FirstOrDefault(p => p.Str("subject") == me);
        if (self.ValueKind != JsonValueKind.Object)
            throw new ValorantException(ValorantError.Failed, Loc.T("Ce compte ne figure pas dans cette partie."));

        var team = players.GroupBy(p => p.Str("subject")!).ToDictionary(g => g.Key, g => g.First().Str("teamId") ?? "");
        var myTeam = team[me];
        var teams = root.Arr("teams").ToList();
        var enemyTeam = teams.Select(t => t.Str("teamId")).FirstOrDefault(t => t is not null && t != myTeam)
                        ?? team.Values.FirstOrDefault(t => t != myTeam) ?? "";
        string Other(string t) => t == myTeam ? enemyTeam : myTeam;
        var deathmatch = teams.Count > 2 || queue is "deathmatch";
        var half = queue switch { "swiftplay" => 4, "spikerush" => 3, _ => 12 };
        var acc = team.Keys.ToDictionary(id => id, _ => new Acc());
        var characterOf = players.ToDictionary(p => p.Str("subject")!, p => p.Str("characterId") ?? "");
        var agents = characterOf.ToDictionary(c => c.Key, c => catalog.Agent(c.Value));
        var agentOf = agents.ToDictionary(a => a.Key, a => a.Value.Name);
        var nameOf = players.ToDictionary(p => p.Str("subject")!, p => p.Str("gameName") ?? "");

        var rounds = new List<MatchRoundReport>();
        int ally = 0, enemy = 0;
        var sides = new[] { new Tally(Loc.T("Attaque")), new Tally(Loc.T("Défense")) };
        var buys = new Dictionary<string, Tally>();
        var weapons = new Dictionary<string, Tally>();
        var duels = new Dictionary<string, Tally>();

        foreach (var r in deathmatch ? Enumerable.Empty<JsonElement>() : root.Arr("roundResults").OrderBy(r => r.Int("roundNum")))
        {
            var n = r.Int("roundNum");
            var winner = r.Str("winningTeam") ?? "";
            var won = winner == myTeam;
            if (won)
                ally++;
            else if (winner.Length > 0)
                enemy++;
            var stats = r.Arr("playerStats").Where(ps => ps.Str("subject") is { } s && acc.ContainsKey(s)).ToList();
            var kills = stats.SelectMany(ps => ps.Arr("kills")).Select(k => ParseKill(k, catalog, characterOf))
                .Where(k => acc.ContainsKey(k.Victim)).OrderBy(k => k.Time).ToList();
            // Tués par un joueur (pas le spike, pas une chute).
            var real = kills.Where(k => k.Killer != k.Victim && acc.ContainsKey(k.Killer)).ToList();

            // Camp attaquant : rôle du gagnant, sinon équipe du poseur de spike, sinon règle des mi-temps (Rouge attaque d'abord).
            var role = r.Str("winningTeamRole");
            var planter = r.Str("bombPlanter") ?? "";
            var attackers = role is "Attacker" or "Defender" && winner.Length > 0 ? (role == "Attacker" ? winner : Other(winner))
                : team.TryGetValue(planter, out var pt) ? pt
                : (n < 2 * half ? n / half % 2 == 0 : (n - 2 * half) % 2 == 0) ? "Red" : "Blue";
            var attacking = attackers == myTeam;

            // Dégâts, coups, achats.
            var damage = new Dictionary<string, int>();
            var loadout = new Dictionary<string, int>();
            foreach (var ps in stats)
            {
                var id = ps.Str("subject")!;
                var a = acc[id];
                a.Rounds++;
                loadout[id] = ps.Obj("economy").Int("loadoutValue");
                foreach (var d in ps.Arr("damage"))
                {
                    var dmg = d.Int("damage");
                    a.Damage += dmg;
                    a.Head += d.Int("headshots");
                    a.Body += d.Int("bodyshots");
                    a.Legs += d.Int("legshots");
                    damage[id] = damage.GetValueOrDefault(id) + dmg;
                    if (d.Str("receiver") is { } to && acc.TryGetValue(to, out var victim))
                        victim.Taken += dmg;
                }
            }

            // Multi-kills, ouverture, KAST (kill, assist, survie ou mort échangée dans les 5 s).
            var killsBy = real.GroupBy(k => k.Killer).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (id, c) in killsBy)
                acc[id].Multi[Math.Min(c, 5)]++;
            var first = real.FirstOrDefault();
            if (first is not null)
            {
                acc[first.Killer].FirstKills++;
                acc[first.Victim].FirstDeaths++;
            }
            var dead = kills.Select(k => k.Victim).ToHashSet();
            var traded = kills.Where(k => real.Any(t => t.Victim == k.Killer && t.Time >= k.Time && t.Time - k.Time <= 5000
                                                        && team[t.Killer] == team[k.Victim])).Select(k => k.Victim).ToHashSet();
            var assisted = real.SelectMany(k => k.Assists).ToHashSet();
            var kast = new HashSet<string>();
            foreach (var ps in stats)
            {
                var id = ps.Str("subject")!;
                if (!dead.Contains(id))
                    acc[id].Survived++;
                if (killsBy.ContainsKey(id) || assisted.Contains(id) || !dead.Contains(id) || traded.Contains(id))
                {
                    acc[id].Kast++;
                    kast.Add(id);
                }
            }

            // Clutch : premier moment où une équipe n'a plus qu'un joueur en vie face à au moins un ennemi.
            var alive = stats.Select(ps => ps.Str("subject")!).GroupBy(id => team[id]).ToDictionary(g => g.Key, g => g.ToHashSet());
            var clutch = new Dictionary<string, (string Player, int Versus)>();
            foreach (var k in kills)
            {
                alive.GetValueOrDefault(team[k.Victim])?.Remove(k.Victim);
                foreach (var (t, set) in alive)
                    if (!clutch.ContainsKey(t) && set.Count == 1 && alive.GetValueOrDefault(Other(t))?.Count > 0)
                        clutch[t] = (set.First(), alive[Other(t)].Count);
            }
            foreach (var (t, (player, _)) in clutch)
            {
                acc[player].ClutchesPlayed++;
                if (winner == t)
                    acc[player].ClutchesWon++;
            }
            if (planter.Length > 0 && acc.TryGetValue(planter, out var pa))
                pa.Plants++;
            if (r.Str("bombDefuser") is { Length: > 0 } defuser && acc.TryGetValue(defuser, out var da))
                da.Defuses++;

            // Vue du joueur.
            var mine = real.Where(k => k.Killer == me).ToList();
            var death = kills.FirstOrDefault(k => k.Victim == me);
            var myClutch = clutch.TryGetValue(myTeam, out var c1) && c1.Player == me ? c1 : default;
            string Buy(string t)
            {
                if (n == 0 || n == half)
                    return Loc.T("Pistolet");
                var total = loadout.Where(l => team[l.Key] == t).Sum(l => l.Value);
                return total < 5000 ? Loc.T("Éco") : total < 10000 ? Loc.T("Semi-éco") : total < 20000 ? Loc.T("Semi-achat") : Loc.T("Achat complet");
            }
            var allyBuy = Buy(myTeam);
            var myDamage = damage.GetValueOrDefault(me);
            var side = sides[attacking ? 0 : 1];
            side.Add(won, mine.Count, death is not null ? 1 : 0, myDamage);
            (buys.TryGetValue(allyBuy, out var b) ? b : buys[allyBuy] = new Tally(allyBuy)).Add(won, mine.Count, death is not null ? 1 : 0, myDamage);
            foreach (var k in mine)
            {
                (weapons.TryGetValue(k.Weapon, out var w) ? w : weapons[k.Weapon] = new Tally(k.Weapon) { Icon = k.Icon }).Kills++;
                Duel(duels, k.Victim, agents, nameOf).Kills++;
            }
            if (death is not null && death.Killer != me && acc.ContainsKey(death.Killer))
                Duel(duels, death.Killer, agents, nameOf).Deaths++;

            var my = stats.FirstOrDefault(ps => ps.Str("subject") == me);
            rounds.Add(new MatchRoundReport(
                n + 1, won, attacking, Outcome(r), ally, enemy,
                mine.Select(k => new MatchKill(k.Time, agentOf[k.Victim], nameOf[k.Victim], k.Weapon)).ToList(),
                death is null ? null
                    // Spike ou chute : pas de tueur (agent vide).
                    : death.Killer == me || !acc.ContainsKey(death.Killer) ? new MatchKill(death.Time, "", "", death.Weapon)
                    : new MatchKill(death.Time, agentOf[death.Killer], nameOf[death.Killer], death.Weapon),
                myDamage, first?.Killer == me, first?.Victim == me, kast.Contains(me),
                myClutch.Player is null ? null : $"1v{myClutch.Versus}", myClutch.Player is not null && won,
                my.Obj("economy").Int("loadoutValue"), catalog.Weapon(my.Obj("economy").Str("weapon")).Name is { Length: > 0 } wn ? wn : null,
                allyBuy, Buy(enemyTeam), planter == me, r.Str("bombDefuser") == me));
        }

        // Joueurs : stats, puis notes (le Tracker Score compare chacun aux autres).
        var result = ResultOf(teams, myTeam, ally, enemy);
        var metrics = players.ToDictionary(p => p.Str("subject")!, p =>
        {
            var s = p.Obj("stats");
            var a = acc[p.Str("subject")!];
            if (a.Rounds == 0)
                a.Rounds = s.Int("roundsPlayed");
            return Metrics(a, s.Int("kills"), s.Int("deaths"), s.Int("score"));
        });
        var lobby = metrics.Values.ToList();
        var reports = players.Select(p =>
        {
            var id = p.Str("subject")!;
            var s = p.Obj("stats");
            var a = acc[id];
            var hasRounds = rounds.Count > 0;
            var perf = hasRounds ? Performance(metrics[id]) : 0;
            var teamResult = team[id] == myTeam ? result : -result;
            var agent = catalog.Agent(p.Str("characterId") ?? "");
            var tier = catalog.Tier(season, p.Int("competitiveTier"));
            return new MatchPlayerReport(id, nameOf[id], p.Str("tagLine") ?? "", team[id], id == me, team[id] == myTeam,
                agent.Name, agent.Icon, tier.Name, tier.Icon,
                s.Int("kills"), s.Int("deaths"), s.Int("assists"), s.Int("score"), a.Rounds, a.Damage, a.Taken,
                a.Head, a.Body, a.Legs, a.FirstKills, a.FirstDeaths, a.Kast, a.Survived,
                a.Multi[2], a.Multi[3], a.Multi[4], a.Multi[5], a.ClutchesWon, a.ClutchesPlayed, a.Plants, a.Defuses,
                Math.Round(perf, 1), hasRounds ? Math.Round(Tracker(metrics[id], lobby, perf, teamResult), 1) : 0, 0);
        }).ToList();
        var ranked = reports.OrderByDescending(p => p.Tracker).ThenByDescending(p => p.Score).ToList();
        reports = reports.Select(p => p with { TrackerRank = ranked.IndexOf(p) + 1 })
            .OrderByDescending(p => p.IsAlly).ThenByDescending(p => p.Score).ToList();
        var meReport = reports.First(p => p.IsMe);

        var startMs = info.TryGetProperty("gameStartMillis", out var sm) && sm.TryGetInt64(out var ms) ? ms : 0;
        var lengthMs = info.TryGetProperty("gameLengthMillis", out var lm) && lm.TryGetInt64(out var len) ? len : 0;
        var map = catalog.Map(info.Str("mapId"));
        if (deathmatch)
            (ally, enemy) = (meReport.Kills, 0);
        var report = new ValorantMatchReport(
            info.Str("matchId") ?? "", map.Name, map.Image, catalog.Queue(queue),
            DateTimeOffset.FromUnixTimeMilliseconds(startMs), (int)(lengthMs / 1000),
            deathmatch ? (ranked[0].IsMe ? 1 : -1) : result, ally, enemy, rounds.Count > 0, rounds.FirstOrDefault()?.Attacking ?? false,
            meReport, reports, rounds,
            sides.Where(s => s.Count > 0).Select(s => s.ToTally()).ToList(),
            buys.Values.OrderBy(b => BuyOrder(b.Name)).Select(b => b.ToTally()).ToList(),
            weapons.Values.OrderByDescending(w => w.Kills).Select(w => w.ToTally()).ToList(),
            duels.Values.OrderByDescending(d => d.Kills - d.Deaths).ThenByDescending(d => d.Kills).Select(d => d.ToTally()).ToList(),
            []);
        return report with { Insights = Insights(report) };
    }

    private static int ResultOf(List<JsonElement> teams, string myTeam, int ally, int enemy)
    {
        var mine = teams.FirstOrDefault(t => t.Str("teamId") == myTeam);
        if (mine.ValueKind == JsonValueKind.Object && mine.TryGetProperty("won", out var won) && won.ValueKind == JsonValueKind.True)
            return 1;
        if (teams.Any(t => t.Str("teamId") != myTeam && t.TryGetProperty("won", out var w) && w.ValueKind == JsonValueKind.True))
            return -1;
        return Math.Sign(ally - enemy);
    }

    private static int BuyOrder(string name) =>
        Array.IndexOf(new[] { Loc.T("Pistolet"), Loc.T("Éco"), Loc.T("Semi-éco"), Loc.T("Semi-achat"), Loc.T("Achat complet") }, name);

    private static Tally Duel(Dictionary<string, Tally> duels, string id, Dictionary<string, (string Name, string? Icon)> agents, Dictionary<string, string> nameOf)
    {
        if (!duels.TryGetValue(id, out var t))
        {
            var agent = agents.GetValueOrDefault(id);
            duels[id] = t = new Tally(nameOf.GetValueOrDefault(id, "") is { Length: > 0 } name ? name : agent.Name ?? "")
                // Riot masque souvent les pseudos : l'agent sert alors de nom (pas répété en détail).
                { Icon = agent.Icon, Detail = nameOf.GetValueOrDefault(id, "").Length > 0 ? agent.Name : null };
        }
        return t;
    }

    private static Kill ParseKill(JsonElement k, CareerCatalog catalog, Dictionary<string, string> characterOf)
    {
        var time = k.Int("roundTime") is > 0 and var rt ? rt : k.Int("timeSinceRoundStartMillis");
        // Assistants : liste de puuid (ou d'objets { assistant } selon la version).
        var assists = k.Arr("assistants")
            .Select(a => a.ValueKind == JsonValueKind.String ? a.GetString() : a.Str("assistant") ?? a.Str("puuid"))
            .OfType<string>().ToList();
        var fd = k.Obj("finishingDamage");
        var item = fd.Str("damageItem") ?? "";
        var gun = catalog.Weapon(item);
        var killer = k.Str("killer") ?? "";
        // Kill à la capacité : nom et icône de la capacité de l'agent du tueur.
        if (gun.Name.Length == 0 && fd.Str("damageType") == "Ability")
            gun = catalog.Ability(characterOf.GetValueOrDefault(killer, ""), item);
        var weapon = gun.Name is { Length: > 0 } known ? known
            : fd.Str("damageType") switch
            {
                "Bomb" => "Spike",
                "Melee" => Loc.T("Couteau"),
                "Fall" => Loc.T("Chute"),
                "Ability" => item == "Ultimate" ? Loc.T("Ultime") : Loc.T("Capacité"),
                _ => Loc.T("Autre"),
            };
        return new Kill(time, killer, k.Str("victim") ?? "", assists, weapon, gun.Icon);
    }

    private static string Outcome(JsonElement r)
    {
        var text = $"{r.Str("roundResultCode")}|{r.Str("roundResult")}";
        return text.Contains("Deton", StringComparison.OrdinalIgnoreCase) ? Loc.T("Spike explosé")
            : text.Contains("Defus", StringComparison.OrdinalIgnoreCase) ? Loc.T("Spike désamorcé")
            : text.Contains("Surrender", StringComparison.OrdinalIgnoreCase) ? Loc.T("Abandon")
            : text.Contains("timer", StringComparison.OrdinalIgnoreCase) ? Loc.T("Temps écoulé")
            : Loc.T("Élimination");
    }

    private sealed class Tally(string name)
    {
        public string Name { get; } = name;
        public string? Icon { get; init; }
        public string? Detail { get; init; }
        public int Count, Won, Kills, Deaths, Damage;

        public void Add(bool won, int kills, int deaths, int damage)
        {
            Count++;
            Won += won ? 1 : 0;
            Kills += kills;
            Deaths += deaths;
            Damage += damage;
        }

        public MatchTally ToTally() => new(Name, Icon, Count, Won, Kills, Deaths, Damage, Detail);
    }

    // ======================= Remarques =======================

    private static string Pct(double v) => Loc.F("{0} %", Math.Round(v).ToString("0", Loc.Culture));

    internal static List<MatchInsight> Insights(ValorantMatchReport r)
    {
        var list = new List<MatchInsight>();
        var me = r.Me;
        if (!r.HasRounds || me.Rounds == 0)
            return list;
        void Add(bool positive, string text) => list.Add(new MatchInsight(positive, text));

        Add(me.TrackerRank <= 3, Loc.F("Tracker Score {0}/10 : classé n° {1} sur les {2} joueurs de la partie.",
            me.Tracker.ToString("0.0", Loc.Culture), me.TrackerRank, r.Players.Count));
        var team = r.Players.Where(p => p.IsAlly).ToList();
        if (team.Count > 1 && team.MaxBy(p => p.Acs) == me)
            Add(true, Loc.F("Meilleur ACS de ton équipe ({0}).", Math.Round(me.Acs).ToString("0", Loc.Culture)));
        else if (team.Count > 1 && team.MinBy(p => p.Acs) == me)
            Add(false, Loc.T("ACS le plus bas de ton équipe : cherche plus de dégâts et d'impact par manche."));

        foreach (var side in r.Sides)
            Add(side.Won * 2 >= side.Count, Loc.F("{0} : {1}/{2} manches gagnées, K/D {3}, {4} dégâts par manche.",
                side.Name, side.Won, side.Count, (side.Kills / (double)Math.Max(1, side.Deaths)).ToString("0.00", Loc.Culture),
                Math.Round(side.Damage / (double)side.Count).ToString("0", Loc.Culture)));
        // Côté faible : au moins 25 points de victoires de moins que l'autre, et sous 50 %.
        if (r.Sides.Count == 2)
        {
            double Rate(MatchTally s) => 100.0 * s.Won / s.Count;
            var weak = r.Sides.MinBy(Rate)!;
            var strong = r.Sides.MaxBy(Rate)!;
            if (Rate(strong) - Rate(weak) >= 25 && Rate(weak) < 50)
                Add(false, Loc.F("Côté à travailler : {0} ({1} de manches gagnées contre {2}).",
                    weak.Name.ToLower(Loc.Culture), Pct(Rate(weak)), Pct(Rate(strong))));
        }

        if (me.FirstKills + me.FirstDeaths > 0)
            Add(me.FirstKills >= me.FirstDeaths, Loc.F("Duels d'ouverture : {0} gagnés, {1} perdus.", me.FirstKills, me.FirstDeaths));
        if (me.FirstDeaths >= 4 && me.FirstDeaths > me.FirstKills)
            Add(false, Loc.F("Tu meurs en premier dans {0} manches : évite de prendre le premier duel sans soutien.", me.FirstDeaths));

        Add(me.Kast >= 70, Loc.F("KAST {0} : impact (kill, assist, survie ou mort échangée) dans {1} manches sur {2}.",
            Pct(me.Kast), me.KastRounds, me.Rounds));
        Add(me.SurvivedRounds * 3 >= me.Rounds, Loc.F("Survie : {0} des manches.", Pct(100.0 * me.SurvivedRounds / me.Rounds)));
        Add(me.Damage >= me.DamageTaken, Loc.F("Dégâts : {0} infligés pour {1} reçus.", me.Damage, me.DamageTaken));
        if (me.Headshots + me.Bodyshots + me.Legshots > 0)
            Add(me.Hs >= 22, me.Hs >= 22 ? Loc.F("Bonne visée : {0} de tirs à la tête.", Pct(me.Hs))
                : Loc.F("Seulement {0} de tirs à la tête : garde le viseur à hauteur de tête.", Pct(me.Hs)));

        var multi = me.ThreeKills + me.FourKills + me.Aces;
        if (multi > 0)
            Add(true, me.Aces > 0 ? Loc.F("{0} manches à 3 kills ou plus, dont {1} ACE.", multi, me.Aces)
                : Loc.F("{0} manches à 3 kills ou plus.", multi));
        if (me.ClutchesPlayed > 0)
            Add(me.ClutchesWon > 0, Loc.F("Clutchs : {0} gagnés sur {1}.", me.ClutchesWon, me.ClutchesPlayed));

        var best = r.Rounds.MaxBy(x => (x.Kills.Count, x.Damage));
        if (best is { Kills.Count: >= 2 })
            Add(true, Loc.F("Meilleure manche : n° {0}, {1} kills et {2} dégâts.", best.Number, best.Kills.Count, best.Damage));
        if (r.Economy.FirstOrDefault(e => e.Name == Loc.T("Pistolet")) is { } pistol)
            Add(pistol.Won * 2 >= pistol.Count, Loc.F("Manches pistolet : {0}/{1} gagnées.", pistol.Won, pistol.Count));
        if (r.Economy.FirstOrDefault(e => e.Name == Loc.T("Éco")) is { Won: > 0 } eco)
            Add(true, Loc.F("{0} manches gagnées en éco.", eco.Won));
        if (r.Weapons.FirstOrDefault() is { } weapon)
            Add(true, Loc.F("Arme principale : {0} ({1} kills).", weapon.Name, weapon.Kills));
        var lostOpen = r.Rounds.Count(x => x.FirstDeath && !x.Won);
        if (lostOpen >= 3)
            Add(false, Loc.F("{0} manches perdues après ta mort en ouverture.", lostOpen));
        return list.OrderByDescending(i => i.Positive).ToList();
    }
}
