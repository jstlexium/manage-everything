using System.Collections.ObjectModel;
using AppBureau.Music;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>
/// Onglet Spotify de la page Musique : connexion, bibliothèque et télécommande de la lecture (API Web).
/// <see cref="MusicViewModel"/> l'active quand l'onglet est affiché.
/// </summary>
public sealed class SpotifyViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueueTimer _spotifyTimer;
    private CancellationTokenSource? _spotifySearchCts;
    private SpotifyPlayback? _playback;
    private int _pollCount;
    private bool _polling;
    private bool _isActive;

    public SpotifyViewModel()
    {
        _spotifyTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _spotifyTimer.Interval = TimeSpan.FromSeconds(1);
        _spotifyTimer.Tick += (_, _) => SpotifyTick();
        SpotifyClient.ConnectionChanged += OnSpotifyConnectionChanged;
        _clientIdInput = MusicSettings.Current.SpotifyClientId;
    }

    /// <summary>Un titre Spotify vient d'être lancé dans le lecteur intégré : la page repasse sur le lecteur.</summary>
    public event Action? PlayedViaYouTube;

    /// <summary>L'onglet Spotify est affiché : lit l'état de la lecture et charge la bibliothèque.</summary>
    public void Activate()
    {
        _isActive = true;
        _ = OpenAsync();
    }

    /// <summary>L'onglet Spotify est caché : arrête de lire l'état de la lecture.</summary>
    public void Deactivate()
    {
        _isActive = false;
        _spotifyTimer.Stop();
    }

    // ===================================================================== Spotify : connexion

    public bool IsSpotifyConnected => SpotifyClient.IsConnected;
    public bool NeedsSpotifySetup => !SpotifyClient.IsConnected;

    public string RedirectUri => SpotifyClient.RedirectUri;

    private string _clientIdInput;
    public string ClientIdInput { get => _clientIdInput; set => SetProperty(ref _clientIdInput, value); }

    private bool _isConnecting;
    public bool IsConnecting { get => _isConnecting; private set { if (SetProperty(ref _isConnecting, value)) OnPropertyChanged(nameof(IsNotConnecting)); } }
    public bool IsNotConnecting => !IsConnecting;

    private string _spotifyMessage = "";
    public string SpotifyMessage { get => _spotifyMessage; private set { if (SetProperty(ref _spotifyMessage, value)) OnPropertyChanged(nameof(HasSpotifyMessage)); } }
    public bool HasSpotifyMessage => SpotifyMessage.Length > 0;

    public string SpotifyUserText => SpotifyClient.UserName is { } n ? Loc.F("Connecté : {0}", n) : Loc.T("Connecté");

    private CancellationTokenSource? _loginCts;

    public async void ConnectSpotify()
    {
        var id = ClientIdInput.Trim();
        if (id.Length < 16)
        {
            SpotifyMessage = Loc.T("Colle le Client ID de ton app Spotify (32 caractères).");
            return;
        }
        MusicSettings.Current.SpotifyClientId = id;
        MusicSettings.Current.Save();

        _loginCts?.Cancel();
        _loginCts = new CancellationTokenSource();
        IsConnecting = true;
        SpotifyMessage = Loc.T("Connecte-toi dans la page Spotify ouverte dans ton navigateur…");
        try
        {
            await SpotifyClient.LoginAsync(_loginCts.Token);
            SpotifyMessage = "";
        }
        catch (OperationCanceledException)
        {
            SpotifyMessage = "";
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
        IsConnecting = false;
    }

    public void CancelConnect()
    {
        _loginCts?.Cancel();
        IsConnecting = false;
    }

    public void DisconnectSpotify() => SpotifyClient.Logout();

    private void OnSpotifyConnectionChanged()
    {
        OnPropertyChanged(nameof(IsSpotifyConnected));
        OnPropertyChanged(nameof(NeedsSpotifySetup));
        OnPropertyChanged(nameof(SpotifyUserText));
        if (SpotifyClient.IsConnected && _isActive)
            _ = OpenAsync();
        if (!SpotifyClient.IsConnected)
        {
            _spotifyTimer.Stop();
            Playlists.Clear();
            SpotifyTracks.Clear();
        }
    }

    // ===================================================================== Spotify : bibliothèque

    public ObservableCollection<SpotifyPlaylist> Playlists { get; } = [];
    public ObservableCollection<MusicTrack> SpotifyTracks { get; } = [];

    private string _listTitle = "";
    public string ListTitle { get => _listTitle; private set => SetProperty(ref _listTitle, value); }

    private string _listSubtitle = "";
    public string ListSubtitle { get => _listSubtitle; private set => SetProperty(ref _listSubtitle, value); }

    /// <summary>Contexte jouable de la liste affichée (playlist), ou null (likés, recherche).</summary>
    private string? _listContext;
    public bool HasListContext => _listContext is not null;

    private bool _isLoadingList;
    public bool IsLoadingList { get => _isLoadingList; private set => SetProperty(ref _isLoadingList, value); }

    private string _spotifyQuery = "";
    public string SpotifyQuery { get => _spotifyQuery; set => SetProperty(ref _spotifyQuery, value); }

    private async Task OpenAsync()
    {
        if (!SpotifyClient.IsConnected)
            return;
        _spotifyTimer.Start();
        _pollCount = 0;
        SpotifyTick();
        try
        {
            if (SpotifyClient.UserName is null)
            {
                await SpotifyClient.LoadProfileAsync(CancellationToken.None);
                OnPropertyChanged(nameof(SpotifyUserText));
            }
            if (Playlists.Count == 0)
            {
                foreach (var id in MusicSettings.Current.ImportedPlaylists.ToList())
                    Playlists.Add(await SpotifyClient.GetPlaylistAsync(id, CancellationToken.None));
                foreach (var p in await SpotifyClient.GetPlaylistsAsync(CancellationToken.None))
                    if (!Playlists.Any(x => x.Id == p.Id))
                        Playlists.Add(p);
                if (SpotifyTracks.Count == 0)
                    await ShowLikedAsync();
            }
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public async Task ShowLikedAsync() => await LoadListAsync(Loc.T("Titres likés"), null,
        () => SpotifyClient.GetLikedAsync(CancellationToken.None));

    public async Task ShowPlaylistAsync(SpotifyPlaylist playlist) => await LoadListAsync(playlist.Name, playlist.Uri,
        async () =>
        {
            try
            {
                return await SpotifyClient.GetPlaylistTracksAsync(playlist, CancellationToken.None);
            }
            catch (SpotifyException ex) when (ex.Status is 403 or 404)
            {
                return []; // playlist d'un autre : contenu refusé, « Tout lire » (Premium) marche quand même
            }
        }, playlist.Owner);

    /// <summary>Ajoute une playlist à partir de son lien Spotify (gardée entre les sessions) et l'ouvre.</summary>
    private async Task ImportPlaylistAsync(string id)
    {
        SpotifyQuery = "";
        var playlist = Playlists.FirstOrDefault(p => p.Id == id);
        if (playlist is null)
        {
            try
            {
                playlist = await SpotifyClient.GetPlaylistAsync(id, CancellationToken.None);
            }
            catch (Exception ex)
            {
                SpotifyMessage = ex.Message;
                return;
            }
            Playlists.Insert(0, playlist);
            MusicSettings.Current.ImportedPlaylists.Add(id);
            MusicSettings.Current.Save();
        }
        await ShowPlaylistAsync(playlist);
    }

    public async void SearchSpotify()
    {
        var q = SpotifyQuery.Trim();
        if (q.Length == 0)
            return;
        if (SpotifyClient.ParsePlaylistLink(q) is { } playlistId)
        {
            await ImportPlaylistAsync(playlistId);
            return;
        }
        _spotifySearchCts?.Cancel();
        _spotifySearchCts = new CancellationTokenSource();
        var token = _spotifySearchCts.Token;
        await LoadListAsync(Loc.F("Résultats pour « {0} »", q), null, () => SpotifyClient.SearchAsync(q, token));
    }

    private async Task LoadListAsync(string title, string? context, Func<Task<IReadOnlyList<MusicTrack>>> load, string subtitle = "")
    {
        ListTitle = title;
        _listContext = context;
        OnPropertyChanged(nameof(HasListContext));
        IsLoadingList = true;
        SpotifyMessage = "";
        SpotifyTracks.Clear();
        try
        {
            var tracks = await load();
            foreach (var t in tracks)
                SpotifyTracks.Add(t);
            var count = Loc.Plural(tracks.Count, "{0} titre", "{0} titres");
            ListSubtitle = subtitle.Length > 0 ? $"{subtitle} · {count}" : count;
            if (tracks.Count == 0 && context is not null)
                ListSubtitle = Loc.T("Spotify ne donne le contenu que des playlists que tu as créées ou rejointes. « Tout lire » marche quand même.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
        IsLoadingList = false;
    }

    public async void PlaySpotifyTrack(MusicTrack track)
    {
        try
        {
            MusicPlayer.IfCreated?.Pause(); // un seul son à la fois
            if (track.SpotifyContext is not null && track.SpotifyContext == _listContext)
                await SpotifyClient.PlayTrackAsync(track, CancellationToken.None);
            else
            {
                // Likés ou résultats : on enchaîne la liste affichée à partir du titre.
                var list = SpotifyTracks.ToList();
                var i = list.IndexOf(track);
                var from = Math.Max(0, i - 20);
                await SpotifyClient.PlayUrisAsync(list.Skip(from).Select(t => t.Id).ToList(), Math.Max(0, i - from), CancellationToken.None);
            }
            RefreshSoon();
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public async void PlayListContext()
    {
        if (_listContext is null)
        {
            if (SpotifyTracks.Count > 0)
                PlaySpotifyTrack(SpotifyTracks[0]);
            return;
        }
        try
        {
            MusicPlayer.IfCreated?.Pause();
            await SpotifyClient.PlayContextAsync(_listContext, CancellationToken.None);
            RefreshSoon();
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public async void QueueSpotifyTrack(MusicTrack track)
    {
        try
        {
            await SpotifyClient.AddToQueueAsync(track.Id, CancellationToken.None);
            SpotifyMessage = Loc.F("« {0} » ajouté à la file Spotify.", track.Title);
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    /// <summary>Joue le titre Spotify dans le lecteur intégré (via YouTube Music), sans Premium.</summary>
    public async void PlayViaYouTube(MusicTrack track)
    {
        try
        {
            var found = await YouTubeMusic.SearchAsync($"{track.Artist.Split(',')[0]} {track.Title}", CancellationToken.None);
            if (found.FirstOrDefault() is not { } yt)
            {
                SpotifyMessage = Loc.T("Introuvable sur YouTube Music.");
                return;
            }
            yt.Album = track.Album;
            yt.Year = track.Year;
            yt.CoverUrl = track.CoverUrl ?? yt.CoverUrl;
            if (Sp.IsPlaying)
                await SpotifyClient.PauseAsync(CancellationToken.None);
            MusicPlayer.Current.PlayNow(yt);
            PlayedViaYouTube?.Invoke();
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    // ===================================================================== Spotify : lecture en cours

    /// <summary>État de la lecture Spotify affiché dans la barre du bas.</summary>
    public SpotifyNowPlaying Sp { get; } = new();

    public ObservableCollection<SpotifyDevice> Devices { get; } = [];
    public ObservableCollection<MusicTrack> SpotifyQueue { get; } = [];

    private void RefreshSoon()
    {
        _pollCount = -1; // relit l'état au prochain tic
    }

    private async void SpotifyTick()
    {
        if (!SpotifyClient.IsConnected)
            return;

        // Entre deux lectures de l'API (toutes les 3 s), la position avance toute seule.
        if (_pollCount++ % 3 != 0 && _playback is { } pb)
        {
            if (pb.IsPlaying && !Sp.IsSeeking)
                Sp.SetPosition(Math.Min(pb.DurationMs, pb.ProgressMs + (DateTime.UtcNow - pb.FetchedAt).TotalMilliseconds) / 1000);
            return;
        }
        if (_polling)
            return;
        _polling = true;
        try
        {
            _playback = await SpotifyClient.GetPlaybackAsync(CancellationToken.None);
            Sp.Update(_playback);
        }
        catch (Exception ex)
        {
            if (ex is SpotifyException { Status: 401 })
                _spotifyTimer.Stop();
            SpotifyMessage = ex.Message;
        }
        finally
        {
            _polling = false;
        }
    }

    private async Task SpotifyCommandAsync(Func<CancellationToken, Task> command)
    {
        try
        {
            await command(CancellationToken.None);
            SpotifyMessage = "";
            await Task.Delay(350);
            RefreshSoon();
            SpotifyTick();
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public async void SpotifyTogglePlay()
    {
        if (Sp.IsPlaying)
        {
            Sp.IsPlaying = false;
            await SpotifyCommandAsync(SpotifyClient.PauseAsync);
        }
        else
        {
            MusicPlayer.IfCreated?.Pause();
            Sp.IsPlaying = true;
            await SpotifyCommandAsync(SpotifyClient.PlayAsync);
        }
    }

    public async void SpotifyNext() => await SpotifyCommandAsync(SpotifyClient.NextAsync);
    public async void SpotifyPrevious() => await SpotifyCommandAsync(SpotifyClient.PreviousAsync);

    public async void SpotifySeek(double seconds)
    {
        Sp.IsSeeking = false;
        await SpotifyCommandAsync(ct => SpotifyClient.SeekAsync((int)(seconds * 1000), ct));
    }

    public async void SpotifySetVolume(double percent) => await SpotifyCommandAsync(ct => SpotifyClient.VolumeAsync((int)percent, ct));

    public async void SpotifyToggleShuffle() => await SpotifyCommandAsync(ct => SpotifyClient.ShuffleAsync(!Sp.Shuffle, ct));

    public async void SpotifyCycleRepeat() => await SpotifyCommandAsync(ct => SpotifyClient.RepeatAsync(Sp.Repeat switch
    {
        "off" => "context",
        "context" => "track",
        _ => "off",
    }, ct));

    public async void SpotifyToggleLike()
    {
        if (Sp.TrackUri is not { } uri)
            return;
        try
        {
            var liked = !Sp.IsLiked;
            await SpotifyClient.SetLikedAsync(uri, liked, CancellationToken.None);
            Sp.IsLiked = liked;
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public async Task LoadDevicesAsync()
    {
        try
        {
            var devices = await SpotifyClient.GetDevicesAsync(CancellationToken.None);
            Devices.Clear();
            foreach (var d in devices)
                Devices.Add(d);
            OnPropertyChanged(nameof(HasNoDevices));
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public bool HasNoDevices => Devices.Count == 0;

    public async void TransferTo(SpotifyDevice device) =>
        await SpotifyCommandAsync(ct => SpotifyClient.TransferAsync(device.Id, true, ct));

    public async Task LoadSpotifyQueueAsync()
    {
        try
        {
            var queue = await SpotifyClient.GetQueueAsync(CancellationToken.None);
            SpotifyQueue.Clear();
            foreach (var t in queue.Take(30))
                SpotifyQueue.Add(t);
            OnPropertyChanged(nameof(HasNoSpotifyQueue));
        }
        catch (Exception ex)
        {
            SpotifyMessage = ex.Message;
        }
    }

    public bool HasNoSpotifyQueue => SpotifyQueue.Count == 0;

    public void Dispose()
    {
        _spotifyTimer.Stop();
        _spotifySearchCts?.Cancel();
        SpotifyClient.ConnectionChanged -= OnSpotifyConnectionChanged;
    }
}

/// <summary>Ce que joue Spotify en ce moment (barre du bas de l'onglet Spotify).</summary>
public sealed class SpotifyNowPlaying : ObservableObject
{
    private string? _likedCheckedFor;

    private string _title = Loc.T("Rien en cours de lecture");
    public string Title { get => _title; private set => SetProperty(ref _title, value); }

    private string _artist = Loc.T("Lance un titre ici, ou dans Spotify");
    public string Artist { get => _artist; private set => SetProperty(ref _artist, value); }

    private ImageSource? _cover;
    public ImageSource? Cover { get => _cover; private set => SetProperty(ref _cover, value); }

    private string? _coverUrl;

    public string? TrackUri { get; private set; }

    private bool _isPlaying;
    public bool IsPlaying { get => _isPlaying; set { if (SetProperty(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayGlyph)); } }
    public string PlayGlyph => IsPlaying ? "" : "";

    public bool IsSeeking { get; set; }

    private double _position;
    public double Position { get => _position; set { if (SetProperty(ref _position, value)) OnPropertyChanged(nameof(PositionText)); } }
    public string PositionText => MusicTrack.FormatTime(_position);

    public void SetPosition(double seconds)
    {
        _position = seconds;
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(PositionText));
    }

    private double _duration = 1;
    public double Duration { get => _duration; private set { if (SetProperty(ref _duration, value)) OnPropertyChanged(nameof(DurationText)); } }
    public string DurationText => MusicTrack.FormatTime(_duration);

    private double _volume = 50;
    public double Volume { get => _volume; set => SetProperty(ref _volume, value); }

    private bool _supportsVolume = true;
    public bool SupportsVolume { get => _supportsVolume; private set => SetProperty(ref _supportsVolume, value); }

    private string _device = "";
    public string Device { get => _device; private set => SetProperty(ref _device, value); }

    private string _deviceGlyph = "";
    public string DeviceGlyph { get => _deviceGlyph; private set => SetProperty(ref _deviceGlyph, value); }

    private bool _shuffle;
    public bool Shuffle { get => _shuffle; private set { if (SetProperty(ref _shuffle, value)) OnPropertyChanged(nameof(ShuffleOpacity)); } }
    public double ShuffleOpacity => Shuffle ? 1 : 0.45;

    private string _repeat = "off";
    public string Repeat
    {
        get => _repeat;
        private set
        {
            if (SetProperty(ref _repeat, value))
            {
                OnPropertyChanged(nameof(RepeatGlyph));
                OnPropertyChanged(nameof(RepeatOpacity));
            }
        }
    }
    public string RepeatGlyph => Repeat == "track" ? "" : "";
    public double RepeatOpacity => Repeat == "off" ? 0.45 : 1;

    private bool _isLiked;
    public bool IsLiked { get => _isLiked; set { if (SetProperty(ref _isLiked, value)) OnPropertyChanged(nameof(LikeGlyph)); } }
    public string LikeGlyph => IsLiked ? "" : "";

    private bool _hasTrack;
    public bool HasTrack { get => _hasTrack; private set => SetProperty(ref _hasTrack, value); }

    public void Update(SpotifyPlayback? playback)
    {
        if (playback?.Track is not { } track)
        {
            HasTrack = false;
            IsPlaying = false;
            Title = Loc.T("Rien en cours de lecture");
            Artist = Loc.T("Lance un titre ici, ou dans Spotify");
            Cover = null;
            _coverUrl = null;
            Device = "";
            TrackUri = null;
            return;
        }

        HasTrack = true;
        IsPlaying = playback.IsPlaying;
        Title = track.Title;
        Artist = track.Artist;
        if (track.CoverUrl != _coverUrl)
        {
            _coverUrl = track.CoverUrl;
            Cover = MusicTrack.Image(track.CoverUrl, 160);
        }
        Duration = Math.Max(1, playback.DurationMs / 1000.0);
        if (!IsSeeking)
            SetPosition(playback.ProgressMs / 1000.0);
        Shuffle = playback.Shuffle;
        Repeat = playback.Repeat;
        if (playback.Device is { } d)
        {
            Device = d.Name;
            DeviceGlyph = d.Glyph;
            SupportsVolume = d.SupportsVolume && d.Volume is not null;
            if (d.Volume is { } v)
                Volume = v;
        }

        TrackUri = track.Id;
        if (_likedCheckedFor != track.Id && track.Id.StartsWith("spotify:track:", StringComparison.Ordinal))
        {
            _likedCheckedFor = track.Id;
            _ = CheckLikedAsync(track.Id);
        }
    }

    private async Task CheckLikedAsync(string uri)
    {
        try
        {
            var liked = await SpotifyClient.IsLikedAsync(uri, CancellationToken.None);
            if (TrackUri == uri)
                IsLiked = liked;
        }
        catch
        {
        }
    }
}
