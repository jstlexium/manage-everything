using System.Collections.ObjectModel;
using System.Text.Json;
using AppBureau.Games;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.ViewModels;

/// <summary>Une tuile du résumé (« 2,45 » / « K/D »).</summary>
public sealed record StatTile(string Label, string Value);

/// <summary>Une partie de l'historique (lue dans un replay local).</summary>
public sealed class FortniteMatchItem(FortniteMatch m)
{
    public FortniteMatch Match => m;
    public string PlacementText => m.Placement > 0 ? "#" + m.Placement : "—";
    public string PlayersText => m.TotalPlayers > 0 ? Loc.F("sur {0}", m.TotalPlayers) : "";
    public string ResultText => m.Won ? Loc.T("VICTOIRE") : m.Placement is > 0 and <= 10 ? Loc.F("TOP {0}", m.Placement) : Loc.T("ÉLIMINÉ");
    public string Kills => m.Kills.ToString(Loc.Culture);
    public string Damage => GameFormat.Price(m.DamageDealt);
    public string DamageTaken => GameFormat.Price(m.DamageTaken);
    public string Accuracy => (m.Accuracy * 100).ToString("0", Loc.Culture) + " %";
    public string Structures => GameFormat.Price(m.DamageToStructures);
    public string Materials => GameFormat.Price(m.MaterialsUsed);
    public string Distance => m.DistanceKm.ToString("0.0", Loc.Culture) + " km";
    public string Duration => Loc.F("{0} min", (int)Math.Round(m.Duration.TotalMinutes));
    public string When => m.Date == DateTimeOffset.MinValue ? "" : FortniteTrackerViewModel.Ago(m.Date);
    public string DateTooltip => m.Date.ToLocalTime().ToString("f", Loc.Culture);

    private Color ResultColor => m.Won ? Color.FromArgb(255, 0xF5, 0xC5, 0x18)
        : m.Placement is > 0 and <= 10 ? Color.FromArgb(255, 0x3F, 0xC1, 0x7A)
        : Color.FromArgb(255, 0x6B, 0x6B, 0x7A);

    public Brush ResultBrush => new SolidColorBrush(ResultColor);
    public Brush ResultTint => new SolidColorBrush(ResultColor with { A = 0x1F });

    public override string ToString() => $"{ResultText}, {m.Kills} kills, {When}";
}

/// <summary>Un jour de l'historique : date, nombre de parties, top 1 // top 10, puis les totaux du jour.</summary>
public sealed class FortniteDayGroup(DateTime day, IReadOnlyList<FortniteMatch> matches)
{
    public List<FortniteMatchItem> Matches { get; } = matches.Select(m => new FortniteMatchItem(m)).ToList();

    public string DayText { get; } = (DateTime.Now.Date - day).Days switch
    {
        0 => Loc.T("Aujourd'hui"),
        1 => Loc.T("Hier"),
        _ => day.ToString(Loc.IsEnglish ? "MMM d" : "d MMM", Loc.Culture),
    };

    public string CountText { get; } = matches.Count.ToString(Loc.Culture);
    public string WinsText { get; } = Loc.F("{0} TOP 1", matches.Count(m => m.Won));
    public string Top10Text { get; } = Loc.F("{0} TOP 10", matches.Count(m => m.Placement is > 0 and <= 10));
    public string Kills { get; } = matches.Sum(m => m.Kills).ToString(Loc.Culture);
    public string Damage { get; } = GameFormat.Price(matches.Sum(m => m.DamageDealt));
    public string Accuracy { get; } = (matches.Average(m => m.Accuracy) * 100).ToString("0", Loc.Culture) + " %";
    public override string ToString() => $"{DayText} {CountText} {WinsText}";
}

/// <summary>Une ligne du tableau des stats (un mode de jeu).</summary>
public sealed class FortniteModeItem(EpicModeStats s)
{
    public EpicModeStats Stats => s;
    public string Mode => Loc.T(s.Mode);
    public string Matches => GameFormat.Price(s.Matches);
    public string Wins => GameFormat.Price(s.Wins);
    public string WinRate => s.WinRate.ToString("0.0", Loc.Culture) + " %";
    public string Kills => GameFormat.Price(s.Kills);
    public string Kd => s.Kd.ToString("0.00", Loc.Culture);
    public string KillsPerMatch => (s.Matches > 0 ? (double)s.Kills / s.Matches : 0).ToString("0.0", Loc.Culture);
    public string Hours => Loc.F("{0} h", GameFormat.Price(s.Minutes / 60));
    public string LastPlayed => s.LastPlayed is { } d ? FortniteTrackerViewModel.Ago(d) : "";
    public override string ToString() => Mode;
}

/// <summary>Rang classé d'une file.</summary>
public sealed class FortniteRankItem(EpicRank r)
{
    private static readonly string[] Tiers = ["Bronze", "Argent", "Or", "Platine", "Diamant"];

    public string Queue => QueueName(r.RankingType.ToLowerInvariant());

    // Les files ont des noms de code chez Epic (« blastberry » = Reload) ; un nom inconnu est juste mis au propre.
    private static string QueueName(string type)
    {
        var zeroBuild = type.Contains("zb") || type.Contains("nobuild");
        if (type.Contains("blastberry") || type.Contains("blast") || type.Contains("reload"))
            return Loc.T(zeroBuild ? "Reload zéro construction classé" : "Reload classé");
        if (type.Contains("squareclub")) // nom de code du classé Arène Boxfights
            return Loc.T("Boxfights classé (Arène 1v1 / 2v2)");
        if (type.Contains("figment"))
            return Loc.T(zeroBuild ? "OG zéro construction classé" : "OG classé");
        if (type.StartsWith("ranked-zb") || type.StartsWith("ranked_zb"))
            return Loc.T("Zéro construction classé");
        if (type.StartsWith("ranked-br") || type.StartsWith("ranked_br"))
            return Loc.T("Battle Royale classé");
        var words = type.Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w != "ranked")
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        return Loc.F("{0} classé", string.Join(' ', words));
    }

    public static string Name(int division) => division switch
    {
        < 0 => Loc.T("Non classé"),
        < 15 => Loc.T(Tiers[division / 3]) + " " + (division % 3 + 1),
        15 => Loc.T("Élite"),
        16 => Loc.T("Champion"),
        _ => Loc.T("Unreal"),
    };

    // Icônes officielles des divisions (wiki Fortnite sur Fandom), dans l'ordre : Bronze I … Diamant III, Élite, Champion, Unreal.
    private static readonly string[] IconPaths =
    [
        "4/44/Bronze_I", "9/92/Bronze_II", "7/74/Bronze_III", "c/c3/Silver_I", "1/1d/Silver_II", "0/0a/Silver_III",
        "3/37/Gold_I", "f/fb/Gold_II", "c/cf/Gold_III", "2/2a/Platinum_I", "3/3e/Platinum_II", "3/30/Platinum_III",
        "9/98/Diamond_I", "d/db/Diamond_II", "e/e1/Diamond_III", "2/2e/Elite", "2/2a/Champion", "6/6c/Unreal",
    ];

    public static ImageSource? Icon(int division, int size) => division < 0 ? null : GameFormat.Image(
        $"https://static.wikia.nocookie.net/fortnite/images/{IconPaths[Math.Min(division, 17)]}_-_Icon_-_Fortnite.png/revision/latest/scale-to-width-down/128", size);

    public ImageSource? RankIcon => Icon(r.Division, 40);
    public string Rank => Name(r.Division);
    public string Best => Loc.F("Meilleur : {0}", Name(r.HighestDivision));
    public double Progress => Math.Clamp(r.Progress, 0, 1) * 100;
    public string ProgressText => r.Division >= 17 && r.Position is { } pos
        ? Loc.F("#{0} Unreal", GameFormat.Price(pos))
        : Loc.F("{0} % vers le rang suivant", (int)Math.Round(Progress));

    public Brush Color => new SolidColorBrush(r.Division switch
    {
        < 3 => Windows.UI.Color.FromArgb(255, 0xB0, 0x7A, 0x4F),
        < 6 => Windows.UI.Color.FromArgb(255, 0xA8, 0xB4, 0xC0),
        < 9 => Windows.UI.Color.FromArgb(255, 0xE8, 0xB9, 0x3A),
        < 12 => Windows.UI.Color.FromArgb(255, 0x4F, 0xC3, 0xC9),
        < 15 => Windows.UI.Color.FromArgb(255, 0x4F, 0x8C, 0xF0),
        15 => Windows.UI.Color.FromArgb(255, 0xC9, 0xC9, 0xD6),
        16 => Windows.UI.Color.FromArgb(255, 0xF0, 0x7A, 0x3A),
        _ => Windows.UI.Color.FromArgb(255, 0xB3, 0x6B, 0xF0),
    });

    public override string ToString() => $"{Queue} : {Rank}";
}

/// <summary>
/// Onglet « Tracker » de Fortnite : dernières parties (replays de ce PC), et, avec le compte Epic connecté,
/// stats depuis toujours par mode et rangs classés (le sien ou ceux d'un autre pseudo).
/// </summary>
public sealed class FortniteTrackerViewModel : ObservableObject, IDisposable
{
    private const string MatchesFile = "fortnite-matches.json";
    private const int MaxMatches = 200;

    private readonly DispatcherQueueTimer _timer;
    private readonly List<FortniteMatch> _matches = [];
    private List<string> _shownFiles = [];
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _isLoading;
    private bool _isConnected = EpicAccountService.IsConnected;
    private string _accountName = EpicAccountService.SavedName ?? "";
    private string _player = "";
    private string _shownPlayer = "";
    private string _message = "";

    public FortniteTrackerViewModel()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(20);
        _timer.Tick += (_, _) => ScanReplays();
        LoadMatchCache();
    }

    public ObservableCollection<FortniteDayGroup> Days { get; } = [];
    public ObservableCollection<FortniteModeItem> Modes { get; } = [];
    public ObservableCollection<FortniteRankItem> Ranks { get; } = [];

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
                OnPropertyChanged(nameof(NeedsConnection));
        }
    }

    public bool NeedsConnection => !_isConnected;

    public string AccountName
    {
        get => _accountName;
        private set
        {
            if (SetProperty(ref _accountName, value))
                OnPropertyChanged(nameof(HeroName));
        }
    }

    /// <summary>Pseudo d'un autre joueur à chercher (vide = moi).</summary>
    public string Player
    {
        get => _player;
        set => SetProperty(ref _player, value);
    }

    /// <summary>Joueur dont les stats Epic sont affichées.</summary>
    public string ShownPlayer
    {
        get => _shownPlayer;
        private set
        {
            if (SetProperty(ref _shownPlayer, value))
                OnPropertyChanged(nameof(HeroName));
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => _message.Length > 0;
    public bool HasModes => Modes.Count > 0;
    public bool HasRanks => Ranks.Count > 0;
    public bool HasMatches => _matches.Count > 0;
    public bool NoMatches => _matches.Count == 0;

    // ---- Profil (bandeau, comme la carrière Valorant) : meilleur rang actuel et pic, toutes files confondues ----
    private EpicRank? _best;
    private EpicRank? _peak;
    public string HeroName => _shownPlayer.Length > 0 ? _shownPlayer : _accountName.Length > 0 ? _accountName : Loc.T("Tracker Fortnite");
    public string RankName => _best is { } r ? FortniteRankItem.Name(r.Division) : Loc.T("Non classé");
    public string RankQueue => _best is { } r ? new FortniteRankItem(r).Queue : Loc.T("Aucune partie classée");
    public string RankDetail => _best is { } r ? new FortniteRankItem(r).ProgressText : "";
    public double RankProgress => _best is { } r ? Math.Clamp(r.Progress, 0, 1) * 100 : 0;
    public Brush RankBrush => _best is { } r ? new FortniteRankItem(r).Color : new SolidColorBrush(Color.FromArgb(255, 0x9A, 0x9A, 0xA8));
    public ImageSource? RankIcon => FortniteRankItem.Icon(_best?.Division ?? -1, 84);
    public bool HasPeak => _peak is not null;
    public string PeakName => _peak is { } r ? FortniteRankItem.Name(r.HighestDivision) : "";
    public string PeakQueue => _peak is { } r ? new FortniteRankItem(r).Queue : "";
    public Brush? PeakBrush => _peak is { } r ? new FortniteRankItem(r with { Division = r.HighestDivision }).Color : null;
    public ImageSource? PeakIcon => FortniteRankItem.Icon(_peak?.HighestDivision ?? -1, 46);

    // ---- Statistiques depuis toujours (tous modes additionnés) ----
    private int Sum(Func<EpicModeStats, int> f) => Modes.Sum(m => f(m.Stats));
    public string TotalMatches => GameFormat.Price(Sum(s => s.Matches));
    public string TotalHours => Loc.F("{0} h de jeu", GameFormat.Price(Sum(s => s.Minutes) / 60));
    public double TotalWinRate => Sum(s => s.Matches) is > 0 and var n ? 100.0 * Sum(s => s.Wins) / n : 0;
    public string TotalWinRateText => TotalWinRate.ToString("0.0", Loc.Culture) + " %";
    public string TotalWins => GameFormat.Price(Sum(s => s.Wins));
    public string TotalKd => (Sum(s => s.Matches - s.Wins) is > 0 and var d ? (double)Sum(s => s.Kills) / d : Sum(s => s.Kills)).ToString("0.00", Loc.Culture);
    public string TotalKills => GameFormat.Price(Sum(s => s.Kills));
    public string TotalKillsPerMatch => (Sum(s => s.Matches) is > 0 and var n ? (double)Sum(s => s.Kills) / n : 0).ToString("0.0", Loc.Culture);
    public string TotalTop10 => GameFormat.Price(Sum(s => s.Top10));

    // ---- Résumé des dernières parties (20 au plus) ----
    public ObservableCollection<StatTile> Tiles { get; } = [];
    public string RecentTitle => Loc.Plural(Math.Min(20, _matches.Count), "Moyennes sur ta dernière partie", "Moyennes et totaux sur tes {0} dernières parties");

    private void UpdateTiles()
    {
        var recent = _matches.Take(20).ToList();
        Tiles.Clear();
        if (recent.Count == 0)
            return;
        var deaths = recent.Count(m => !m.Won);
        var kills = recent.Sum(m => m.Kills);
        var placed = recent.Where(m => m.Placement > 0).ToList();
        Tiles.Add(new("K/D", (deaths > 0 ? (double)kills / deaths : kills).ToString("0.00", Loc.Culture)));
        Tiles.Add(new(Loc.T("ÉLIM./PARTIE"), recent.Average(m => m.Kills).ToString("0.0", Loc.Culture)));
        Tiles.Add(new("TOP 1", recent.Count(m => m.Won).ToString(Loc.Culture)));
        Tiles.Add(new("TOP 10", recent.Count(m => m.Placement is > 0 and <= 10).ToString(Loc.Culture)));
        Tiles.Add(new(Loc.T("CLASSEMENT MOY."), placed.Count > 0 ? "#" + placed.Average(m => m.Placement).ToString("0.0", Loc.Culture) : "—"));
        Tiles.Add(new(Loc.T("DÉGÂTS/PARTIE"), GameFormat.Price((int)recent.Average(m => m.DamageDealt))));
        Tiles.Add(new(Loc.T("PRÉCISION"), (recent.Average(m => m.Accuracy) * 100).ToString("0", Loc.Culture) + " %"));
        Tiles.Add(new(Loc.T("RECORD D'ÉLIM."), recent.Max(m => m.Kills).ToString(Loc.Culture)));
    }

    public string ReplayHint => Loc.T("Les parties viennent des replays que Fortnite enregistre sur ce PC (Réglages › Jeu › Replays : « Enregistrer les replays » activé). Fortnite n'en garde que quelques-uns : l'app garde le résumé de chaque partie lue.");

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        ScanReplays();
        _timer.Start();
        if (_isConnected)
            _ = LoadEpicAsync(null);
    }

    public void Refresh()
    {
        ScanReplays();
        if (_isConnected)
            _ = LoadEpicAsync(_shownPlayer.Length > 0 && _shownPlayer != _accountName ? _shownPlayer : null);
    }

    /// <summary>Connexion terminée (code reçu de la page d'Epic).</summary>
    public async Task ConnectAsync(string code)
    {
        IsLoading = true;
        Message = "";
        try
        {
            var session = await EpicAccountService.ConnectAsync(code, CancellationToken.None);
            AccountName = session.DisplayName;
            IsConnected = true;
            EpicConnectionChanged?.Invoke();
            await LoadEpicAsync(null);
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async void Disconnect()
    {
        _cts?.Cancel();
        await EpicAccountService.DisconnectAsync();
        IsConnected = false;
        AccountName = "";
        ShownPlayer = "";
        Modes.Clear();
        Ranks.Clear();
        _best = _peak = null;
        Message = "";
        RaiseEpic();
        EpicConnectionChanged?.Invoke();
    }

    /// <summary>Le compte Epic a été connecté ou déconnecté (la boutique affiche ou cache les V-Bucks).</summary>
    public static event Action? EpicConnectionChanged;

    public void Search() => _ = LoadEpicAsync(string.IsNullOrWhiteSpace(_player) ? null : _player);

    public void ShowMe()
    {
        Player = "";
        _ = LoadEpicAsync(null);
    }

    private async Task LoadEpicAsync(string? player)
    {
        if (!EpicAccountService.IsConnected)
            return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Message = "";
        try
        {
            var session = await EpicAccountService.SessionAsync(cts.Token);
            AccountName = session.DisplayName;
            var (id, name) = player is null ? (session.AccountId, session.DisplayName) : await EpicAccountService.FindAccountAsync(player, cts.Token);

            var statsTask = EpicAccountService.GetStatsAsync(id, null, cts.Token);
            var ranksTask = SafeRanksAsync(id, cts.Token);
            var stats = await statsTask;
            var ranks = await ranksTask;
            if (cts.IsCancellationRequested)
                return;

            ShownPlayer = name;
            Modes.Clear();
            foreach (var m in stats)
                Modes.Add(new FortniteModeItem(m));
            Ranks.Clear();
            foreach (var r in ranks)
                Ranks.Add(new FortniteRankItem(r));
            _best = ranks.Where(r => r.Division >= 0).MaxBy(r => (r.Division, r.Progress));
            _peak = ranks.Where(r => r.HighestDivision >= 0).MaxBy(r => r.HighestDivision);
            if (stats.Count == 0)
                Message = Loc.F("Aucune stat Battle Royale pour {0} (stats privées ou aucune partie).", name);
            RaiseEpic();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                Message = ex.Message;
            if (!EpicAccountService.IsConnected)
            {
                IsConnected = false;
                EpicConnectionChanged?.Invoke();
            }
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
        }
    }

    // Le rang vient d'un autre service : s'il échoue, les stats restent affichées.
    private static async Task<IReadOnlyList<EpicRank>> SafeRanksAsync(string id, CancellationToken ct)
    {
        try
        {
            return await EpicAccountService.GetRanksAsync(id, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return [];
        }
    }

    private void RaiseEpic()
    {
        foreach (var name in new[] { nameof(HasModes), nameof(HasRanks), nameof(HeroName), nameof(RankName), nameof(RankQueue),
                     nameof(RankDetail), nameof(RankProgress), nameof(RankBrush), nameof(RankIcon), nameof(PeakIcon), nameof(HasPeak), nameof(PeakName), nameof(PeakQueue),
                     nameof(PeakBrush), nameof(TotalMatches), nameof(TotalHours), nameof(TotalWinRate), nameof(TotalWinRateText),
                     nameof(TotalWins), nameof(TotalKd), nameof(TotalKills), nameof(TotalKillsPerMatch), nameof(TotalTop10) })
            OnPropertyChanged(name);
    }

    // ======================= Replays =======================

    private void LoadMatchCache()
    {
        try
        {
            if (GameHttp.ReadCache(MatchesFile) is { } json && JsonSerializer.Deserialize<List<FortniteMatch>>(json) is { } list)
                _matches.AddRange(list);
        }
        catch (JsonException)
        {
        }
    }

    /// <summary>Lit les nouveaux replays (fin de partie) ; les anciens restent dans le cache.</summary>
    private async void ScanReplays()
    {
        var known = _matches.Select(m => m.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = FortniteReplays.Files()
            .Where(f => !known.Contains(f.Name) && DateTime.Now - f.LastWriteTime > TimeSpan.FromSeconds(15))
            .Select(f => f.FullName)
            .ToList();
        if (fresh.Count > 0)
        {
            var read = await Task.Run(() => fresh.Select(FortniteReplays.Read).OfType<FortniteMatch>().ToList());
            if (read.Count > 0)
            {
                _matches.AddRange(read);
                _matches.Sort((a, b) => b.Date.CompareTo(a.Date));
                if (_matches.Count > MaxMatches)
                    _matches.RemoveRange(MaxMatches, _matches.Count - MaxMatches);
                GameHttp.WriteCache(MatchesFile, JsonSerializer.Serialize(_matches));
            }
        }

        if (_shownFiles.SequenceEqual(_matches.Select(m => m.File)))
            return;
        _shownFiles = _matches.Select(m => m.File).ToList();
        Days.Clear();
        foreach (var day in _matches.GroupBy(m => m.Date.ToLocalTime().Date))
            Days.Add(new FortniteDayGroup(day.Key, day.ToList()));
        UpdateTiles();
        foreach (var name in new[] { nameof(HasMatches), nameof(NoMatches), nameof(RecentTitle) })
            OnPropertyChanged(name);
    }

    public static string Ago(DateTimeOffset date)
    {
        var span = DateTimeOffset.Now - date;
        if (span.TotalMinutes < 1)
            return Loc.T("à l'instant");
        if (span.TotalHours < 1)
            return Loc.F("il y a {0} min", (int)span.TotalMinutes);
        if (span.TotalDays < 1)
            return Loc.F("il y a {0} h", (int)span.TotalHours);
        if (span.TotalDays < 2)
            return Loc.F("hier à {0}", date.ToLocalTime().ToString("t", Loc.Culture));
        var local = date.ToLocalTime();
        return local.ToString(Loc.IsEnglish ? "ddd, MMM d" : "ddd d MMM", Loc.Culture) + " · " + local.ToString("t", Loc.Culture);
    }

    public void Dispose()
    {
        _timer.Stop();
        _cts?.Cancel();
    }
}
