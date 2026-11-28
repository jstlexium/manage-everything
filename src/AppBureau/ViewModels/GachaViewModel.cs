using System.Collections.ObjectModel;
using AppBureau.Games;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Vignette d'une bannière (en cours ou à venir), avec son compte à rebours.</summary>
public sealed class GachaBannerItem(GachaBanner banner, GachaGame game) : ObservableObject
{
    private ImageSource? _image;
    private string _countdown = "";

    public GachaBanner Banner { get; } = banner;
    public GachaGame Game { get; } = game;
    public string Featured => string.Join(", ", Banner.Featured.Select(Game.Show));
    public string Title => Game.Show(Banner.Title);
    public override string ToString() => $"{Featured} · {Title}";
    public ImageSource? Image => _image ??= GameFormat.Image(Banner.ImageUrl, 640);

    public string KindText => Loc.T(Banner.IsWeapon ? Game.WeaponKind : Game.CharacterKind);

    /// <summary>« 4★ : Aalto, Youhu, Yangyang », « A : Piper Wheel, Seth Lowell ».</summary>
    public string FourStarText => Banner.FourStars.Count > 0 ? Loc.F("{0} : {1}", Game.LowRank, string.Join(", ", Banner.FourStars.Select(Game.Show))) : "";

    /// <summary>« du 12 nov. au 3 déc. », en heure locale.</summary>
    public string DatesText => Loc.F("du {0} au {1}", Day(Banner.Start), Day(Banner.End));

    public bool IsLive(DateTimeOffset now) => Banner.Start <= now;

    /// <summary>« Fin dans 4 j 21 h 03 min » ou « Dans 4 j 21 h 03 min ».</summary>
    public string Countdown
    {
        get => _countdown;
        private set => SetProperty(ref _countdown, value);
    }

    public void Tick(DateTimeOffset now) =>
        Countdown = IsLive(now)
            ? Loc.F("Fin dans {0}", GameFormat.CountdownLong(Banner.End - now))
            : Loc.F("Dans {0}", GameFormat.CountdownLong(Banner.Start - now));

    private static string Day(DateTimeOffset at) => at.ToLocalTime().ToString(Loc.IsEnglish ? "MMM d" : "d MMM", Loc.Culture);
}

/// <summary>
/// Jeu gacha (Wuthering Waves, ZZZ) : version en cours, bannières en cours et à venir (wiki communautaire, relu toutes les heures).
/// </summary>
public sealed class GachaViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private CancellationTokenSource? _cts;
    private GachaSchedule? _schedule;
    private bool _started;
    private bool _isLoading;
    private string _message = "";
    private string _summary = "";
    private string _versionEndsIn = "";
    private ImageSource? _versionImage;

    public GachaViewModel(GachaGame game)
    {
        Game = game;
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
    }

    public GachaGame Game { get; }
    public string NotAnnouncedText => Loc.T(Game.NotAnnounced);
    public string SourceText => Loc.T(Game.Source);

    public ObservableCollection<GachaBannerItem> Current { get; } = [];
    public ObservableCollection<GachaBannerItem> Upcoming { get; } = [];

    public bool HasSchedule => _schedule is not null;
    public bool HasNoSchedule => _schedule is null;
    public bool HasUpcoming => Upcoming.Count > 0;
    public bool HasNoUpcoming => _schedule is not null && Upcoming.Count == 0;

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

    /// <summary>Ligne courte pour la liste des jeux.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>« VERSION 3.8 · PHASE 1 ».</summary>
    public string VersionText
    {
        get
        {
            if (_schedule?.Version is not { } v)
                return Loc.T("VERSION");
            var phase = Phase(v);
            return phase > 0 ? Loc.F("VERSION {0} · PHASE {1}", v.Number, phase) : Loc.F("VERSION {0}", v.Number);
        }
    }

    public string VersionTitle => _schedule?.Version?.Title is { } title ? Game.Show(title) : "";

    /// <summary>« Fin de la version dans 22 j 10 h 03 min ».</summary>
    public string VersionEndsIn
    {
        get => _versionEndsIn;
        private set => SetProperty(ref _versionEndsIn, value);
    }

    /// <summary>« Version 4.0 attendue vers le 21 déc. » (début estimé = fin de la version en cours).</summary>
    public string NextVersionText => _schedule?.Version is { Next: { } next } v
        ? Loc.F("Prochaine version : {0}, attendue {1}", next, GameFormat.When(v.End))
        : "";

    public ImageSource? VersionImage
    {
        get => _versionImage;
        private set => SetProperty(ref _versionImage, value);
    }

    public string FetchedText => _schedule is null ? "" : Loc.F("Lu le {0}", _schedule.FetchedAt.ToLocalTime().ToString("g", Loc.Culture));

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        if (Game.LoadCached() is { } cached)
            Show(cached);
        _timer.Start();
        // Le wiki change peu : on ne relit que si le cache a plus d'une heure.
        if (_schedule is null || _schedule.FetchedAt < DateTimeOffset.UtcNow.AddHours(-1))
            Refresh();
    }

    public void Refresh() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var schedule = await Game.FetchAsync(cts.Token);
            if (cts.IsCancellationRequested)
                return;
            Message = schedule.Banners.Count == 0 ? Loc.T("Aucune bannière trouvée sur le wiki pour l'instant.") : "";
            Show(schedule);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Message = _schedule is not null
                ? Loc.F("Bannières enregistrées affichées (wiki injoignable : {0})", ex.Message.TrimEnd('.'))
                : Loc.F("Bannières indisponibles : {0}", ex.Message);
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
        }
    }

    private void Show(GachaSchedule schedule)
    {
        _schedule = schedule;
        var now = DateTimeOffset.UtcNow;
        Current.Clear();
        Upcoming.Clear();
        foreach (var banner in schedule.Banners.Where(b => b.End > now))
            (banner.Start <= now ? Current : Upcoming).Add(new GachaBannerItem(banner, Game));
        VersionImage = GameFormat.Image(schedule.Version?.ImageUrl, 1200);
        foreach (var name in new[] { nameof(HasSchedule), nameof(HasNoSchedule), nameof(HasUpcoming), nameof(HasNoUpcoming),
                     nameof(VersionText), nameof(VersionTitle), nameof(NextVersionText), nameof(FetchedText) })
            OnPropertyChanged(name);
        Tick();
    }

    /// <summary>Phase de la version : rang de la date de début des bannières en cours parmi celles de la version.</summary>
    private int Phase(GachaVersion version)
    {
        var now = DateTimeOffset.UtcNow;
        var starts = _schedule!.Banners.Where(b => b.Version == version.Number).Select(b => b.Start.Date).Distinct().Order().ToList();
        var current = _schedule.Banners.Where(b => b.Version == version.Number && b.Start <= now && b.End > now)
            .Select(b => b.Start.Date).DefaultIfEmpty().Max();
        // Les bannières de phase 1 terminées ne sont plus lues : la phase 1 commence avec la version.
        if (!starts.Contains(version.Start.Date))
            starts.Insert(0, version.Start.Date);
        return starts.IndexOf(current) + 1;
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in Current.Concat(Upcoming))
            item.Tick(now);

        // Une bannière a changé de phase (début ou fin) : on reclasse, et on relit le wiki pour la suite.
        if (Current.Any(b => b.Banner.End <= now) || Upcoming.Any(b => b.Banner.Start <= now))
        {
            Show(_schedule!);
            if (!_isLoading)
                Refresh();
            return;
        }

        if (_schedule?.Version is { } v)
            VersionEndsIn = v.End > now ? Loc.F("Fin de la version dans {0}", GameFormat.CountdownLong(v.End - now)) : "";

        var main = Current.FirstOrDefault(b => !b.Banner.IsWeapon);
        Summary = main is null ? "" : Loc.F("{0} · {1}", main.Featured, GameFormat.Countdown(main.Banner.End - now));
    }

    public void Dispose()
    {
        _timer.Stop();
        _cts?.Cancel();
    }
}
