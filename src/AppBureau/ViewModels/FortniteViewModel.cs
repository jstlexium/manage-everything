using System.Globalization;
using AppBureau.Games;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>
/// Boutique Fortnite : chargée à l'ouverture (cache du jour), puis rechargée toute seule au changement
/// de boutique (00:00 UTC) tant que la page est ouverte.
/// </summary>
public sealed class FortniteViewModel : ObservableObject, IDisposable
{
    private static readonly CompareInfo Compare = CultureInfo.GetCultureInfo("fr-FR").CompareInfo;

    private readonly DispatcherQueueTimer _timer;
    private CancellationTokenSource? _cts;
    private FortniteShop? _shop;
    private ImageSource? _vbuckIcon;
    private DateTimeOffset _nextReset;
    private DateTimeOffset _retryAt = DateTimeOffset.MaxValue;
    private bool _started;
    private bool _isLoading;
    private string _status = "";
    private string _search = "";
    private int _kindIndex;
    private List<ShopSection> _sections = [];

    public FortniteViewModel()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
        FortniteTrackerViewModel.EpicConnectionChanged += OnEpicChanged;
    }

    // ---- V-Bucks du compte Epic connecté (relus chaque minute tant que la page est ouverte) ----
    private bool _hasEpic = EpicAccountService.IsConnected;
    private int? _vbucks;
    private string _vbucksStatus = "";
    private DateTimeOffset _vbucksAt = DateTimeOffset.MaxValue;
    private bool _vbucksLoading;

    public ImageSource? VbuckIcon => _vbuckIcon;

    /// <summary>Compte Epic connecté : la boutique montre le solde.</summary>
    public bool HasEpic
    {
        get => _hasEpic;
        private set
        {
            if (SetProperty(ref _hasEpic, value))
                OnPropertyChanged(nameof(NeedsEpic));
        }
    }

    public bool NeedsEpic => !_hasEpic;

    public string VbucksText => _vbucks is { } v ? GameFormat.Price(v) : "…";

    /// <summary>« Solde lu à 14:02 », ou l'erreur d'Epic.</summary>
    public string VbucksStatus
    {
        get => _vbucksStatus;
        private set => SetProperty(ref _vbucksStatus, value);
    }

    private void OnEpicChanged()
    {
        HasEpic = EpicAccountService.IsConnected;
        _vbucks = null;
        OnPropertyChanged(nameof(VbucksText));
        VbucksStatus = "";
        _ = LoadVbucksAsync();
    }

    private async Task LoadVbucksAsync()
    {
        HasEpic = EpicAccountService.IsConnected;
        if (!_hasEpic || _vbucksLoading)
            return;
        _vbucksLoading = true;
        _vbucksAt = DateTimeOffset.UtcNow.AddMinutes(1);
        try
        {
            _vbucks = await EpicAccountService.GetVbucksAsync(CancellationToken.None);
            OnPropertyChanged(nameof(VbucksText));
            VbucksStatus = Loc.F("Solde lu à {0}", DateTime.Now.ToString("t", Loc.Culture));
        }
        catch (Exception ex)
        {
            VbucksStatus = ex.Message;
            HasEpic = EpicAccountService.IsConnected;
        }
        finally
        {
            _vbucksLoading = false;
        }
    }

    /// <summary>Les rubriques ont changé (la page recharge sa source groupée).</summary>
    public event Action? SectionsChanged;

    public List<ShopSection> Sections => _sections;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private string _summary = "";

    /// <summary>Ligne courte pour la liste des jeux (« Boutique · 6 h 20 min »).</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    private string _resetIn = "";
    private string _resetAt = "";

    /// <summary>Temps restant avant la prochaine boutique, à la seconde (grand chiffre).</summary>
    public string ResetIn
    {
        get => _resetIn;
        private set => SetProperty(ref _resetIn, value);
    }

    /// <summary>Quand elle change, en heure locale (« demain à 01:00 · 00:00 UTC »).</summary>
    public string ResetAt
    {
        get => _resetAt;
        private set => SetProperty(ref _resetAt, value);
    }

    public bool IsEmpty => !_isLoading && _sections.Count == 0;

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
                Rebuild();
        }
    }

    /// <summary>0 tout, 1 cosmétiques, 2 pistes musicales, 3 instruments, 4 véhicules.</summary>
    public int KindIndex
    {
        get => _kindIndex;
        set
        {
            if (SetProperty(ref _kindIndex, value))
                Rebuild();
        }
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        _timer.Start();
        _ = LoadAsync(force: false);
        _ = LoadVbucksAsync();
    }

    public void Refresh()
    {
        _ = LoadAsync(force: true);
        _ = LoadVbucksAsync();
    }

    private async Task LoadAsync(bool force)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        OnPropertyChanged(nameof(IsEmpty));
        Status = Loc.T("Chargement de la boutique…");
        try
        {
            var shop = await FortniteShopService.GetAsync(Loc.IsEnglish ? "en" : "fr", force, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _shop = shop;
            _vbuckIcon = GameFormat.Image(shop.VbuckIcon, 32);
            OnPropertyChanged(nameof(VbuckIcon));
            _nextReset = FortniteShopService.NextReset(DateTimeOffset.UtcNow);

            // Juste après minuit, l'API peut encore servir la boutique de la veille : on réessaie dans 2 minutes.
            // Ensuite relecture toutes les heures : l'API complète la boutique du jour après coup (objets des packs).
            var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
            _retryAt = DateTimeOffset.UtcNow + (shop.Date < today ? TimeSpan.FromMinutes(2) : FortniteShopService.CacheLifetime);

            var day = shop.Date.ToLocalTime().ToString(Loc.IsEnglish ? "dddd, MMMM d" : "dddd d MMMM", Loc.Culture);
            Status = shop.FromCache && shop.Date < today
                ? Loc.F("Hors ligne : boutique du {0}", day)
                : Loc.Plural(shop.Offers.Count, "{0} offre", "{0} offres");
            Rebuild();
            FortniteFavorites.Notify(shop);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                Status = Loc.F("Boutique indisponible : {0}", ex.Message);
                _retryAt = DateTimeOffset.UtcNow.AddMinutes(2);
            }
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    private void Rebuild()
    {
        var offers = _shop?.Offers ?? [];
        var query = _search.Trim();
        var kind = _kindIndex switch
        {
            1 => FortniteKind.Cosmetic,
            2 => FortniteKind.Track,
            3 => FortniteKind.Instrument,
            4 => FortniteKind.Vehicle,
            _ => (FortniteKind?)null,
        };

        _sections = offers
            .Where(o => kind is null || o.Kind == kind)
            .Where(o => query.Length == 0 || query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
                Compare.IndexOf($"{o.Name} {o.Type} {o.Section}", word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
            .GroupBy(o => o.Section)
            .OrderByDescending(g => g.Max(o => o.SectionRank))
            .Select(g => new ShopSection(g.Key, g
                .OrderByDescending(o => o.SortPriority)
                .ThenByDescending(o => o.FinalPrice)
                .Select(o => new ShopOfferItem(o, _vbuckIcon))
                .ToList()))
            .ToList();

        OnPropertyChanged(nameof(Sections));
        OnPropertyChanged(nameof(IsEmpty));
        SectionsChanged?.Invoke();
        RefreshFavorites();
    }

    // ---- Favoris (« Tracker un skin ») ----
    private string _favoritesText = "";

    /// <summary>Favoris en vente aujourd'hui (« Renegade Raider · 1 200 V-Bucks »), vide sinon.</summary>
    public string FavoritesText
    {
        get => _favoritesText;
        private set
        {
            if (SetProperty(ref _favoritesText, value))
                OnPropertyChanged(nameof(HasFavorites));
        }
    }

    public bool HasFavorites => _favoritesText.Length > 0;

    public string TrackText => Loc.F("Tracker un skin ({0})", FortniteFavorites.All().Count);

    /// <summary>Relu après un changement de favoris.</summary>
    public void RefreshFavorites()
    {
        FavoritesText = _shop is null ? "" : string.Join(", ",
            FortniteFavorites.InShop(_shop).Select(o => $"{o.Name} · {GameFormat.Price(o.FinalPrice)} V-Bucks"));
        OnPropertyChanged(nameof(TrackText));
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        Summary = _shop is null ? "" : Loc.F("Boutique · {0}", GameFormat.Countdown(_nextReset - now));
        ResetIn = _shop is null ? "…" : GameFormat.CountdownLong(_nextReset - now);
        ResetAt = _shop is null ? "" : Loc.F("Réinitialisation {0} (00:00 UTC)", GameFormat.When(_nextReset));
        if (_hasEpic && now >= _vbucksAt)
            _ = LoadVbucksAsync();
        if (_isLoading)
            return;

        if (_shop is not null && now >= _nextReset)
        {
            // Minuit UTC : la boutique a changé.
            _nextReset = FortniteShopService.NextReset(now);
            _ = LoadAsync(force: true);
        }
        else if (now >= _retryAt)
        {
            _retryAt = DateTimeOffset.MaxValue;
            _ = LoadAsync(force: true);
        }
    }

    public void Dispose()
    {
        FortniteTrackerViewModel.EpicConnectionChanged -= OnEpicChanged;
        _timer.Stop();
        _cts?.Cancel();
    }
}
