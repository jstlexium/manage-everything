using System.Collections.ObjectModel;
using AppBureau.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace AppBureau.Music;

/// <summary>Un téléchargement définitif (dans le dossier Musique), en cours ou fini.</summary>
public sealed class DownloadItem(MusicTrack track) : ObservableObject
{
    public MusicTrack Track { get; } = track;

    private double _progress;
    public double Progress { get => _progress; set => SetProperty(ref _progress, value); }

    private string _state = Loc.T("En attente…");
    public string State { get => _state; set => SetProperty(ref _state, value); }

    private bool _isRunning = true;
    public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }

    public string? FilePath { get; set; }
}

/// <summary>
/// Le lecteur intégré, unique pour toute l'app : il continue de jouer quand on change de page ou que la
/// fenêtre est rangée dans la zone de notification. Titres YouTube Music lus en direct (flux donné par
/// yt-dlp) ou depuis le cache quand ils ont été préchargés ; fichiers téléchargés lus tels quels.
/// Les touches multimédia et l'encart média de Windows passent par les contrôles système du MediaPlayer.
/// </summary>
public sealed class MusicPlayer : ObservableObject, IDisposable
{
    private static MusicPlayer? _current;

    /// <summary>Le lecteur (créé au premier appel, sur le fil de l'interface).</summary>
    public static MusicPlayer Current
    {
        get
        {
            if (_current is null)
            {
                _current = new MusicPlayer();
                Created?.Invoke(_current);
            }
            return _current;
        }
    }

    /// <summary>Le lecteur vient d'être créé (le menu s'y abonne pour son badge).</summary>
    public static event Action<MusicPlayer>? Created;

    /// <summary>Le lecteur existe déjà (sans le créer).</summary>
    public static MusicPlayer? IfCreated => _current;

    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Media, AutoPlay = true };
    private readonly DispatcherQueueTimer _clock;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _prefetchCts;
    private readonly HashSet<string> _radioSeeds = [];
    private bool _retriedStream;
    private string? _fetchingId;

    /// <summary>« Chargement du titre… 42 % » pendant que yt-dlp récupère le titre en cours.</summary>
    private void UpdateFetchStatus()
    {
        if (_fetchingId is null)
            return;
        Status = YtDlp.FetchProgress(_fetchingId) is { } p and > 0
            ? Loc.F("Chargement du titre… {0:0} %", p * 100)
            : Loc.T("Chargement du titre…");
    }

    private MusicPlayer()
    {
        _player.Volume = Math.Clamp(MusicSettings.Current.Volume, 0, 1);
        _player.CommandManager.IsEnabled = true;
        _player.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _player.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _player.CommandManager.NextReceived += (_, e) => { e.Handled = true; Ui(() => Next()); };
        _player.CommandManager.PreviousReceived += (_, e) => { e.Handled = true; Ui(() => Previous()); };
        _player.MediaEnded += (_, _) => Ui(OnEnded);
        _player.MediaFailed += (_, e) => Ui(() => OnFailed(e.ErrorMessage is { Length: > 0 } m ? m : $"{e.Error} (0x{e.ExtendedErrorCode?.HResult ?? 0:X8})"));
        _player.PlaybackSession.PlaybackStateChanged += (s, _) => Ui(() =>
        {
            IsPlaying = s.PlaybackState == MediaPlaybackState.Playing;
            if (s.PlaybackState == MediaPlaybackState.Playing)
                IsLoading = false;
        });
        _player.PlaybackSession.NaturalDurationChanged += (s, _) => Ui(() =>
        {
            if (s.NaturalDuration.TotalSeconds > 0)
                Duration = s.NaturalDuration.TotalSeconds;
        });

        _clock = _ui.CreateTimer();
        _clock.Interval = TimeSpan.FromMilliseconds(400);
        _clock.Tick += (_, _) =>
        {
            if (!_seeking)
                SetProperty(ref _position, _player.PlaybackSession.Position.TotalSeconds, nameof(Position));
            OnPropertyChanged(nameof(PositionText));
            if (_fetchingId is not null)
                UpdateFetchStatus();
        };
        _clock.Start();
    }

    /// <summary>Changement de titre (le menu affiche une note quand ça joue).</summary>
    public event Action? NowPlayingChanged;

    // ===================================================================== état

    public ObservableCollection<MusicTrack> Queue { get; } = [];

    public ObservableCollection<DownloadItem> Downloads { get; } = [];

    private int _index = -1;
    public int Index
    {
        get => _index;
        private set
        {
            if (SetProperty(ref _index, value))
            {
                OnPropertyChanged(nameof(HasNext));
                OnPropertyChanged(nameof(HasNoUpNext));
                OnPropertyChanged(nameof(UpNext));
            }
        }
    }

    public MusicTrack? Track => Index >= 0 && Index < Queue.Count ? Queue[Index] : null;

    public bool HasTrack => Track is not null;
    public bool HasNext => Index + 1 < Queue.Count;

    /// <summary>Titres à venir (pour le panneau « File d'attente »).</summary>
    public IReadOnlyList<MusicTrack> UpNext => Queue.Skip(Index + 1).ToList();

    public bool HasNoUpNext => !HasNext;

    private string _title = "";
    public string Title { get => _title; private set => SetProperty(ref _title, value); }

    private string _artist = "";
    public string Artist { get => _artist; private set => SetProperty(ref _artist, value); }

    private string _details = "";
    /// <summary>Album · année · d'où viennent les infos.</summary>
    public string Details { get => _details; private set => SetProperty(ref _details, value); }

    private ImageSource? _cover;
    public ImageSource? Cover { get => _cover; private set => SetProperty(ref _cover, value); }

    private bool _isPlaying;
    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetProperty(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayGlyph));
                NowPlayingChanged?.Invoke();
            }
        }
    }

    public string PlayGlyph => IsPlaying ? "" : "";

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }

    private string _status = "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    private double _position;
    private bool _seeking;
    public double Position
    {
        get => _position;
        set
        {
            if (Math.Abs(value - _position) < 0.25)
                return;
            _position = value;
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(PositionText));
        }
    }

    public string PositionText => MusicTrack.FormatTime(_position);

    private double _duration;
    public double Duration
    {
        get => _duration;
        private set
        {
            if (SetProperty(ref _duration, value))
                OnPropertyChanged(nameof(DurationText));
        }
    }

    public string DurationText => MusicTrack.FormatTime(_duration);

    /// <summary>Volume du lecteur, 0–100.</summary>
    public double Volume
    {
        get => Math.Round(_player.Volume * 100);
        set
        {
            var v = Math.Clamp(value / 100, 0, 1);
            if (Math.Abs(v - _player.Volume) < 0.001)
                return;
            _player.Volume = v;
            MusicSettings.Current.Volume = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    public string VolumeGlyph => _player.Volume switch { 0 => "", < 0.34 => "", < 0.67 => "", _ => "" };

    private bool _repeatOne;
    public bool RepeatOne { get => _repeatOne; set => SetProperty(ref _repeatOne, value); }

    // ===================================================================== commandes

    /// <summary>Remplace la file par <paramref name="tracks"/> et joue le titre n° <paramref name="start"/>.</summary>
    public void PlayList(IReadOnlyList<MusicTrack> tracks, int start)
    {
        if (tracks.Count == 0)
            return;
        Queue.Clear();
        _radioSeeds.Clear();
        foreach (var t in tracks)
            Queue.Add(t);
        Load(Math.Clamp(start, 0, Queue.Count - 1));
    }

    /// <summary>Joue un titre tout de suite ; la radio YouTube Music prend la suite.</summary>
    public void PlayNow(MusicTrack track) => PlayList([track], 0);

    /// <summary>Insère le titre juste après celui en cours.</summary>
    public void PlayNext(MusicTrack track)
    {
        if (Track is null)
        {
            PlayNow(track);
            return;
        }
        Queue.Insert(Index + 1, track);
        OnQueueChanged();
    }

    public void AddToQueue(MusicTrack track)
    {
        if (Track is null)
        {
            PlayNow(track);
            return;
        }
        Queue.Add(track);
        OnQueueChanged();
    }

    public void RemoveFromQueue(MusicTrack track)
    {
        var i = Queue.IndexOf(track);
        if (i < 0 || i == Index)
            return;
        Queue.RemoveAt(i);
        if (i < Index)
            Index--;
        OnQueueChanged();
    }

    /// <summary>Vide les titres à venir (le titre en cours continue).</summary>
    public void ClearUpNext()
    {
        while (Queue.Count > Index + 1)
            Queue.RemoveAt(Queue.Count - 1);
        _radioSeeds.Clear();
        if (Track is { } t)
            _radioSeeds.Add(t.Id); // pas de radio automatique tout de suite après avoir vidé
        OnQueueChanged();
    }

    public void PlayAt(MusicTrack track)
    {
        var i = Queue.IndexOf(track);
        if (i >= 0)
            Load(i);
    }

    public void TogglePlay()
    {
        if (Track is null)
            return;
        if (_player.Source is null)
            Load(Index);
        else if (IsPlaying)
            _player.Pause();
        else
            _player.Play();
    }

    public void Pause() => _player.Pause();

    public void Next()
    {
        if (HasNext)
            Load(Index + 1);
        else if (Track is { IsYouTube: true } t && MusicSettings.Current.AutoRadio)
            _ = ExtendWithRadioAsync(t, playWhenReady: true);
    }

    public void Previous()
    {
        // Comme partout : après 4 s, « précédent » revient au début du titre.
        if (_player.PlaybackSession.Position.TotalSeconds > 4 || Index <= 0)
            _player.PlaybackSession.Position = TimeSpan.Zero;
        else
            Load(Index - 1);
    }

    public void BeginSeek() => _seeking = true;

    public void EndSeek(double seconds)
    {
        _seeking = false;
        _position = -1;
        Position = seconds;
    }

    // ===================================================================== chargement

    private async void Load(int index)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;

        Index = index;
        var track = Queue[index];
        _retriedStream = false;
        ShowTrack(track);
        OnPropertyChanged(nameof(Track));
        OnPropertyChanged(nameof(HasTrack));
        IsLoading = true;
        Status = "";
        Duration = track.DurationSeconds;
        _position = 0;
        OnPropertyChanged(nameof(Position));
        NowPlayingChanged?.Invoke();

        try
        {
            var item = await CreateItemAsync(track, ct);
            if (ct.IsCancellationRequested)
                return;
            _player.Source = item;
            _player.Play();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested)
                return;
            IsLoading = false;
            Status = ex.Message;
            return;
        }

        OnQueueChanged();
        _ = EnrichAsync(track, ct);
    }

    private async Task<MediaPlaybackItem> CreateItemAsync(MusicTrack track, CancellationToken ct)
    {
        StorageFile file;
        if (track.Source == TrackSource.Local)
        {
            file = await StorageFile.GetFileFromPathAsync(track.Id);
        }
        else
        {
            // Titre préchargé : immédiat. Sinon yt-dlp le récupère d'abord (quelques secondes, % affiché).
            if (YtDlp.CachedFile(track.Id) is null && !YtDlp.IsReady)
                throw new InvalidOperationException(Loc.T("Installe yt-dlp pour écouter (bouton en haut de la page)."));
            _fetchingId = YtDlp.CachedFile(track.Id) is null ? track.Id : null;
            UpdateFetchStatus();
            try
            {
                file = await StorageFile.GetFileFromPathAsync(await YtDlp.FetchAsync(track.Id, ct));
            }
            finally
            {
                if (_fetchingId == track.Id)
                {
                    _fetchingId = null;
                    Status = "";
                }
            }
        }
        var source = MediaSource.CreateFromStorageFile(file);

        var item = new MediaPlaybackItem(source);
        var props = item.GetDisplayProperties();
        props.Type = MediaPlaybackType.Music;
        props.MusicProperties.Title = track.Title;
        props.MusicProperties.Artist = track.Artist;
        props.MusicProperties.AlbumTitle = track.Album;
        var cover = MusicTrack.BigThumbnail(track.CoverUrl);
        if (cover is not null && Uri.TryCreate(cover, UriKind.Absolute, out var coverUri))
            props.Thumbnail = RandomAccessStreamReference.CreateFromUri(coverUri);
        else if (track.Source == TrackSource.Local && file is not null)
        {
            var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 300);
            if (thumb is not null && thumb.Type == ThumbnailType.Image)
                props.Thumbnail = RandomAccessStreamReference.CreateFromStream(thumb);
        }
        item.ApplyDisplayProperties(props);
        return item;
    }

    private void ShowTrack(MusicTrack track)
    {
        Title = track.Title;
        Artist = track.Artist;
        Details = string.Join(" · ", new[] { track.Album, track.Year }.Where(s => s.Length > 0));
        Cover = track.Source == TrackSource.Local ? track.Cover : MusicTrack.Image(MusicTrack.BigThumbnail(track.CoverUrl), 240);
    }

    /// <summary>Pochette HD, album et année trouvés sur Spotify (en complément de YouTube Music).</summary>
    private async Task EnrichAsync(MusicTrack track, CancellationToken ct)
    {
        if (track.Source != TrackSource.YouTube || !SpotifyClient.IsConnected || !MusicSettings.Current.SpotifyMetadata)
            return;
        try
        {
            if (await SpotifyClient.MatchAsync(track, ct) is not { } match || ct.IsCancellationRequested || Track != track)
                return;
            if (track.Album.Length == 0) track.Album = match.Album;
            if (track.Year.Length == 0) track.Year = match.Year;
            if (match.CoverUrl is not null) track.CoverUrl = match.CoverUrl;
            ShowTrack(track);
            Details = string.Join(" · ", new[] { track.Album, track.Year, Loc.T("infos Spotify") }.Where(s => s.Length > 0));

            if (_player.Source is MediaPlaybackItem item)
            {
                var props = item.GetDisplayProperties();
                props.MusicProperties.AlbumTitle = track.Album;
                if (match.CoverUrl is not null)
                    props.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri(match.CoverUrl));
                item.ApplyDisplayProperties(props);
            }
        }
        catch
        {
            // Métadonnées en plus : sans elles, on garde celles de YouTube Music.
        }
    }

    private void OnEnded()
    {
        if (RepeatOne)
        {
            _player.PlaybackSession.Position = TimeSpan.Zero;
            _player.Play();
        }
        else
        {
            Next();
        }
    }

    private async void OnFailed(string message)
    {
        if (Track is not { } track)
            return;
        // Fichier de cache abîmé : on le supprime et on le récupère à nouveau, une fois.
        if (track.Source == TrackSource.YouTube && !_retriedStream)
        {
            _retriedStream = true;
            try
            {
                var ct = _loadCts?.Token ?? CancellationToken.None;
                YtDlp.ForgetCached(track.Id);
                var item = await CreateItemAsync(track, ct);
                if (!ct.IsCancellationRequested && Track == track)
                {
                    _player.Source = item;
                    _player.Play();
                    return;
                }
            }
            catch
            {
            }
        }
        IsLoading = false;
        Status = Loc.T("Lecture impossible : ") + (message.Length > 0 ? message : Loc.T("format non reconnu par le lecteur de Windows"));
        if (HasNext)
        {
            await Task.Delay(1500);
            if (Track == track)
                Next();
        }
    }

    // ===================================================================== file, radio, préchargement

    private void OnQueueChanged()
    {
        OnPropertyChanged(nameof(HasNext));
                OnPropertyChanged(nameof(HasNoUpNext));
        OnPropertyChanged(nameof(UpNext));

        if (Track is { IsYouTube: true } t && MusicSettings.Current.AutoRadio && Queue.Count - Index <= 3)
            _ = ExtendWithRadioAsync(t, playWhenReady: false);
        StartPrefetch();
    }

    /// <summary>Ajoute la radio YouTube Music du titre à la fin de la file (une fois par titre).</summary>
    private async Task ExtendWithRadioAsync(MusicTrack seed, bool playWhenReady)
    {
        if (!_radioSeeds.Add(seed.Id))
        {
            if (playWhenReady && HasNext)
                Load(Index + 1);
            return;
        }
        try
        {
            var radio = await YouTubeMusic.RadioAsync(seed.Id, CancellationToken.None);
            var known = Queue.Select(q => q.Id).ToHashSet();
            var added = 0;
            foreach (var t in radio.Where(t => !known.Contains(t.Id)).Take(25))
            {
                Queue.Add(t);
                added++;
            }
            OnPropertyChanged(nameof(HasNext));
                OnPropertyChanged(nameof(HasNoUpNext));
            OnPropertyChanged(nameof(UpNext));
            StartPrefetch();
            if (playWhenReady && added > 0 && Track == seed)
                Load(Index + 1);
        }
        catch
        {
            _radioSeeds.Remove(seed.Id);
        }
    }

    /// <summary>Copie en cache les N titres suivants, un à la fois, pour enchaîner sans attente.</summary>
    /// <remarks>
    /// Un seul préchargement à la fois. Changer de titre ou rallonger la file met juste à jour la liste
    /// visée : le téléchargement en cours n'est interrompu que si son titre n'en fait plus partie.
    /// </remarks>
    private void StartPrefetch()
    {
        var count = Math.Clamp(MusicSettings.Current.PrefetchCount, 0, 10);
        _prefetchTargets = count == 0 || !YtDlp.IsReady || Index < 0
            ? []
            : Queue.Skip(Index + 1).Where(t => t.IsYouTube).Take(count).Select(t => t.Id).ToList();

        if (_prefetchingId is not null && !_prefetchTargets.Contains(_prefetchingId))
            _prefetchCts?.Cancel();
        if (!_prefetchRunning && _prefetchTargets.Count > 0)
            _ = PrefetchLoopAsync();
    }

    private List<string> _prefetchTargets = [];
    private readonly HashSet<string> _prefetchFailed = [];
    private string? _prefetchingId;
    private bool _prefetchRunning;

    private async Task PrefetchLoopAsync()
    {
        _prefetchRunning = true;
        try
        {
            while (_prefetchTargets.FirstOrDefault(id => !_prefetchFailed.Contains(id) && YtDlp.CachedFile(id) is null) is { } id)
            {
                _prefetchingId = id;
                var cts = _prefetchCts = new CancellationTokenSource();
                try
                {
                    await YtDlp.FetchAsync(id, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Plus dans les titres suivants : on passe à la liste à jour.
                }
                catch
                {
                    _prefetchFailed.Add(id);
                }
            }
            var keep = Queue.Skip(Math.Max(0, Index - 1)).Take(_prefetchTargets.Count + 2).Select(t => t.Id).ToList();
            var limit = (long)Math.Max(100, MusicSettings.Current.CacheLimitMb) * 1024 * 1024;
            await Task.Run(() => YtDlp.TrimCache(limit, keep));
        }
        finally
        {
            _prefetchingId = null;
            _prefetchRunning = false;
        }
    }

    // ===================================================================== téléchargements

    public void Download(MusicTrack track)
    {
        if (track.Source != TrackSource.YouTube || Downloads.Any(d => d.Track.Id == track.Id && (d.IsRunning || d.FilePath is not null)))
            return;
        var item = new DownloadItem(track);
        Downloads.Insert(0, item);
        _ = RunDownloadAsync(item);
    }

    private readonly SemaphoreSlim _downloadSlots = new(2, 2);

    private async Task RunDownloadAsync(DownloadItem item)
    {
        await _downloadSlots.WaitAsync();
        try
        {
            item.State = Loc.T("Téléchargement…");
            var progress = new Progress<double>(p =>
            {
                item.Progress = p * 100;
                item.State = Loc.F("Téléchargement… {0:0} %", p * 100);
            });
            item.FilePath = await YtDlp.DownloadAsync(item.Track, MusicSettings.Current.DownloadFolder, progress, CancellationToken.None);
            item.Progress = 100;
            item.State = Loc.T("Téléchargé");
            DownloadFinished?.Invoke();
        }
        catch (Exception ex)
        {
            item.State = ex.Message;
        }
        finally
        {
            item.IsRunning = false;
            _downloadSlots.Release();
        }
    }

    /// <summary>Un téléchargement vient de finir (la liste des fichiers se relit).</summary>
    public event Action? DownloadFinished;

    /// <summary>Fichiers audio du dossier de téléchargement, avec leurs tags et pochettes.</summary>
    public static async Task<IReadOnlyList<MusicTrack>> ScanDownloadsAsync()
    {
        var folder = MusicSettings.Current.DownloadFolder;
        if (!Directory.Exists(folder))
            return [];
        string[] extensions = [".m4a", ".mp3", ".opus", ".webm", ".flac", ".ogg", ".wav", ".aac"];
        var paths = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(p => extensions.Contains(Path.GetExtension(p).ToLowerInvariant()))
            .OrderByDescending(File.GetCreationTimeUtc)
            .Take(500)
            .ToList();

        var tracks = new List<MusicTrack>();
        foreach (var path in paths)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var props = await file.Properties.GetMusicPropertiesAsync();
                var name = Path.GetFileNameWithoutExtension(path);
                var dash = name.IndexOf(" - ", StringComparison.Ordinal);
                var track = new MusicTrack
                {
                    Source = TrackSource.Local,
                    Id = path,
                    Title = props.Title is { Length: > 0 } t ? t : dash > 0 ? name[(dash + 3)..] : name,
                    Artist = props.Artist is { Length: > 0 } a ? a : dash > 0 ? name[..dash] : "",
                    Album = props.Album ?? "",
                    Year = props.Year > 0 ? props.Year.ToString() : "",
                    DurationSeconds = (int)props.Duration.TotalSeconds,
                };
                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 96);
                if (thumb is not null && thumb.Type == ThumbnailType.Image)
                {
                    var image = new BitmapImage();
                    await image.SetSourceAsync(thumb);
                    track.SetCover(image);
                }
                tracks.Add(track);
            }
            catch
            {
                // Fichier en cours d'écriture ou illisible : ignoré.
            }
        }
        return tracks;
    }

    // ===================================================================== divers

    private void Ui(Action action)
    {
        if (_ui.HasThreadAccess)
            action();
        else
            _ui.TryEnqueue(() => action());
    }

    public void SaveSettings() => MusicSettings.Current.Save();

    public void Dispose()
    {
        _loadCts?.Cancel();
        _prefetchCts?.Cancel();
        _clock.Stop();
        MusicSettings.Current.Save();
        _player.Dispose();
        _current = null;
    }
}
