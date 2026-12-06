using System.Collections.ObjectModel;
using AppBureau.Games;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Un skin équipé par un joueur de la partie (vignette sous sa ligne).</summary>
public sealed class LiveSkinItem(ValorantLiveSkin s)
{
    private ImageSource? _image;
    public string Name => s.Name;
    public string WeaponName => s.WeaponName;
    public ImageSource? Image => _image ??= GameFormat.Image(s.Image, 200);
    public Brush Accent => new SolidColorBrush(GameFormat.Hex(s.TierColor) ?? Microsoft.UI.Colors.Gray);
}

/// <summary>Une ligne du tracker live : un joueur de la partie en cours.</summary>
public sealed class LivePlayerItem(ValorantLivePlayer p, ValorantLiveMatch match, Windows.UI.Color side, Action<string, string> track)
    : ObservableObject
{
    private string _kd = "…", _acs = "…", _hs = "…", _skinsText = "", _games = "";
    private Brush _kdBrush = CareerFormat.Draw;
    private bool _isOpen, _skinsLoading;
    private ImageSource? _agent;
    private ImageSource? _tier;
    private ImageSource? _peak;

    public override string ToString() => $"{NameText} {AgentName} {TierName}";
    public ImageSource? AgentIcon => _agent ??= GameFormat.Image(p.AgentIcon, 48);
    public ImageSource? TierIcon => _tier ??= GameFormat.Image(p.TierIcon, 64);
    public ImageSource? PeakIcon => _peak ??= GameFormat.Image(p.PeakIcon, 64);
    public string AgentName => p.AgentName;

    public string Puuid => p.Puuid;

    // Nom caché : l'agent joué à la place (comme en jeu).
    public string NameText => p.Name ?? (p.Hidden && p.AgentName.Length > 0 ? p.AgentName : Loc.T("Nom caché"));

    /// <summary>Agent (« pas verrouillé » tant qu'il n'est que survolé en sélection) et niveau.</summary>
    public string SubText
    {
        get
        {
            var agent = p.AgentName.Length == 0 ? Loc.T("Choix en cours") : p.Locked ? p.AgentName : Loc.F("{0} (pas verrouillé)", p.AgentName);
            if (p.Hidden)
                agent = p.Locked ? Loc.T("Nom caché") : Loc.T("Pas verrouillé");
            return p.AccountLevel > 0 ? Loc.F("{0} · Niveau {1}", agent, p.AccountLevel) : agent;
        }
    }

    public double AgentOpacity => p.Locked ? 1 : 0.45;

    // ---- Stats de l'acte (toutes ses parties compétitives), lues après l'affichage ----
    public string KdText { get => _kd; private set => SetProperty(ref _kd, value); }
    public Brush KdBrush { get => _kdBrush; private set => SetProperty(ref _kdBrush, value); }
    public string AcsText { get => _acs; private set => SetProperty(ref _acs, value); }
    public string HsText { get => _hs; private set => SetProperty(ref _hs, value); }
    public ObservableCollection<Brush> LastDots { get; } = [];

    public async void LoadStats()
    {
        var stats = await ValorantLiveService.StatsAsync(p.Puuid, match.OnConsole, Loc.IsEnglish ? "en-US" : "fr-FR", CancellationToken.None);
        // Acte pas encore lu en entier (Riot limite le débit) : « 45/138 parties », complété aux actualisations suivantes.
        if (stats is { Complete: false, Total: > 0 })
            GamesText = Loc.F("{0}/{1} parties", stats.Games, stats.Total);
        if (stats is not { Games: > 0 })
        {
            KdText = AcsText = HsText = "—";
            return;
        }
        KdText = stats.Kd.ToString("0.00", Loc.Culture);
        KdBrush = stats.Kd >= 1.2 ? CareerFormat.Win : stats.Kd < 0.8 ? CareerFormat.Loss : CareerFormat.Draw;
        AcsText = stats.Acs.ToString(Loc.Culture);
        HsText = Loc.F("{0} %", stats.Hs);
        LastDots.Clear();
        foreach (var r in stats.Last)
            LastDots.Add(r > 0 ? CareerFormat.Win : r < 0 ? CareerFormat.Loss : CareerFormat.Draw);
    }

    // ---- Skins équipés, dépliés au clic ----
    public ObservableCollection<LiveSkinItem> Skins { get; } = [];
    public bool IsOpen { get => _isOpen; private set => SetProperty(ref _isOpen, value); }
    public bool SkinsLoading { get => _skinsLoading; private set => SetProperty(ref _skinsLoading, value); }
    public string SkinsText { get => _skinsText; private set => SetProperty(ref _skinsText, value); }

    public void ToggleSkins() => SetOpen(!IsOpen);

    public async void SetOpen(bool open)
    {
        IsOpen = open;
        if (!open || Skins.Count > 0 || SkinsLoading)
            return;
        SkinsLoading = true;
        SkinsText = "";
        try
        {
            var skins = await ValorantLiveService.SkinsAsync(match.MatchId, match.InAgentSelect, p.Puuid, Loc.IsEnglish ? "en-US" : "fr-FR",
                CancellationToken.None);
            foreach (var skin in skins)
                Skins.Add(new LiveSkinItem(skin));
            SkinsText = skins.Count == 0 ? Loc.T("Que des skins standard.") : "";
        }
        catch (Exception ex) when (ex is ValorantException or HttpRequestException or System.Text.Json.JsonException)
        {
            SkinsText = match.InAgentSelect ? Loc.T("Skins visibles au lancement de la partie.") : ex.Message;
        }
        finally
        {
            SkinsLoading = false;
        }
    }
    // Bande de gauche + lueur : couleur du joueur ou de son groupe (voir ValorantLiveViewModel.SideColors).
    public Brush SideBrush => new SolidColorBrush(side);

    public Brush GlowBrush => new LinearGradientBrush
    {
        StartPoint = new(0, 0.5),
        EndPoint = new(1, 0.5),
        GradientStops =
        {
            new GradientStop { Color = Windows.UI.Color.FromArgb(0x50, side.R, side.G, side.B), Offset = 0 },
            new GradientStop { Color = Windows.UI.Color.FromArgb(0, side.R, side.G, side.B), Offset = 0.3 },
        },
    };

    public string TierName => p.TierName;
    public Brush TierBrush => CareerFormat.TierBrush(p.TierColor);
    public string RrText => p.Tier > 0 ? Loc.F("{0} RR", p.RankedRating) : "";
    public bool HasPeak => p.PeakTier > 0;
    public string PeakName => p.PeakName;
    public Brush PeakBrush => CareerFormat.TierBrush(p.PeakColor);

    public string WinRateText => p.ActGames > 0 ? CareerFormat.Percent(100.0 * p.ActWins / p.ActGames) : "—";
    public Brush WinRateBrush => p.ActGames == 0 ? CareerFormat.Draw : 2 * p.ActWins >= p.ActGames ? CareerFormat.Win : CareerFormat.Loss;
    public string GamesText { get => _games.Length > 0 ? _games : Loc.Plural(p.ActGames, "{0} partie", "{0} parties"); private set => SetProperty(ref _games, value); }

    /// <summary>Carrière du joueur dans l'onglet Tracker de l'app (pas pour un nom caché).</summary>
    public bool HasTracker => p.Name is not null;

    public void OpenTracker()
    {
        if (p.Name is not null)
            track(p.Puuid, p.Name);
    }
}

/// <summary>Onglet Live de Valorant : ton équipe et les ennemis de la partie en cours (rang, pic, victoires de l'acte).</summary>
public sealed class ValorantLiveViewModel : ObservableObject
{
    private readonly DispatcherQueueTimer _timer;
    // Joueurs dont les skins sont dépliés : gardés quand la liste est redessinée.
    private readonly HashSet<string> _open = [];
    private CancellationTokenSource? _cts;
    private ValorantLiveMatch? _match;
    private bool _isLoading;
    private bool _needsClient;
    private bool _read;
    private string _message = "";
    private ImageSource? _mapImage;

    public ValorantLiveViewModel()
    {
        // Actualisation automatique tant que l'onglet est affiché (rangs gardés 10 min : 2 demandes par tour).
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(20);
        _timer.Tick += (_, _) => Refresh();
    }

    /// <summary>Clic sur un nom : ouvrir sa carrière dans l'onglet Tracker (puuid, Riot ID).</summary>
    public event Action<string, string>? TrackRequested;

    public ObservableCollection<LivePlayerItem> Allies { get; } = [];
    public ObservableCollection<LivePlayerItem> Enemies { get; } = [];

    public bool HasMatch => _match is not null;
    public bool HasNoMatch => _match is null;
    public bool HasEnemies => Enemies.Count > 0;
    public bool InAgentSelect => _match?.InAgentSelect == true;
    public string MapName => _match?.MapName ?? "";
    public ImageSource? MapImage => _mapImage;
    public string StateText => _match is null ? "" : (_match.InAgentSelect ? Loc.T("Sélection des agents") : Loc.T("Partie en cours"))
                                                       + (_match.OnConsole ? " · " + Loc.T("CONSOLE") : "");
    public string QueueName => _match?.QueueName ?? "";

    /// <summary>Texte quand aucune partie n'est en cours (ou pas encore lue).</summary>
    public string IdleText => _read ? Loc.T("Aucune partie en cours. Lance une partie : les joueurs apparaîtront ici dès la sélection des agents.")
        : Loc.T("Lecture de la partie en cours…");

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

    public bool NeedsClient
    {
        get => _needsClient;
        private set => SetProperty(ref _needsClient, value);
    }

    /// <summary>Onglet affiché ou masqué : lit tout de suite puis suit la partie, ou arrête.</summary>
    public void SetActive(bool active)
    {
        if (active)
        {
            Refresh();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _cts?.Cancel();
        }
    }

    public void Refresh()
    {
        if (!_isLoading)
            _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var match = await ValorantLiveService.FetchAsync(Loc.IsEnglish ? "en-US" : "fr-FR", cts.Token);
            if (cts.IsCancellationRequested)
                return;
            Message = "";
            NeedsClient = false;
            Show(match);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValorantException ex)
        {
            NeedsClient = ex.Kind is ValorantError.NotRunning or ValorantError.NotLoggedIn;
            Message = ex.Message;
            Show(null);
        }
        catch (Exception ex)
        {
            Message = Loc.F("Partie en cours illisible : {0}", ex.Message);
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
        }
    }

    private void Show(ValorantLiveMatch? match)
    {
        _read = true;
        // Même partie, mêmes joueurs et agents : rien à redessiner (évite le clignotement toutes les 20 s).
        if (match is not null && _match is not null && match.MatchId == _match.MatchId
            && match.Players.SequenceEqual(_match.Players))
            return;
        // Sélection d'agents : relu toutes les 4 s (un agent survolé peut changer) ; en partie, toutes les 20 s.
        _timer.Interval = TimeSpan.FromSeconds(match?.InAgentSelect == true ? 4 : 20);
        if (match?.MatchId != _match?.MatchId)
            _open.Clear();
        foreach (var item in Allies.Concat(Enemies))
            if (item.IsOpen)
                _open.Add(item.Puuid);
            else
                _open.Remove(item.Puuid);
        if (match?.MapImage != _match?.MapImage)
            _mapImage = GameFormat.Image(match?.MapImage, 900);
        _match = match;

        Allies.Clear();
        Enemies.Clear();
        var colors = SideColors(match?.Players ?? []);
        // Rang le plus haut en premier, comme un tableau des scores.
        foreach (var p in (match?.Players ?? []).OrderByDescending(p => p.Tier))
        {
            var item = new LivePlayerItem(p, match!, colors[p.Puuid], (puuid, name) => TrackRequested?.Invoke(puuid, name));
            (p.IsAlly ? Allies : Enemies).Add(item);
            item.LoadStats();
            if (_open.Contains(p.Puuid))
                item.SetOpen(true);
        }

        foreach (var name in new[]
                 {
                     nameof(HasMatch), nameof(HasNoMatch), nameof(HasEnemies), nameof(InAgentSelect), nameof(MapName), nameof(MapImage),
                     nameof(StateText), nameof(QueueName), nameof(IdleText),
                 })
            OnPropertyChanged(name);
    }

    // Couleurs des autres groupes (2 joueurs ou plus), données dans l'ordre : violet, cyan, vert, rose, orange.
    private static readonly Windows.UI.Color[] PartyColors =
    [
        Windows.UI.Color.FromArgb(255, 0xA8, 0x55, 0xF7), Windows.UI.Color.FromArgb(255, 0x22, 0xD3, 0xEE),
        Windows.UI.Color.FromArgb(255, 0x22, 0xC5, 0x5E), Windows.UI.Color.FromArgb(255, 0xEC, 0x48, 0x99),
        Windows.UI.Color.FromArgb(255, 0xF9, 0x73, 0x16),
    ];

    /// <summary>
    /// Couleur de chaque joueur : toi et ton groupe en jaune, un autre groupe = une même couleur (violet, cyan…),
    /// un allié seul en bleu, un ennemi seul en rouge.
    /// </summary>
    internal static Dictionary<string, Windows.UI.Color> SideColors(IReadOnlyList<ValorantLivePlayer> players)
    {
        var gold = Windows.UI.Color.FromArgb(255, 0xFA, 0xCC, 0x15);
        var myParty = players.FirstOrDefault(p => p.IsMe)?.PartyId;
        var groups = players.Where(p => p.PartyId is not null && p.PartyId != myParty)
            .GroupBy(p => p.PartyId).Where(g => g.Count() > 1).Select(g => g.Key!).ToList();
        return players.ToDictionary(p => p.Puuid, p =>
            p.IsMe || (myParty is not null && p.PartyId == myParty) ? gold
            : groups.IndexOf(p.PartyId ?? "") is >= 0 and var i ? PartyColors[i % PartyColors.Length]
            : p.IsAlly ? Windows.UI.Color.FromArgb(255, 0x3B, 0x82, 0xF6)
            : CareerFormat.Loss.Color);
    }
}
