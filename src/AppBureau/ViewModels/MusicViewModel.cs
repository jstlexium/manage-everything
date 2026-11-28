using System.Collections.ObjectModel;
using AppBureau.Music;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AppBureau.ViewModels;

/// <summary>
/// Page Musique : lecteur intégré (YouTube Music + yt-dlp) et titres téléchargés ;
/// l'onglet Spotify a son propre ViewModel (<see cref="Spotify"/>). Le lecteur lui-même (<see cref="MusicPlayer"/>) vit plus longtemps que la page.
/// </summary>
public sealed class MusicViewModel : ObservableObject, IDisposable
{
    private CancellationTokenSource? _searchCts;

    public MusicViewModel()
    {
        Spotify.PropertyChanged += OnSpotifyPropertyChanged;
        Spotify.PlayedViaYouTube += OnPlayedViaYouTube;
        Player.DownloadFinished += OnDownloadFinished;
    }

    public SpotifyViewModel Spotify { get; } = new();

    public MusicPlayer Player => MusicPlayer.Current;

    public MusicSettings Settings => MusicSettings.Current;

    // ===================================================================== onglets

    private string _tab = "player";
    /// <summary>« player », « spotify » ou « downloads ».</summary>
    public string Tab
    {
        get => _tab;
        set
        {
            if (!SetProperty(ref _tab, value))
                return;
            MusicSettings.Current.LastTab = value;
            OnPropertyChanged(nameof(IsPlayerTab));
            OnPropertyChanged(nameof(IsSpotifyTab));
            OnPropertyChanged(nameof(IsDownloadsTab));
            OnPropertyChanged(nameof(ShowPlayerBar));
            OnPropertyChanged(nameof(ShowSpotifyBar));
            if (value == "spotify")
                Spotify.Activate();
            else
                Spotify.Deactivate();
            if (value == "downloads")
                _ = ScanDownloadsAsync();
        }
    }

    public bool IsPlayerTab => Tab == "player";
    public bool IsSpotifyTab => Tab == "spotify";
    public bool IsDownloadsTab => Tab == "downloads";
    public bool ShowPlayerBar => !IsSpotifyTab;
    public bool ShowSpotifyBar => IsSpotifyTab && Spotify.IsSpotifyConnected;

    /// <summary>Onglet de départ : le dernier ouvert, sinon Spotify s'il est connecté, sinon le lecteur intégré.</summary>
    public static string StartTab => MusicSettings.Current.LastTab is "player" or "spotify" or "downloads"
        ? MusicSettings.Current.LastTab
        : SpotifyClient.IsConnected ? "spotify" : "player";

    public void Start()
    {
        RefreshYtDlp();
        if (Results.Count == 0)
            SuggestRap();
        if (IsSpotifyTab)
            Spotify.Activate();
        if (IsDownloadsTab)
            _ = ScanDownloadsAsync();
    }

    // ===================================================================== yt-dlp

    public bool IsYtDlpReady => YtDlp.IsReady;
    public bool NeedsYtDlp => !YtDlp.IsReady || YtDlp.FindFfmpeg() is null;
    public bool HasDeno => YtDlp.FindDeno() is not null;
    public bool HasFfmpeg => YtDlp.FindFfmpeg() is not null;

    public string ToolsText => string.Join("  ·  ", new[]
    {
        "yt-dlp " + (IsYtDlpReady ? "✓" : "✗"),
        "Deno " + (HasDeno ? "✓" : "✗"),
        "ffmpeg " + (HasFfmpeg ? "✓" : Loc.T("✗ (pochettes non intégrées)")),
    });

    private bool _isInstalling;
    public bool IsInstalling { get => _isInstalling; private set { if (SetProperty(ref _isInstalling, value)) OnPropertyChanged(nameof(IsNotInstalling)); } }
    public bool IsNotInstalling => !IsInstalling;

    private string _toolsMessage = "";
    public string ToolsMessage { get => _toolsMessage; private set => SetProperty(ref _toolsMessage, value); }

    /// <summary>Conseil « télécharge tes titres » : affiché une fois les outils prêts, jusqu'à « Compris ».</summary>
    public bool ShowDownloadTip => !NeedsYtDlp && !MusicSettings.Current.HideDownloadTip;

    public void HideDownloadTip()
    {
        MusicSettings.Current.HideDownloadTip = true;
        MusicSettings.Current.Save();
        OnPropertyChanged(nameof(ShowDownloadTip));
    }

    public void RefreshYtDlp()
    {
        OnPropertyChanged(nameof(IsYtDlpReady));
        OnPropertyChanged(nameof(NeedsYtDlp));
        OnPropertyChanged(nameof(ShowDownloadTip));
        OnPropertyChanged(nameof(HasDeno));
        OnPropertyChanged(nameof(HasFfmpeg));
        OnPropertyChanged(nameof(ToolsText));
    }

    public async void InstallYtDlp()
    {
        if (IsInstalling)
            return;
        IsInstalling = true;
        ToolsMessage = Loc.T("Installation de yt-dlp, Deno et ffmpeg avec winget… (une à deux minutes)");
        var error = await YtDlp.InstallAsync();
        ToolsMessage = error ?? Loc.T("yt-dlp est prêt.");
        IsInstalling = false;
        RefreshYtDlp();
    }

    public async void UpdateYtDlp()
    {
        if (IsInstalling || !YtDlp.IsReady)
            return;
        IsInstalling = true;
        ToolsMessage = Loc.T("Mise à jour de yt-dlp…");
        try
        {
            ToolsMessage = await YtDlp.UpdateAsync();
        }
        catch (Exception ex)
        {
            ToolsMessage = ex.Message;
        }
        IsInstalling = false;
        RefreshYtDlp();
    }

    public string CacheText => Loc.F("Cache : {0:0} Mo sur {1} Mo", YtDlp.CacheSize() / 1048576.0, MusicSettings.Current.CacheLimitMb);

    public void ClearCache()
    {
        YtDlp.ClearCache();
        OnPropertyChanged(nameof(CacheText));
    }

    public void RefreshCacheText() => OnPropertyChanged(nameof(CacheText));

    public double PrefetchCount
    {
        get => MusicSettings.Current.PrefetchCount;
        set
        {
            var v = double.IsNaN(value) ? 3 : (int)Math.Clamp(value, 0, 10);
            if (v == MusicSettings.Current.PrefetchCount) return;
            MusicSettings.Current.PrefetchCount = (int)v;
            MusicSettings.Current.Save();
            OnPropertyChanged();
        }
    }

    public double CacheLimitMb
    {
        get => MusicSettings.Current.CacheLimitMb;
        set
        {
            var v = double.IsNaN(value) ? 500 : (int)Math.Clamp(value, 100, 20000);
            if (v == MusicSettings.Current.CacheLimitMb) return;
            MusicSettings.Current.CacheLimitMb = (int)v;
            MusicSettings.Current.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CacheText));
        }
    }

    public bool AutoRadio
    {
        get => MusicSettings.Current.AutoRadio;
        set { MusicSettings.Current.AutoRadio = value; MusicSettings.Current.Save(); OnPropertyChanged(); }
    }

    public bool SpotifyMetadata
    {
        get => MusicSettings.Current.SpotifyMetadata;
        set { MusicSettings.Current.SpotifyMetadata = value; MusicSettings.Current.Save(); OnPropertyChanged(); }
    }

    // ===================================================================== recherche YouTube Music

    public ObservableCollection<MusicTrack> Results { get; } = [];

    private string _query = "";
    public string Query { get => _query; set => SetProperty(ref _query, value); }

    private bool _isSearching;
    public bool IsSearching { get => _isSearching; private set => SetProperty(ref _isSearching, value); }

    private string _searchMessage = Loc.T("Cherche un titre, un artiste ou un album : la lecture démarre en direct, la radio enchaîne.");
    public string SearchMessage { get => _searchMessage; private set { if (SetProperty(ref _searchMessage, value)) OnPropertyChanged(nameof(HasSearchMessage)); } }
    public bool HasSearchMessage => SearchMessage.Length > 0;

    public void Search()
    {
        var q = Query.Trim();
        if (q.Length > 0)
            Load(ct => YouTubeMusic.SearchAsync(q, ct), Loc.F("Aucun titre trouvé pour « {0} ».", q));
    }

    // Suggestions quand rien n'a été cherché : quelques artistes / styles tirés au sort, mélangés.
    private static readonly string[] RapFr =
    [
        "Ninho", "Jul", "PNL", "SDM", "Gazo", "Tiakola", "Damso", "Booba", "Werenoi", "Hamza", "Niska", "Nekfeu",
        "Orelsan", "SCH", "Leto", "Zola", "Koba LaD", "Kaaris", "Lacrim", "Alonzo", "Naps", "Soolking", "Laylow",
        "Freeze Corleone", "Josman", "Dinos", "Tayc", "Rohff", "La Fouine", "Heuss L'enfoiré",
    ];

    private static readonly string[] AnyStyle =
    [
        "hits du moment", "pop hits", "afrobeats", "rnb", "rock classique", "electro house", "reggaeton", "jazz",
        "lofi hip hop", "rap us", "variété française", "kpop", "funk brasileiro", "drill uk", "disco", "soul",
        "amapiano", "dancehall", "indie pop", "chanson française", "rap français", "latino", "hard rock", "techno",
    ];

    public void SuggestRap() => Load(ct => SuggestAsync(RapFr, ct), "");

    public void SuggestRandom() => Load(ct => SuggestAsync(AnyStyle, ct), "");

    private static async Task<IReadOnlyList<MusicTrack>> SuggestAsync(string[] pool, CancellationToken ct)
    {
        var picks = pool.OrderBy(_ => Random.Shared.Next()).Take(4);
        var lists = await Task.WhenAll(picks.Select(q => YouTubeMusic.SearchAsync(q, ct)));
        var tracks = lists.SelectMany(l => l.Take(5)).DistinctBy(t => t.Id).ToArray();
        Random.Shared.Shuffle(tracks);
        return tracks;
    }

    private async void Load(Func<CancellationToken, Task<IReadOnlyList<MusicTrack>>> fetch, string emptyMessage)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        IsSearching = true;
        SearchMessage = "";
        try
        {
            var tracks = await fetch(cts.Token);
            if (cts.IsCancellationRequested) return;
            Results.Clear();
            foreach (var t in tracks)
                Results.Add(t);
            SearchMessage = tracks.Count == 0 ? emptyMessage : "";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SearchMessage = Loc.T("Recherche impossible : ") + ex.Message;
        }
        finally
        {
            if (!cts.IsCancellationRequested)
                IsSearching = false;
        }
    }

    // ===================================================================== téléchargements

    public ObservableCollection<MusicTrack> LocalTracks { get; } = [];

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set => SetProperty(ref _isScanning, value); }

    public bool HasNoLocalTracks => LocalTracks.Count == 0 && !IsScanning;

    public string DownloadFolder => MusicSettings.Current.DownloadFolder;

    public async Task ScanDownloadsAsync()
    {
        if (IsScanning)
            return;
        IsScanning = true;
        OnPropertyChanged(nameof(HasNoLocalTracks));
        var tracks = await MusicPlayer.ScanDownloadsAsync();
        LocalTracks.Clear();
        foreach (var t in tracks)
            LocalTracks.Add(t);
        IsScanning = false;
        OnPropertyChanged(nameof(HasNoLocalTracks));
        OnPropertyChanged(nameof(LocalCountText));
    }

    public string LocalCountText => Loc.Plural(LocalTracks.Count, "{0} titre", "{0} titres");

    private void OnDownloadFinished()
    {
        if (IsDownloadsTab)
            _ = ScanDownloadsAsync();
    }

    private void OnSpotifyPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SpotifyViewModel.IsSpotifyConnected))
            OnPropertyChanged(nameof(ShowSpotifyBar));
    }

    private void OnPlayedViaYouTube() => Tab = "player";

    public void Dispose()
    {
        _searchCts?.Cancel();
        Spotify.PropertyChanged -= OnSpotifyPropertyChanged;
        Spotify.PlayedViaYouTube -= OnPlayedViaYouTube;
        Spotify.Dispose();
        Player.DownloadFinished -= OnDownloadFinished;
        MusicSettings.Current.Save();
    }
}
