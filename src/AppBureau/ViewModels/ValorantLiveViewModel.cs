using System.Collections.ObjectModel;
using System.Diagnostics;
using AppBureau.Games;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Une ligne du tracker live : un joueur de la partie en cours.</summary>
public sealed class LivePlayerItem(ValorantLivePlayer p)
{
    private ImageSource? _agent;
    private ImageSource? _tier;
    private ImageSource? _peak;

    public override string ToString() => $"{NameText} {AgentName} {TierName}";
    public ImageSource? AgentIcon => _agent ??= GameFormat.Image(p.AgentIcon, 48);
    public ImageSource? TierIcon => _tier ??= GameFormat.Image(p.TierIcon, 64);
    public ImageSource? PeakIcon => _peak ??= GameFormat.Image(p.PeakIcon, 64);
    public string AgentName => p.AgentName;

    public string NameText => p.Name ?? Loc.T("Nom caché");
    public string SubText => p.AccountLevel > 0 ? Loc.F("{0} · Niveau {1}", p.AgentName, p.AccountLevel) : p.AgentName;
    // Bande de gauche : or pour toi, vert pour ton équipe, rouge pour les ennemis.
    public Brush SideBrush => p.IsMe ? new SolidColorBrush(Microsoft.UI.Colors.Gold) : p.IsAlly ? CareerFormat.Win : CareerFormat.Loss;

    public string TierName => p.TierName;
    public Brush TierBrush => CareerFormat.TierBrush(p.TierColor);
    public string RrText => p.Tier > 0 ? Loc.F("{0} RR", p.RankedRating) : "";
    public bool HasPeak => p.PeakTier > 0;
    public string PeakName => p.PeakName;
    public Brush PeakBrush => CareerFormat.TierBrush(p.PeakColor);

    public string WinRateText => p.ActGames > 0 ? CareerFormat.Percent(100.0 * p.ActWins / p.ActGames) : "—";
    public Brush WinRateBrush => p.ActGames == 0 ? CareerFormat.Draw : 2 * p.ActWins >= p.ActGames ? CareerFormat.Win : CareerFormat.Loss;
    public string GamesText => Loc.Plural(p.ActGames, "{0} partie", "{0} parties");

    /// <summary>Profil tracker.gg du joueur (pas pour un nom caché).</summary>
    public bool HasTracker => p.Name is not null;

    public void OpenTracker()
    {
        if (p.Name is null)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(
                $"https://tracker.gg/valorant/profile/riot/{Uri.EscapeDataString(p.Name)}/overview") { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>Onglet Live de Valorant : ton équipe et les ennemis de la partie en cours (rang, pic, victoires de l'acte).</summary>
public sealed class ValorantLiveViewModel : ObservableObject
{
    private readonly DispatcherQueueTimer _timer;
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

    public ObservableCollection<LivePlayerItem> Allies { get; } = [];
    public ObservableCollection<LivePlayerItem> Enemies { get; } = [];

    public bool HasMatch => _match is not null;
    public bool HasNoMatch => _match is null;
    public bool HasEnemies => Enemies.Count > 0;
    public bool InAgentSelect => _match?.InAgentSelect == true;
    public string MapName => _match?.MapName ?? "";
    public ImageSource? MapImage => _mapImage;
    public string StateText => _match is null ? "" : _match.InAgentSelect ? Loc.T("Sélection des agents") : Loc.T("Partie en cours");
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
        if (match?.MapImage != _match?.MapImage)
            _mapImage = GameFormat.Image(match?.MapImage, 900);
        _match = match;

        Allies.Clear();
        Enemies.Clear();
        // Rang le plus haut en premier, comme un tableau des scores.
        foreach (var p in (match?.Players ?? []).OrderByDescending(p => p.Tier))
            (p.IsAlly ? Allies : Enemies).Add(new LivePlayerItem(p));

        foreach (var name in new[]
                 {
                     nameof(HasMatch), nameof(HasNoMatch), nameof(HasEnemies), nameof(InAgentSelect), nameof(MapName), nameof(MapImage),
                     nameof(StateText), nameof(QueueName), nameof(IdleText),
                 })
            OnPropertyChanged(name);
    }
}
