using AppBureau.Games;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.ViewModels;

/// <summary>Couleurs et textes du détail d'une partie.</summary>
internal static class MatchFormat
{
    public static readonly SolidColorBrush Attack = new(Color.FromArgb(255, 0xFF, 0x8F, 0x4D));
    public static readonly SolidColorBrush Defense = new(Color.FromArgb(255, 0x4D, 0xB8, 0xFF));
    public static readonly SolidColorBrush Gold = new(Color.FromArgb(255, 0xF5, 0xD5, 0x47));
    public static readonly SolidColorBrush Clear = new(Color.FromArgb(0, 0, 0, 0));
    public static readonly SolidColorBrush MeRow = new(Color.FromArgb(0x33, 0xF5, 0xD5, 0x47));

    public static string Note(double v) => v.ToString("0.0", Loc.Culture);

    /// <summary>Vert à partir de 7,5, or de 5 à 7,5, rouge en dessous.</summary>
    public static Brush NoteBrush(double v) => v >= 7.5 ? CareerFormat.Win : v >= 5 ? Gold : CareerFormat.Loss;

    public static string NoteLabel(double v) => v switch
    {
        >= 8.5 => Loc.T("Exceptionnel"),
        >= 7 => Loc.T("Très bon"),
        >= 5.5 => Loc.T("Bon"),
        >= 4 => Loc.T("Moyen"),
        _ => Loc.T("Difficile"),
    };

    public static Brush Tint(Brush b, byte alpha) => new SolidColorBrush(((SolidColorBrush)b).Color with { A = alpha });

    /// <summary>Remplissage d'une manche gagnée / perdue : dégradé de la couleur, léger en haut, plus dense en bas.</summary>
    public static readonly Brush WinFill = Fill(CareerFormat.Win);
    public static readonly Brush LossFill = Fill(CareerFormat.Loss);

    private static Brush Fill(Brush b)
    {
        var c = ((SolidColorBrush)b).Color;
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = c with { A = 0x14 }, Offset = 0 },
                new GradientStop { Color = c with { A = 0x73 }, Offset = 1 },
            },
        };
    }

    /// <summary>« 1:42 » depuis le début de la manche.</summary>
    public static string Clock(int ms) => $"{ms / 60000}:{ms / 1000 % 60:00}";
}

/// <summary>Une manche : case de la frise et ligne du tableau « manche par manche ».</summary>
public sealed class MatchRoundItem(MatchRoundReport r, bool halfStart, CareerRowLayout layout)
{
    /// <summary>ShowShots : assez large pour les colonnes « fin de manche » et « achat ».</summary>
    public CareerRowLayout Layout => layout;
    public string NumberText => r.Number.ToString(Loc.Culture);
    public override string ToString() => $"{NumberText} {ResultText} {Tooltip}";
    public Brush ResultBrush => r.Won ? CareerFormat.Win : CareerFormat.Loss;
    public Brush ResultTint => MatchFormat.Tint(ResultBrush, 0x40);
    public Brush ResultFill => r.Won ? MatchFormat.WinFill : MatchFormat.LossFill;
    public string ResultText => r.Won ? Loc.T("Gagnée") : Loc.T("Perdue");
    public string ResultWord => r.Won ? Loc.T("Victoire") : Loc.T("Défaite");
    public Brush SideBrush => r.Attacking ? MatchFormat.Attack : MatchFormat.Defense;
    public string SideText => r.Attacking ? Loc.T("ATT") : Loc.T("DÉF");
    public string Outcome => r.Outcome;
    public string ScoreText => $"{r.AllyScore} – {r.EnemyScore}";

    /// <summary>Titre posé au début de chaque mi-temps (« ATTAQUE », « DÉFENSE »), « PROLONGATIONS » à la 25e manche.</summary>
    public string HalfLabel => (r.Number switch
    {
        > 25 => "",
        25 => Loc.T("Prolongations"),
        _ => r.Number == 1 || halfStart ? (r.Attacking ? Loc.T("Attaque") : Loc.T("Défense")) : "",
    }).ToUpper(Loc.Culture);

    public bool HasHalfLabel => HalfLabel.Length > 0;
    public Brush HalfBrush => r.Number >= 25 ? MatchFormat.Gold : SideBrush;

    /// <summary>Marge avant chaque mi-temps (frise coupée en blocs).</summary>
    public Thickness Gap => new(HasHalfLabel && r.Number > 1 ? 16 : 0, 0, 0, 0);

    public string KillCount => r.Kills.Count > 0 ? r.Kills.Count.ToString(Loc.Culture) : "";
    public bool HasKills => r.Kills.Count > 0;
    public bool Died => r.Death is not null;
    public bool Survived => r.Death is null;

    public string KillsText => r.Kills.Count == 0 ? Loc.T("Aucun kill")
        : $"{Loc.Plural(r.Kills.Count, "{0} kill", "{0} kills")} : {string.Join(", ", r.Kills.Select(k => $"{k.Agent} ({k.Weapon})"))}";

    public double KillsOpacity => r.Kills.Count == 0 ? 0.5 : 1;

    public string DeathText => r.Death is { } d
        ? d.Agent.Length == 0 ? Loc.F("Mort à {0} ({1})", MatchFormat.Clock(d.TimeMs), d.Weapon)
        // Pseudo masqué par Riot : l'agent seul.
        : d.Player.Length == 0 ? Loc.F("Mort à {0}, tué par {1} ({2})", MatchFormat.Clock(d.TimeMs), d.Agent, d.Weapon)
        : Loc.F("Mort à {0}, tué par {1} – {2} ({3})", MatchFormat.Clock(d.TimeMs), d.Player, d.Agent, d.Weapon)
        : Loc.T("Survécu");

    public Brush DeathBrush => r.Death is null ? CareerFormat.Win : CareerFormat.Draw;
    public string DamageText => r.Damage.ToString(Loc.Culture);
    public string BuyText => $"{r.AllyBuy} · {GameFormat.Price(r.Loadout)}";
    public string EnemyBuyText => Loc.F("En face : {0}", r.EnemyBuy);
    public string WeaponText => r.Weapon ?? "";

    /// <summary>Faits marquants : 1er kill, 1re mort, clutch, spike posé ou désamorcé, multi-kill.</summary>
    public List<string> Badges { get; } = new[]
    {
        r.Kills.Count switch { 5 => "ACE", >= 2 => $"{r.Kills.Count}K", _ => null },
        r.FirstKill ? Loc.T("1er kill") : null,
        r.FirstDeath ? Loc.T("1re mort") : null,
        r.Clutch is { } c ? (r.ClutchWon ? Loc.F("Clutch {0} gagné", c) : Loc.F("Clutch {0} perdu", c)) : null,
        r.Planted ? Loc.T("Spike posé") : null,
        r.Defused ? Loc.T("Désamorcé") : null,
    }.OfType<string>().ToList();

    public string BadgesText => string.Join(" · ", Badges);

    public string Tooltip => string.Join("\n", new[]
    {
        Loc.F("Manche {0} · {1} · {2}", r.Number, r.Attacking ? Loc.T("Attaque") : Loc.T("Défense"), ResultText),
        $"{r.Outcome} · {ScoreText}",
        Loc.F("Kills : {0}", KillsText),
        DeathText,
        Loc.F("{0} dégâts · {1}", r.Damage, BuyText),
        BadgesText,
    }.Where(s => s.Length > 0));
}

/// <summary>Une ligne du tableau des scores.</summary>
public sealed class MatchPlayerItem(MatchPlayerReport p, bool hasRounds, string me)
{
    private ImageSource? _agent;
    private ImageSource? _tier;

    // Riot masque les pseudos dans le détail : le sien vient du compte, les autres prennent le nom de l'agent.
    public string Name => p.Name.Length > 0 ? p.Name : p.IsMe && me.Length > 0 ? me : p.AgentName;
    public string Tag => p.Tag.Length > 0 ? "#" + p.Tag : "";
    // Nom absent du détail (masqué par Riot) : relu par name-service au clic.
    public bool HasName => p.Name.Length > 0 || (p.IsMe && me.Length > 0);
    public string Puuid => p.Puuid;
    public string RiotId => Name + Tag;
    public override string ToString() => $"{Name} {p.AgentName} {p.Kills}/{p.Deaths}/{p.Assists}";
    public ImageSource? AgentIcon => _agent ??= GameFormat.Image(p.AgentIcon, 48);
    public ImageSource? TierIcon => _tier ??= GameFormat.Image(p.TierIcon, 48);
    public string TierName => p.TierName;
    public string AgentName => p.AgentName;
    public Brush RowBrush => p.IsMe ? MatchFormat.MeRow : MatchFormat.Clear;
    public string AcsText => hasRounds ? CareerFormat.Whole(p.Acs) : p.Score.ToString(Loc.Culture);
    public string K => p.Kills.ToString(Loc.Culture);
    public string D => p.Deaths.ToString(Loc.Culture);
    public string A => p.Assists.ToString(Loc.Culture);
    public string DiffText => p.Kills > p.Deaths ? $"+{p.Kills - p.Deaths}" : (p.Kills - p.Deaths).ToString(Loc.Culture);
    public Brush DiffBrush => p.Kills >= p.Deaths ? CareerFormat.Win : CareerFormat.Loss;
    public string AdrText => hasRounds ? CareerFormat.Whole(p.Adr) : "—";
    public string HsText => p.Headshots + p.Bodyshots + p.Legshots > 0 ? CareerFormat.Percent(p.Hs) : "—";
    public string KastText => hasRounds ? CareerFormat.Percent(p.Kast) : "—";
    public string FkText => p.FirstKills.ToString(Loc.Culture);
    public string FdText => p.FirstDeaths.ToString(Loc.Culture);
    public string PerfText => hasRounds ? MatchFormat.Note(p.Performance) : "—";
    public Brush PerfBrush => MatchFormat.NoteBrush(p.Performance);
    public string TrackerText => hasRounds ? MatchFormat.Note(p.Tracker) : "—";
    public Brush TrackerBrush => MatchFormat.NoteBrush(p.Tracker);
    public string RankText => hasRounds ? $"#{p.TrackerRank}" : "";
    public Brush RankBrush => p.TrackerRank == 1 ? MatchFormat.Gold : CareerFormat.Draw;
}

/// <summary>Une barre de bilan : camp, type d'achat, arme ou adversaire.</summary>
public sealed class MatchTallyItem(string name, string? detail, string? icon, string value, string sub, double ratio, Brush brush)
{
    private ImageSource? _icon;

    public string Name => name;
    public string Detail => detail ?? "";
    public bool HasDetail => detail is { Length: > 0 };
    public override string ToString() => $"{Name} {Value} {Sub}";
    public ImageSource? Icon => _icon ??= GameFormat.Image(icon, 96);
    public bool HasIcon => icon is not null;
    public string Value => value;
    public string Sub => sub;
    public double Ratio => ratio;
    public Brush Brush => brush;
}

public sealed class MatchInsightItem(MatchInsight i)
{
    public string Text => i.Text;
    public override string ToString() => Text;
    public string Glyph => i.Positive ? "\uE74A" : "\uE74B"; // flèche haut / bas
    public Brush Brush => i.Positive ? CareerFormat.Win : CareerFormat.Loss;
    public Brush Tint => MatchFormat.Tint(Brush, 0x26);
    public string Tag => i.Positive ? Loc.T("Point fort") : Loc.T("À travailler");
}

/// <summary>
/// Détail d'une partie de l'historique (ouvert d'un clic) : déroulé manche par manche, analyse,
/// note de performance et Tracker Score sur 10, camps, économie, armes, duels, tableau des scores.
/// </summary>
public sealed class ValorantMatchViewModel : ObservableObject
{
    private readonly ValorantMatchItem _row;
    private readonly string _puuid;
    private readonly string _player;
    private readonly CancellationTokenSource _cts = new();
    private ValorantMatchReport? _report;
    private bool _isLoading;
    private string _message = "";

    public ValorantMatchViewModel(ValorantMatchItem row, string puuid, string player)
    {
        _player = player;
        _row = row;
        _puuid = puuid;
    }

    // ---- En-tête (connu dès le clic, d'après la ligne de l'historique) ----

    public ValorantMatchItem Row => _row;

    /// <summary>Largeur de la vue (posée par ValorantMatchView) : colonnes du tableau manche par manche.</summary>
    public CareerRowLayout Layout { get; } = new();
    public string Subtitle => $"{_row.Match.QueueName} · {_row.DateTooltip}";

    public string StartSideText => _report is { HasRounds: true } r
        ? (r.StartedAttack ? Loc.T("Début en attaque") : Loc.T("Début en défense")) : "";

    public Brush StartSideBrush => _report?.StartedAttack == true ? MatchFormat.Attack : MatchFormat.Defense;

    // ---- État ----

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
    public bool HasReport => _report is not null;
    public bool HasRounds => _report?.HasRounds == true;
    public bool IsDeathmatch => _report is { HasRounds: false };

    // ---- Notes ----

    private MatchPlayerReport? Me => _report?.Me;
    public string PerformanceText => MatchFormat.Note(Me?.Performance ?? 0);
    public double PerformanceValue => (Me?.Performance ?? 0) * 10;
    public Brush PerformanceBrush => MatchFormat.NoteBrush(Me?.Performance ?? 0);
    public string PerformanceLabel => MatchFormat.NoteLabel(Me?.Performance ?? 0);
    public string TrackerText => MatchFormat.Note(Me?.Tracker ?? 0);
    public double TrackerValue => (Me?.Tracker ?? 0) * 10;
    public Brush TrackerBrush => MatchFormat.NoteBrush(Me?.Tracker ?? 0);
    public string TrackerLabel => Me is null ? "" : $"#{Me.TrackerRank} / {_report!.Players.Count}";

    // ---- Chiffres clés ----

    public string KdaText => Me is null ? "" : $"{Me.Kills} / {Me.Deaths} / {Me.Assists}";
    public string KdText => Me is null ? "" : CareerFormat.Ratio(Me.Kd);
    public string AcsText => Me is null ? "" : CareerFormat.Whole(Me.Acs);
    public string AdrText => Me is null ? "" : CareerFormat.Whole(Me.Adr);
    public string HsText => Me is null ? "" : CareerFormat.Percent(Me.Hs);
    public string KastText => Me is null ? "" : CareerFormat.Percent(Me.Kast);
    public string OpeningText => Me is null ? "" : $"{Me.FirstKills} / {Me.FirstDeaths}";
    public string ClutchText => Me is null ? "" : $"{Me.ClutchesWon} / {Me.ClutchesPlayed}";
    public string MultiText => Me is null ? "" : $"{Me.TwoKills} · {Me.ThreeKills} · {Me.FourKills} · {Me.Aces}";
    public string DamageText => Me is null ? "" : $"{Me.Damage} / {Me.DamageTaken}";

    // ---- Listes ----

    public List<MatchRoundItem> Rounds { get; private set; } = [];
    public List<MatchInsightItem> Insights { get; private set; } = [];
    public List<MatchPlayerItem> Allies { get; private set; } = [];
    public List<MatchPlayerItem> Enemies { get; private set; } = [];
    public List<MatchTallyItem> Sides { get; private set; } = [];
    public List<MatchTallyItem> Economy { get; private set; } = [];
    public List<MatchTallyItem> Weapons { get; private set; } = [];
    public List<MatchTallyItem> Duels { get; private set; } = [];
    public bool HasWeapons => Weapons.Count > 0;
    public bool HasDuels => Duels.Count > 0;

    public void Cancel() => _cts.Cancel();

    public async Task LoadAsync()
    {
        Message = "";
        IsLoading = true;
        try
        {
            var report = await ValorantMatchService.GetAsync(_row.Match.Id, _puuid, Loc.IsEnglish ? "en-US" : "fr-FR", _cts.Token);
            Show(report);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValorantException ex) when (ex.Kind is ValorantError.NotRunning or ValorantError.NotLoggedIn)
        {
            Message = Loc.T("Détail pas encore téléchargé : ouvre le Riot Client (n'importe quel compte connecté) puis réessaie.");
        }
        catch (Exception ex)
        {
            Message = Loc.F("Détail de la partie indisponible : {0}", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void Show(ValorantMatchReport r)
    {
        _report = r;
        var rounds = r.Rounds;
        // Coupure de la frise à chaque changement de camp (mi-temps, prolongations).
        Rounds = rounds.Select((x, i) => new MatchRoundItem(x, i > 0 && x.Attacking != rounds[i - 1].Attacking, Layout)).ToList();
        Insights = r.Insights.Select(i => new MatchInsightItem(i)).ToList();
        Allies = r.Players.Where(p => p.IsAlly).Select(p => new MatchPlayerItem(p, r.HasRounds, _player)).ToList();
        Enemies = r.Players.Where(p => !p.IsAlly).Select(p => new MatchPlayerItem(p, r.HasRounds, _player)).ToList();

        static double Rate(MatchTally t) => t.Count == 0 ? 0 : 100.0 * t.Won / t.Count;
        static Brush RateBrush(double v) => v >= 50 ? CareerFormat.Win : CareerFormat.Loss;
        string Kd(MatchTally t) => Loc.F("K/D {0}", CareerFormat.Ratio(t.Kills / (double)Math.Max(1, t.Deaths)));

        Sides = r.Sides.Select(s => new MatchTallyItem(s.Name, null, null, $"{s.Won} / {s.Count}",
            $"{Kd(s)} · {Loc.F("{0} kills", s.Kills)} · {Loc.F("ADR {0}", CareerFormat.Whole(s.Damage / (double)Math.Max(1, s.Count)))}",
            Rate(s), s.Name == Loc.T("Attaque") ? MatchFormat.Attack : MatchFormat.Defense)).ToList();
        Economy = r.Economy.Select(e => new MatchTallyItem(e.Name, null, null, $"{e.Won} / {e.Count}",
            $"{CareerFormat.Percent(Rate(e))} · {Kd(e)}", Rate(e), RateBrush(Rate(e)))).ToList();
        var most = r.Weapons.Select(w => w.Kills).DefaultIfEmpty(1).Max();
        Weapons = r.Weapons.Select(w => new MatchTallyItem(w.Name, null, w.Icon, Loc.F("{0} kills", w.Kills),
            CareerFormat.Percent(100.0 * w.Kills / Math.Max(1, Me!.Kills)), 100.0 * w.Kills / most, MatchFormat.Gold)).ToList();
        Duels = r.Duels.Select(d => new MatchTallyItem(d.Name, d.Detail, d.Icon, $"{d.Kills} – {d.Deaths}",
            d.Kills > d.Deaths ? Loc.T("Dominé") : d.Kills < d.Deaths ? Loc.T("Dominé par lui") : Loc.T("Égalité"),
            d.Kills + d.Deaths == 0 ? 50 : 100.0 * d.Kills / (d.Kills + d.Deaths), RateBrush(d.Kills >= d.Deaths ? 50 : 0))).ToList();

        OnPropertyChanged(string.Empty); // tout a changé
    }
}
