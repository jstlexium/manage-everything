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
public sealed class LivePlayerItem(ValorantLivePlayer p, ValorantLiveMatch match, LiveParty party, Action<string, string> track)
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

    /// <summary>Faux tant que les parties à lire ne le sont pas toutes (429 de Riot…) : relancé à chaque actualisation.</summary>
    public bool StatsComplete { get; private set; }

    public async void LoadStats()
    {
        var stats = await ValorantLiveService.StatsAsync(p.Puuid, match.OnConsole, Loc.IsEnglish ? "en-US" : "fr-FR", CancellationToken.None);
        StatsComplete = stats is { Complete: true };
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
    // ---- Favoris (casier) que cet allié a équipés ----
    private string _tracked = "";

    public string TrackedText
    {
        get => _tracked;
        set
        {
            if (SetProperty(ref _tracked, value))
                OnPropertyChanged(nameof(HasTracked));
        }
    }

    public bool HasTracked => _tracked.Length > 0;

    // Groupe (voir ValorantLiveViewModel.Parties) : badge « DUO », « TON TRIO »… + bande et lueur de sa couleur.
    // Joueur seul : ni badge ni couleur.
    private Windows.UI.Color PartyColor => party.Color ?? Microsoft.UI.Colors.Transparent;
    private Windows.UI.Color PartyAlpha(byte a) => party.Color is { } c ? Windows.UI.Color.FromArgb(a, c.R, c.G, c.B) : PartyColor;

    public bool HasParty => party.Color is not null;
    public string PartyText => party.Label;
    public Brush PartyBrush => new SolidColorBrush(PartyColor);
    public Brush PartyBackground => new SolidColorBrush(PartyAlpha(0x2E));
    public string PartyTip => party.Sure ? Loc.T("Groupe vu dans le Riot Client.")
        : Loc.T("Groupe probable : ils étaient ensemble dans leur dernière partie classée.");

    public Brush SideBrush => PartyBrush;

    public Brush GlowBrush => new LinearGradientBrush
    {
        StartPoint = new(0, 0.5),
        EndPoint = new(1, 0.5),
        GradientStops =
        {
            // Plus doux, et s'éteint vers la fin du pseudo (avant le rang).
            new GradientStop { Color = PartyAlpha(0x38), Offset = 0 },
            new GradientStop { Color = PartyAlpha(0), Offset = 0.2 },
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
            if (match is not null)
                await FindTrackedAsync(match, cts.Token);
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
        var parties = Parties(match?.Players ?? []);
        // Groupe pas encore lu (débit limité par Riot) : un nouveau groupe trouvé redessine la liste (membres côte à côte).
        var partyKey = string.Join(",", parties.Select(x => $"{x.Key}:{x.Value.Key}").Order());
        // Sélection d'agents : relu toutes les 4 s (un agent survolé peut changer) ; en partie, toutes les 20 s,
        // 5 s tant qu'un groupe n'a pas pu être lu.
        _timer.Interval = TimeSpan.FromSeconds(match?.InAgentSelect == true ? 4
            : match?.Players.Any(p => !ValorantLiveService.PartyKnown(p.Puuid)) == true ? 5 : 20);
        // Même partie, mêmes joueurs et agents, mêmes groupes : rien à redessiner (évite le clignotement toutes les 20 s).
        if (match is not null && _match is not null && match.MatchId == _match.MatchId
            && match.Players.SequenceEqual(_match.Players) && partyKey == _partyKey)
        {
            // Stats bloquées par Riot (429) : reprises ici, sinon elles resteraient à « — » toute la partie.
            foreach (var item in Allies.Concat(Enemies).Where(i => !i.StatsComplete))
                item.LoadStats();
            return;
        }
        _partyKey = partyKey;
        if (match?.MatchId != _match?.MatchId)
        {
            _open.Clear();
            _trackedHits = [];
        }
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
        var players = match?.Players ?? [];
        // Rang le plus haut en premier, comme un tableau des scores ; un groupe reste d'un bloc (rangé à son meilleur rang).
        var best = players.GroupBy(p => parties[p.Puuid].Key).ToDictionary(g => g.Key, g => g.Max(p => p.Tier));
        foreach (var p in players.OrderByDescending(p => best[parties[p.Puuid].Key]).ThenBy(p => parties[p.Puuid].Key)
                     .ThenByDescending(p => p.Tier))
        {
            var item = new LivePlayerItem(p, match!, parties[p.Puuid], (puuid, name) => TrackRequested?.Invoke(puuid, name));
            (p.IsAlly ? Allies : Enemies).Add(item);
            item.LoadStats();
            if (_open.Contains(p.Puuid))
                item.SetOpen(true);
            item.TrackedText = _trackedHits.GetValueOrDefault(p.Puuid) ?? "";
        }

        foreach (var name in new[]
                 {
                     nameof(HasMatch), nameof(HasNoMatch), nameof(HasEnemies), nameof(InAgentSelect), nameof(MapName), nameof(MapImage),
                     nameof(StateText), nameof(QueueName), nameof(IdleText),
                 })
            OnPropertyChanged(name);
    }

    // Favoris : alliés (pas toi) qui ont équipé un skin en favori → « Vandal Prime, Phantom Oni ».
    private Dictionary<string, string> _trackedHits = [];
    private string? _trackedKey;
    // Groupes affichés (joueur:groupe) : un changement redessine la liste.
    private string? _partyKey;

    /// <summary>
    /// Lit une fois par phase (sélection, puis partie) les skins équipés de toute la partie et signale les alliés
    /// qui ont un skin en favori. Pas d'appel si la liste est vide.
    /// </summary>
    private async Task FindTrackedAsync(ValorantLiveMatch match, CancellationToken ct)
    {
        var tracked = ValorantLoadoutService.Wishlist();
        // Relu aussi si la liste a changé pendant la partie.
        var key = $"{match.MatchId}:{match.InAgentSelect}:{string.Join(",", tracked.Order())}";
        if (key == _trackedKey)
            return;
        var hits = new Dictionary<string, string>();
        if (tracked.Count > 0)
        {
            try
            {
                var all = await ValorantLiveService.AllSkinsAsync(match.MatchId, match.InAgentSelect, Loc.IsEnglish ? "en-US" : "fr-FR", ct);
                foreach (var p in match.Players.Where(p => p.IsAlly && !p.IsMe))
                    if (all.GetValueOrDefault(p.Puuid)?.Where(s => tracked.Contains(s.SkinId)).Select(s => s.Name).ToList() is { Count: > 0 } names)
                        hits[p.Puuid] = string.Join(", ", names);
            }
            catch (Exception ex) when (ex is ValorantException or HttpRequestException or System.Text.Json.JsonException)
            {
                // Loadouts pas encore prêts (début de sélection) : réessayé à l'actualisation suivante.
                return;
            }
        }
        if (ct.IsCancellationRequested || _match?.MatchId != match.MatchId)
            return;
        _trackedKey = key;
        _trackedHits = hits;
        foreach (var item in Allies.Concat(Enemies))
            item.TrackedText = hits.GetValueOrDefault(item.Puuid) ?? "";
    }

    // Autres groupes (2 joueurs ou plus) : au plus 2 par équipe de 5. Alliés en violet puis cyan,
    // ennemis en rose puis orange : une couleur par groupe, aucune proche du vert de ton groupe.
    private static readonly Windows.UI.Color[] AllyPartyColors =
    [
        Windows.UI.Color.FromArgb(255, 0xA7, 0x8B, 0xFA), Windows.UI.Color.FromArgb(255, 0x22, 0xD3, 0xEE),
    ];
    private static readonly Windows.UI.Color[] EnemyPartyColors =
    [
        Windows.UI.Color.FromArgb(255, 0xF4, 0x72, 0xB6), Windows.UI.Color.FromArgb(255, 0xFB, 0x92, 0x3C),
    ];

    private static readonly Windows.UI.Color MyPartyColor = Windows.UI.Color.FromArgb(255, 0x34, 0xD3, 0x99);

    /// <summary>
    /// Groupe de chaque joueur (seul = taille 1, sans couleur). Ton groupe en vert, les autres d'une couleur chacun
    /// (dans l'ordre d'affichage : meilleur rang d'abord). Groupe = même partyId (présences du chat : amis, et ton groupe)
    /// ou groupe probable (ensemble dans leur dernière partie classée, comme l'APK).
    /// </summary>
    internal static Dictionary<string, LiveParty> Parties(IReadOnlyList<ValorantLivePlayer> players)
    {
        var ally = players.ToDictionary(p => p.Puuid, p => p.IsAlly);
        var root = players.ToDictionary(p => p.Puuid, p => p.Puuid);
        string Find(string x)
        {
            while (root[x] != x)
                x = root[x];
            return x;
        }
        // Seulement deux joueurs de la partie, du même côté.
        void Join(string x, string y)
        {
            if (ally.TryGetValue(x, out var a) && ally.TryGetValue(y, out var b) && a == b)
                root[Find(x)] = Find(y);
        }
        foreach (var g in players.Where(p => p.PartyId is not null).GroupBy(p => p.PartyId))
            foreach (var p in g)
                Join(p.Puuid, g.First().Puuid);
        foreach (var p in players)
            foreach (var mate in ValorantLiveService.LikelyParty(p.Puuid))
                Join(p.Puuid, mate);

        var me = players.FirstOrDefault(p => p.IsMe)?.Puuid;
        var parties = new Dictionary<string, LiveParty>();
        int allies = 0, enemies = 0;
        foreach (var g in players.GroupBy(p => Find(p.Puuid)).OrderByDescending(g => g.Max(p => p.Tier)))
        {
            var first = g.First();
            // Clé stable d'une actualisation à l'autre (sert à voir si les groupes ont changé).
            var key = g.Min(p => p.Puuid)!;
            var mine = me is not null && g.Key == Find(me);
            var party = g.Count() < 2 ? new LiveParty(key, 1, null, false, true)
                : new LiveParty(key, g.Count(),
                    mine ? MyPartyColor
                    : first.IsAlly ? AllyPartyColors[allies++ % AllyPartyColors.Length]
                    : EnemyPartyColors[enemies++ % EnemyPartyColors.Length],
                    mine, g.All(p => p.PartyId is not null && p.PartyId == first.PartyId));
            foreach (var p in g)
                parties[p.Puuid] = party;
        }
        return parties;
    }
}

/// <summary>Groupe d'un joueur : Size 1 = seul (Color null). Sure = vu dans le Riot Client, sinon probable.</summary>
public sealed record LiveParty(string Key, int Size, Windows.UI.Color? Color, bool Mine, bool Sure)
{
    public string Label => (Size, Mine) switch
    {
        (2, true) => Loc.T("TON DUO"),
        (2, false) => Loc.T("DUO"),
        (3, true) => Loc.T("TON TRIO"),
        (3, false) => Loc.T("TRIO"),
        (_, true) => Loc.F("TON GROUPE DE {0}", Size),
        _ => Loc.F("GROUPE DE {0}", Size),
    };
}
