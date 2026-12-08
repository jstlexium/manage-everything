using System.Collections.ObjectModel;
using AppBureau.Games;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.ViewModels;

/// <summary>Couleurs et textes communs de l'onglet Carrière.</summary>
internal static class CareerFormat
{
    public static readonly SolidColorBrush Win = new(Color.FromArgb(255, 0x3D, 0xD6, 0x8C));
    public static readonly SolidColorBrush Loss = new(Color.FromArgb(255, 0xFF, 0x46, 0x55));
    public static readonly SolidColorBrush Draw = new(Color.FromArgb(255, 0x9A, 0x9A, 0xA8));

    public static string Ratio(double value) => value.ToString("0.00", Loc.Culture);
    public static string Percent(double value) => Loc.F("{0} %", Math.Round(value).ToString("0", Loc.Culture));
    public static string Whole(double value) => Math.Round(value).ToString("0", Loc.Culture);

    public static Brush TierBrush(string? color) =>
        new SolidColorBrush(GameFormat.Hex(color) ?? Color.FromArgb(255, 0x8B, 0x7C, 0xF6));

    /// <summary>« il y a 25 min », « il y a 3 h », « hier », « il y a 4 j », puis la date.</summary>
    public static string Ago(DateTimeOffset at)
    {
        var age = DateTimeOffset.UtcNow - at;
        if (age.TotalMinutes < 60)
            return Loc.F("il y a {0} min", Math.Max(1, (int)age.TotalMinutes));
        if (age.TotalHours < 24)
            return Loc.F("il y a {0} h", (int)age.TotalHours);
        var days = (DateTime.Now.Date - at.ToLocalTime().Date).Days;
        if (days <= 1)
            return Loc.T("hier");
        if (days < 7)
            return Loc.F("il y a {0} j", days);
        return at.ToLocalTime().ToString(Loc.IsEnglish ? "MMM d" : "d MMM", Loc.Culture);
    }
}

/// <summary>Colonnes de l'historique selon la largeur disponible (partagé par toutes les lignes).</summary>
public sealed class CareerRowLayout : ObservableObject
{
    private bool _showShots = true;

    /// <summary>Colonnes ADR et HS.</summary>
    public bool ShowShots
    {
        get => _showShots;
        set => SetProperty(ref _showShots, value);
    }
}

/// <summary>Les parties d'un même jour, avec le bilan du jour en en-tête (façon tracker).</summary>
public sealed class CareerDayGroup(DateTime day, IReadOnlyList<ValorantMatch> matches, CareerRowLayout layout)
{
    // Moyennes par manche : sans le deathmatch (pas de manches).
    private readonly List<ValorantMatch> _rounds = matches.Where(m => !m.IsDeathmatch).ToList();

    public CareerRowLayout Layout { get; } = layout;
    public List<ValorantMatchItem> Matches { get; } = matches.Select(m => new ValorantMatchItem(m, layout)).ToList();
    public override string ToString() => $"{DayText} {WinsText} {LossesText}";

    public string DayText { get; } = (DateTime.Now.Date - day).Days switch
    {
        0 => Loc.T("Aujourd'hui"),
        1 => Loc.T("Hier"),
        _ => day.ToString(Loc.IsEnglish ? "MMM d" : "d MMM", Loc.Culture),
    };

    public string CountText { get; } = matches.Count.ToString(Loc.Culture);
    public string WinsText { get; } = Loc.F("{0} V", matches.Count(m => m.Result > 0));
    public string LossesText { get; } = Loc.F("{0} D", matches.Count(m => m.Result < 0));
    public string KdText { get; } = CareerFormat.Ratio(CareerStats.Kd(matches));
    public Brush KdBrush { get; } = CareerStats.Kd(matches) >= 1 ? CareerFormat.Win : CareerFormat.Loss;
    public string KdaText { get; } = $"{matches.Sum(m => m.Kills)} / {matches.Sum(m => m.Deaths)} / {matches.Sum(m => m.Assists)}";
    public string AcsText => _rounds.Count > 0 ? CareerFormat.Whole(CareerStats.Acs(_rounds)) : "—";
    public string AdrText => _rounds.Any(m => m.Damage > 0) ? CareerFormat.Whole(CareerStats.Adr(_rounds)) : "—";
    public string HsText => matches.Any(m => m.Headshots + m.Bodyshots + m.Legshots > 0) ? CareerFormat.Percent(CareerStats.Hs(matches)) : "—";
}

/// <summary>Une ligne de l'historique des parties.</summary>
public sealed class ValorantMatchItem(ValorantMatch match, CareerRowLayout layout)
{
    private ImageSource? _agent;
    private ImageSource? _map;

    public ValorantMatch Match { get; } = match;
    public CareerRowLayout Layout { get; } = layout;
    public override string ToString() => $"{Match.MapName} {ResultText} {ScoreText}";

    public ImageSource? AgentIcon => _agent ??= GameFormat.Image(Match.AgentIcon, 48);
    public ImageSource? MapImage => _map ??= GameFormat.Image(Match.MapImage, 480);
    public string AgentName => Match.AgentName;
    public string MapName => Match.MapName;
    public string Subtitle => $"{CareerFormat.Ago(Match.Start)} // {Match.QueueName}";
    public string DateTooltip => Match.Start.ToLocalTime().ToString("f", Loc.Culture)
                                 + (Match.DurationSeconds > 0 ? $" · {Match.DurationSeconds / 60} min" : "");

    public string ResultText => Match.IsDeathmatch
        ? (Match.Result > 0 ? Loc.T("Victoire") : Loc.F("{0}e", Match.Placement))
        : Match.Result switch { > 0 => Loc.T("Victoire"), 0 => Loc.T("Égalité"), _ => Loc.T("Défaite") };

    // Deathmatch : pas de manches, on montre « Victoire » ou la place.
    public string ScoreText => Match.IsDeathmatch ? ResultText : $"{Match.TeamRounds} : {Match.EnemyRounds}";

    public Brush ResultBrush => Match.Result switch { > 0 => CareerFormat.Win, 0 => CareerFormat.Draw, _ => CareerFormat.Loss };

    /// <summary>Fond de la ligne teinté de la couleur du résultat.</summary>
    public Brush ResultTint => new SolidColorBrush(((SolidColorBrush)ResultBrush).Color with { A = 0x1F });

    public string KdaText => $"{Match.Kills} / {Match.Deaths} / {Match.Assists}";
    public string KdText => CareerFormat.Ratio(Match.Kills / (double)Math.Max(1, Match.Deaths));
    public Brush KdBrush => Match.Kills >= Match.Deaths ? CareerFormat.Win : CareerFormat.Loss;
    // Le deathmatch n'a pas de manches : ni ACS ni ADR (le score y est un total, pas une moyenne).
    public string AcsText => Match.Rounds > 0 && !Match.IsDeathmatch ? CareerFormat.Whole(Match.Score / (double)Match.Rounds) : "—";
    public string AdrText => Match.Rounds > 0 && Match.Damage > 0 && !Match.IsDeathmatch ? CareerFormat.Whole(Match.Damage / (double)Match.Rounds) : "—";

    public string HsText
    {
        get
        {
            var shots = Match.Headshots + Match.Bodyshots + Match.Legshots;
            return shots > 0 ? CareerFormat.Percent(100.0 * Match.Headshots / shots) : "—";
        }
    }

    public bool HasRr => Match.RrChange is not null;
    public string RrText => Match.RrChange is { } rr ? (rr > 0 ? $"+{rr}" : rr.ToString(Loc.Culture)) + " RR" : "";
    public Brush RrBrush => Match.RrChange switch { > 0 => CareerFormat.Win, < 0 => CareerFormat.Loss, _ => CareerFormat.Draw };

    /// <summary>« MVP » (meilleur score de la partie), « MVP équipe », sinon la place au tableau.</summary>
    public string BadgeText => Match.IsDeathmatch ? ""
        : Match.Placement == 1 ? "MVP"
        : Match.IsTeamMvp ? Loc.T("MVP équipe")
        : Loc.F("{0}e", Match.Placement);

    public bool HasBadge => BadgeText.Length > 0;
    public Brush BadgeBrush => Match.Placement == 1 ? new SolidColorBrush(Color.FromArgb(255, 0xF5, 0xD5, 0x47))
        : Match.IsTeamMvp ? new SolidColorBrush(Color.FromArgb(255, 0xC9, 0xBF, 0xFF))
        : CareerFormat.Draw;
}

/// <summary>Un agent joué (parties, % de victoires, K/D, ACS).</summary>
public sealed class CareerAgentItem(string name, string? icon, IReadOnlyList<ValorantMatch> matches, int maxGames)
{
    private ImageSource? _icon;

    public string Name { get; } = name;
    public override string ToString() => Name;
    public ImageSource? Icon => _icon ??= GameFormat.Image(icon, 48);
    public string GamesText { get; } = Loc.Plural(matches.Count, "{0} partie", "{0} parties");
    public string WinRateText { get; } = CareerFormat.Percent(CareerStats.WinRate(matches));
    public Brush WinRateBrush { get; } = CareerStats.WinRate(matches) >= 50 ? CareerFormat.Win : CareerFormat.Loss;
    public string KdText { get; } = Loc.F("K/D {0}", CareerFormat.Ratio(CareerStats.Kd(matches)));
    public string AcsText { get; } = Loc.F("ACS {0}", CareerFormat.Whole(CareerStats.Acs(matches)));
    public double Share { get; } = maxGames > 0 ? 100.0 * matches.Count / maxGames : 0;
}

/// <summary>Une carte jouée (parties, victoires / défaites).</summary>
public sealed class CareerMapItem(string name, string? image, IReadOnlyList<ValorantMatch> matches)
{
    private ImageSource? _image;

    public string Name { get; } = name;
    public override string ToString() => Name;
    public ImageSource? Image => _image ??= GameFormat.Image(image, 360);
    public string RecordText { get; } = Loc.F("{0} V · {1} D", matches.Count(m => m.Result > 0), matches.Count(m => m.Result < 0));
    public string WinRateText { get; } = CareerFormat.Percent(CareerStats.WinRate(matches));
    public Brush WinRateBrush { get; } = CareerStats.WinRate(matches) >= 50 ? CareerFormat.Win : CareerFormat.Loss;
    public double WinRate { get; } = CareerStats.WinRate(matches);
}

/// <summary>Le rang d'un acte passé.</summary>
public sealed class CareerActItem(ValorantActRank act)
{
    private ImageSource? _icon;

    public string Name => act.Name;
    // Année de début de l'acte, discrète après le nom (« V26 · Acte VI » ne dit pas l'année).
    public string YearText => act.Start == default ? "" : " · " + act.Start.Year;
    public override string ToString() => $"{Name} {TierName}";
    public string TierName => act.TierName;
    public ImageSource? Icon => _icon ??= GameFormat.Image(act.TierIcon, 64);
    public Brush Accent => CareerFormat.TierBrush(act.TierColor);
    public string RecordText => act.Games > 0
        ? Loc.F("{0} V · {1}", act.Wins, Loc.Plural(act.Games, "{0} partie", "{0} parties"))
        : "";
}

/// <summary>Maîtrise d'un agent (top 3).</summary>
public sealed class CareerMasteryItem(ValorantMastery mastery)
{
    private static readonly Brush PipOff = new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x90)); // visible en thème clair et sombre
    private static readonly Brush PipOn = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0xFF, 0xFF));
    private static readonly Brush RowOn = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x46, 0x55));
    private ImageSource? _icon, _portrait, _background;

    public string Name => mastery.AgentName;
    public string NameUpper => mastery.AgentName.ToUpper(Loc.Culture);
    public override string ToString() => $"{Name} {LevelText}";
    public ImageSource? Icon => _icon ??= GameFormat.Image(mastery.AgentIcon, 64);
    public ImageSource? Portrait => _portrait ??= GameFormat.Image(mastery.Portrait, 480);
    public ImageSource? Background => _background ??= GameFormat.Image(mastery.Background, 480);
    public string LevelText => Loc.F("Maîtrise {0}", mastery.Level);
    public string LevelNumber => mastery.Level.ToString(Loc.Culture);
    public string LevelBadge => mastery.Level.ToString("00", Loc.Culture);
    public string PointsText => mastery.Points > 0 ? Loc.F("{0} MP", mastery.Points.ToString("N0", Loc.Culture)) : "";

    /// <summary>Dégradé de l'agent (valorant-api), comme la carte de l'écran Maîtrise du jeu.</summary>
    public Brush CardBrush => new LinearGradientBrush
    {
        StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = GameFormat.Hex(mastery.Color1) ?? Color.FromArgb(255, 0x7C, 0x5C, 0xFF), Offset = 0 },
            new GradientStop { Color = GameFormat.Hex(mastery.Color2) ?? Color.FromArgb(255, 0x2A, 0x1D, 0x4F), Offset = 1 },
        },
    };

    // 10 segments : un par niveau (le seuil de MP du niveau suivant n'est pas donné par Riot).
    public IReadOnlyList<Brush> Pips => Enumerable.Range(0, 10).Select(i => i < mastery.Level ? PipOn : PipOff).ToList();
    public IReadOnlyList<Brush> RowPips => Enumerable.Range(0, 10).Select(i => i < mastery.Level ? RowOn : PipOff).ToList();
}

/// <summary>Un mode de jeu du filtre (« Tous les modes », « Compétition »…).</summary>
public sealed class CareerQueueFilter(string? id, string name)
{
    public string? Id { get; } = id;
    public string Name { get; } = name;
    public override string ToString() => Name;
}

internal static class CareerStats
{
    public static double WinRate(IReadOnlyCollection<ValorantMatch> m) =>
        m.Count == 0 ? 0 : 100.0 * m.Count(x => x.Result > 0) / m.Count;

    public static double Kd(IReadOnlyCollection<ValorantMatch> m) =>
        m.Sum(x => x.Kills) / (double)Math.Max(1, m.Sum(x => x.Deaths));

    public static double Acs(IReadOnlyCollection<ValorantMatch> m) =>
        m.Sum(x => x.Score) / (double)Math.Max(1, m.Sum(x => x.Rounds));

    public static double Adr(IReadOnlyCollection<ValorantMatch> m) =>
        m.Sum(x => x.Damage) / (double)Math.Max(1, m.Where(x => x.Damage > 0).Sum(x => x.Rounds));

    public static double Hs(IReadOnlyCollection<ValorantMatch> m)
    {
        var shots = m.Sum(x => x.Headshots + x.Bodyshots + x.Legshots);
        return shots == 0 ? 0 : 100.0 * m.Sum(x => x.Headshots) / shots;
    }
}

/// <summary>
/// Onglet Carrière de Valorant (façon tracker) : rang et RR, pic, actes passés, stats des dernières parties
/// (filtrables par mode), agents et cartes, historique détaillé. Lu via le Riot Client ; gardé par compte.
/// </summary>
public sealed class ValorantCareerViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private ValorantCareer? _career;
    private string? _puuid;
    private string? _livePuuid;
    private bool _started;
    private bool _isLoading;
    private bool _needsClient;
    private string _status = "";
    private string _message = "";
    private int _filterIndex;
    private ImageSource? _cardImage;
    private ImageSource? _tierIcon;
    private ImageSource? _peakIcon;

    public ObservableCollection<CareerDayGroup> Days { get; } = [];
    public CareerRowLayout RowLayout { get; } = new();
    public ObservableCollection<CareerAgentItem> Agents { get; } = [];
    public ObservableCollection<CareerMapItem> Maps { get; } = [];
    public ObservableCollection<CareerActItem> Acts { get; } = [];
    public ObservableCollection<CareerMasteryItem> Masteries { get; } = [];
    public ObservableCollection<CareerQueueFilter> Filters { get; } = [];

    /// <summary>0 = PC, 1 = console : même compte, historique et rangs séparés chez Riot. Gardé entre deux lancements.</summary>
    public int PlatformIndex
    {
        get => AppSettings.Current.ValorantConsole ? 1 : 0;
        set
        {
            if (value < 0 || (value == 1) == AppSettings.Current.ValorantConsole)
                return;
            AppSettings.Current.ValorantConsole = value == 1;
            AppSettings.Current.Save();
            OnPropertyChanged();
            _cts?.Cancel();
            IsLoading = false;
            CloseMatch(); // la partie ouverte est celle de l'autre plateforme
            Show(_puuid is null ? null : ValorantCareerService.Load(_puuid, ConsoleMode));
            Refresh();
        }
    }

    private static bool ConsoleMode => AppSettings.Current.ValorantConsole;

    /// <summary>0 = acte en cours, 1 = tous les actes (lifetime). Gardé entre deux lancements.</summary>
    public int PeriodIndex
    {
        get => AppSettings.Current.ValorantLifetime ? 1 : 0;
        set
        {
            if (value < 0 || (value == 1) == AppSettings.Current.ValorantLifetime)
                return;
            AppSettings.Current.ValorantLifetime = value == 1;
            AppSettings.Current.Save();
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    public List<string> Periods => [_career?.CurrentAct is { Length: > 0 } act ? Loc.F("Acte actuel · {0}", act) : Loc.T("Acte actuel"), Loc.T("Tous les actes")];

    private static bool Lifetime => AppSettings.Current.ValorantLifetime;

    /// <summary>Début de l'acte en cours ; carrières gardées avant <see cref="ValorantCareer.CurrentActStart"/> : date de l'acte dans la liste.</summary>
    private DateTimeOffset ActStart => _career?.CurrentActStart
                                       ?? _career?.Acts.FirstOrDefault(a => a.Name == _career.CurrentAct)?.Start
                                       ?? DateTimeOffset.MinValue;

    public bool HasCareer => _career is not null;
    public bool HasNoCareer => _career is null;
    public bool HasMatches => Days.Count > 0;
    public bool HasNoMatches => Days.Count == 0;
    public bool HasActs => Acts.Count > 0;
    public bool HasMasteries => Masteries.Count > 0;
    public CareerMasteryItem? TopMastery => Masteries.FirstOrDefault();
    public List<CareerMasteryItem> OtherMasteries => Masteries.Skip(1).ToList();

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(CanLoadMore));
        }
    }

    /// <summary>Étape en cours (« Parties 4/20… »).</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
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

    public bool NeedsClient
    {
        get => _needsClient;
        private set => SetProperty(ref _needsClient, value);
    }

    // ---- Profil et rang ----

    public string Player => string.IsNullOrEmpty(_career?.Player) ? Loc.T("Compte Riot") : _career!.Player;
    public string LevelText => _career?.AccountLevel > 0 ? Loc.F("Niveau {0}", _career.AccountLevel) : "";
    public string TitleText => _career?.Title ?? "";
    public bool HasTitle => !string.IsNullOrEmpty(_career?.Title);
    public ImageSource? CardImage => _cardImage;
    public ImageSource? TierIcon => _tierIcon;
    public ImageSource? PeakIcon => _peakIcon;
    public string TierName => _career?.TierName ?? "";
    public Brush TierBrush => CareerFormat.TierBrush(_career?.TierColor);
    public string ActText => _career?.CurrentAct ?? "";
    public bool IsRanked => _career?.Tier > 0;
    public string RrText => _career?.Tier > 0 ? Loc.F("{0} RR", _career.RankedRating) : "";
    public double RrValue => Math.Clamp(_career?.RankedRating ?? 0, 0, 100);
    public bool ShowRrBar => _career?.Tier is > 0 and < 24; // Immortel et Radiant : RR sans plafond

    public string RankDetail => _career switch
    {
        null => "",
        { LeaderboardRank: > 0 } c => Loc.F("#{0} au classement de la région", c.LeaderboardRank),
        { Tier: 0, PlacementsLeft: > 0 } c => Loc.Plural(c.PlacementsLeft, "Encore {0} partie de placement", "Encore {0} parties de placement"),
        { Tier: 0 } => Loc.T("Pas encore classé cet acte"),
        _ => "",
    };

    public bool HasPeak => _career?.PeakTier > 0;
    public string PeakName => _career?.PeakName ?? "";
    public Brush PeakBrush => CareerFormat.TierBrush(_career?.PeakColor);
    public string PeakAct => _career?.PeakAct ?? "";

    public string UpdatedText => _career is null ? ""
        : Loc.F("Mis à jour {0} · {1}", CareerFormat.Ago(_career.FetchedAt),
            Loc.Plural(_career.Matches.Count, "{0} partie lue", "{0} parties lues"));

    public bool CanLoadMore => !_isLoading && _career is not null && _career.Puuid == _livePuuid
                               && _career.Matches.Count < Math.Min(_career.TotalMatches, 100);

    // ---- Stats des parties filtrées ----

    private const string RankedFilter = "@ranked", UnratedFilter = "@unrated";
    private static bool IsRankedQueue(string queue) => queue.Contains("competitive", StringComparison.OrdinalIgnoreCase);

    public int FilterIndex
    {
        get => _filterIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _filterIndex, value))
                return;
            ApplyFilter();
        }
    }

    public string GamesText { get; private set; } = "—";
    public string RecordText { get; private set; } = "";
    public string WinRateText { get; private set; } = "—";
    public string KdText { get; private set; } = "—";
    public string AcsText { get; private set; } = "—";
    public string AdrText { get; private set; } = "—";
    public string HsText { get; private set; } = "—";
    public string KdaText { get; private set; } = "";
    public double WinRate { get; private set; }

    // ======================= Actions =======================

    /// <summary>Premier affichage de l'onglet : carrière gardée du compte affiché, puis lecture à jour.</summary>
    public void Start(string? puuid)
    {
        if (_started)
            return;
        _started = true;
        ShowAccount(puuid);
        Refresh();
    }

    /// <summary>Compte choisi dans la liste des comptes en haut de Valorant.</summary>
    public void ShowAccount(string? puuid)
    {
        if (puuid == _puuid && _career is not null)
            return;
        _puuid = puuid;
        Show(puuid is null ? null : ValorantCareerService.Load(puuid, ConsoleMode));
        if (_started && puuid is not null && puuid == _livePuuid && _career is null)
            Refresh();
    }

    private (string Puuid, string Player)? _target;

    /// <summary>Onglet Tracker : carrière d'un autre joueur (puuid trouvé par son Riot ID).</summary>
    public void Track(string puuid, string player)
    {
        _cts?.Cancel();
        IsLoading = false;
        CloseMatch(); // clic sur un nom dans une partie déjà ouverte dans le Tracker
        _target = (puuid, player);
        _started = true;
        _puuid = puuid;
        Message = "";
        Show(ValorantCareerService.Load(puuid, ConsoleMode));
        Refresh();
    }

    public void Refresh()
    {
        if (!_isLoading)
            _ = LoadAsync(more: false);
    }

    public void LoadMore()
    {
        if (CanLoadMore)
            _ = LoadAsync(more: true);
    }

    public void Cancel()
    {
        _cts?.Cancel();
        _selected?.Cancel();
    }

    // ---- Détail d'une partie ----

    private ValorantMatchViewModel? _selected;

    /// <summary>Partie ouverte depuis l'historique (null = liste affichée).</summary>
    public ValorantMatchViewModel? SelectedMatch
    {
        get => _selected;
        private set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelectedMatch));
                OnPropertyChanged(nameof(ShowCareer));
            }
        }
    }

    public bool HasSelectedMatch => _selected is not null;
    public bool ShowCareer => _career is not null && _selected is null;

    public void OpenMatch(ValorantMatchItem row)
    {
        if (_career is null)
            return;
        _selected?.Cancel();
        var match = new ValorantMatchViewModel(row, _career.Puuid, _career.Player);
        SelectedMatch = match;
        _ = match.LoadAsync();
    }

    public void CloseMatch()
    {
        _selected?.Cancel();
        SelectedMatch = null;
    }

    private async Task LoadAsync(bool more)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Status = Loc.T("Connexion au Riot Client…");
        var progress = new Progress<string>(s =>
        {
            if (!cts.IsCancellationRequested)
                Status = s;
        });
        try
        {
            ValorantCareer career;
            try
            {
                career = await ValorantCareerService.FetchAsync(Loc.IsEnglish ? "en-US" : "fr-FR", more, ConsoleMode, progress, cts.Token, _target);
                Message = "";
            }
            catch (ValorantRateLimitedException ex)
            {
                career = ex.Partial;
                Message = ex.Message;
            }
            if (cts.IsCancellationRequested)
                return;
            NeedsClient = false;
            _livePuuid = career.Puuid;
            // On affiche le compte connecté, sauf si l'utilisateur regarde un autre compte de la liste.
            if (_puuid is null || _puuid == career.Puuid)
            {
                _puuid = career.Puuid;
                Show(career);
            }
            else
            {
                if (_career is null)
                    Message = Loc.T("Pas encore de carrière enregistrée pour ce compte : choisis-le pour basculer le Riot Client dessus.");
                OnPropertyChanged(nameof(CanLoadMore));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValorantException ex)
        {
            NeedsClient = ex.Kind is ValorantError.NotRunning or ValorantError.NotLoggedIn;
            if (NeedsClient)
                _livePuuid = null;
            Message = _career is not null && NeedsClient
                ? Loc.T("Carrière enregistrée affichée. Ouvre le Riot Client pour l'actualiser.")
                : ex.Message;
            OnPropertyChanged(nameof(CanLoadMore));
        }
        catch (Exception ex)
        {
            Message = Loc.F("Carrière indisponible : {0}", ex.Message);
        }
        finally
        {
            if (_cts == cts)
            {
                IsLoading = false;
                Status = "";
            }
        }
    }

    // ======================= Affichage =======================

    private void Show(ValorantCareer? career)
    {
        // Autre compte : la partie ouverte n'est plus la sienne. Simple actualisation : on la garde ouverte.
        if (career?.Puuid != _career?.Puuid)
            CloseMatch();
        _career = career;
        _cardImage = GameFormat.Image(career?.CardWide, 900);
        _tierIcon = GameFormat.Image(career?.TierIcon, 128);
        _peakIcon = GameFormat.Image(career?.PeakIcon, 64);

        Acts.Clear();
        foreach (var act in career?.Acts ?? [])
            Acts.Add(new CareerActItem(act));
        Masteries.Clear();
        foreach (var mastery in career?.Masteries ?? [])
            Masteries.Add(new CareerMasteryItem(mastery));

        // Filtres : Classé (par défaut), Non classé (toutes les autres files : non classé, swiftplay, deathmatch…),
        // puis chaque mode présent dans l'historique (les plus joués d'abord), puis tous.
        var keep = _filterIndex >= 0 && _filterIndex < Filters.Count ? Filters[_filterIndex].Id : RankedFilter;
        Filters.Clear();
        Filters.Add(new CareerQueueFilter(RankedFilter, Loc.T("Classé")));
        Filters.Add(new CareerQueueFilter(UnratedFilter, Loc.T("Non classé (tous les autres modes)")));
        foreach (var queue in (career?.Matches ?? []).GroupBy(m => m.QueueId).OrderByDescending(g => g.Count()))
            Filters.Add(new CareerQueueFilter(queue.Key, queue.First().QueueName));
        Filters.Add(new CareerQueueFilter(null, Loc.T("Tous les modes")));
        var index = Math.Max(0, Filters.ToList().FindIndex(f => f.Id == keep));
        OnPropertyChanged(nameof(Periods));
        OnPropertyChanged(nameof(PeriodIndex));
        _filterIndex = -1;
        FilterIndex = index;
        OnPropertyChanged(nameof(FilterIndex));

        foreach (var name in new[]
                 {
                     nameof(HasCareer), nameof(HasNoCareer), nameof(ShowCareer), nameof(HasActs), nameof(HasMasteries), nameof(TopMastery), nameof(OtherMasteries), nameof(Player), nameof(LevelText), nameof(TitleText),
                     nameof(HasTitle), nameof(CardImage), nameof(TierIcon), nameof(PeakIcon), nameof(TierName), nameof(TierBrush),
                     nameof(ActText), nameof(IsRanked), nameof(RrText), nameof(RrValue), nameof(ShowRrBar), nameof(RankDetail),
                     nameof(HasPeak), nameof(PeakName), nameof(PeakBrush), nameof(PeakAct), nameof(UpdatedText), nameof(CanLoadMore),
                 })
            OnPropertyChanged(name);
    }

    private void ApplyFilter()
    {
        var queue = _filterIndex >= 0 && _filterIndex < Filters.Count ? Filters[_filterIndex].Id : null;
        var since = Lifetime ? DateTimeOffset.MinValue : ActStart;
        var matches = (_career?.Matches ?? []).Where(m => m.Start >= since && queue switch
        {
            null => true,
            RankedFilter => IsRankedQueue(m.QueueId),
            UnratedFilter => !IsRankedQueue(m.QueueId),
            _ => m.QueueId == queue,
        }).ToList();

        // Historique groupé par jour (les parties arrivent déjà de la plus récente à la plus ancienne).
        Days.Clear();
        foreach (var day in matches.GroupBy(m => m.Start.ToLocalTime().Date))
            Days.Add(new CareerDayGroup(day.Key, day.ToList(), RowLayout));

        // Le deathmatch fausse victoires et ACS : on ne le compte que s'il est filtré exprès.
        var counted = queue is null ? matches.Where(m => !m.IsDeathmatch).ToList() : matches;
        GamesText = counted.Count.ToString(Loc.Culture);
        RecordText = Loc.F("{0} V · {1} D", counted.Count(m => m.Result > 0), counted.Count(m => m.Result < 0));
        WinRate = CareerStats.WinRate(counted);
        WinRateText = counted.Count > 0 ? CareerFormat.Percent(WinRate) : "—";
        KdText = counted.Count > 0 ? CareerFormat.Ratio(CareerStats.Kd(counted)) : "—";
        // ACS / ADR : moyennes par manche, donc sans le deathmatch (pas de manches).
        var withRounds = counted.Where(m => !m.IsDeathmatch).ToList();
        AcsText = withRounds.Count > 0 ? CareerFormat.Whole(CareerStats.Acs(withRounds)) : "—";
        AdrText = withRounds.Any(m => m.Damage > 0) ? CareerFormat.Whole(CareerStats.Adr(withRounds)) : "—";
        HsText = counted.Any(m => m.Headshots + m.Bodyshots + m.Legshots > 0) ? CareerFormat.Percent(CareerStats.Hs(counted)) : "—";
        KdaText = counted.Count > 0
            ? Loc.F("{0} / {1} / {2} en moyenne",
                counted.Average(m => m.Kills).ToString("0.#", Loc.Culture),
                counted.Average(m => m.Deaths).ToString("0.#", Loc.Culture),
                counted.Average(m => m.Assists).ToString("0.#", Loc.Culture))
            : "";

        // Classé : parties et victoires comptées par Riot pour chaque acte (vrai lifetime, au-delà des 100 parties lues).
        // K/D, ACS, ADR, HS restent sur les parties lues : Riot ne donne pas le détail des parties plus anciennes.
        var rankedActs = (_career?.Acts ?? []).Where(a => Lifetime || a.Name == _career!.CurrentAct).ToList();
        var actGames = rankedActs.Sum(a => a.Games);
        if (queue == RankedFilter && actGames > counted.Count)
        {
            var actWins = rankedActs.Sum(a => a.Wins);
            GamesText = actGames.ToString(Loc.Culture);
            RecordText = Loc.F("{0} V · {1} D", actWins, actGames - actWins);
            WinRate = 100.0 * actWins / actGames;
            WinRateText = CareerFormat.Percent(WinRate);
            KdaText = (KdaText.Length > 0 ? KdaText + " · " : "") + Loc.Plural(counted.Count, "{0} partie lue", "{0} parties lues");
        }

        Agents.Clear();
        var byAgent = counted.GroupBy(m => m.AgentId).OrderByDescending(g => g.Count()).Take(6).ToList();
        var most = byAgent.Select(g => g.Count()).DefaultIfEmpty(0).Max();
        foreach (var g in byAgent)
            Agents.Add(new CareerAgentItem(g.First().AgentName, g.First().AgentIcon, g.ToList(), most));

        Maps.Clear();
        foreach (var g in counted.Where(m => !m.IsDeathmatch).GroupBy(m => m.MapName).OrderByDescending(g => g.Count()).Take(8))
            Maps.Add(new CareerMapItem(g.Key, g.First().MapImage, g.ToList()));

        foreach (var name in new[]
                 {
                     nameof(HasMatches), nameof(HasNoMatches), nameof(GamesText), nameof(RecordText), nameof(WinRate), nameof(WinRateText), nameof(KdText),
                     nameof(AcsText), nameof(AdrText), nameof(HsText), nameof(KdaText),
                 })
            OnPropertyChanged(name);
    }
}
