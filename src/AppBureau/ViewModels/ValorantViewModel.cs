using System.Collections.ObjectModel;
using System.Diagnostics;
using AppBureau.Games;
using Microsoft.UI.Dispatching;

namespace AppBureau.ViewModels;

/// <summary>Un compte Valorant déjà vu (sa dernière boutique est gardée).</summary>
public sealed class ValorantAccountItem(ValorantStorefront store, bool isLive, bool canSwitch)
{
    public ValorantStorefront Store { get; } = store;
    public string Puuid => Store.Puuid;
    public bool IsLive { get; } = isLive;

    /// <summary>Sa session est gardée : le choisir rebascule le Riot Client dessus.</summary>
    public bool CanSwitch { get; } = canSwitch;

    public string Name => string.IsNullOrEmpty(Store.Player) ? Loc.T("Compte Riot") : Store.Player;
    public override string ToString() => Name;

    // ---- Carte du sélecteur de comptes ----

    /// <summary>Pseudo sans le tag (« Obsession »).</summary>
    public string GameName => Name.Split('#')[0];

    /// <summary>Tag Riot (« #d3u7 »), vide s'il n'y en a pas.</summary>
    public string TagLine => Name.Contains('#') ? "#" + Name.Split('#', 2)[1] : "";

    public string Initial => GameName.Length > 0 ? char.ToUpper(GameName[0], Loc.Culture).ToString() : "?";

    /// <summary>Couleur d'avatar stable par compte.</summary>
    public Microsoft.UI.Xaml.Media.Brush AvatarBrush
    {
        get
        {
            string[] palette = ["#FF4655", "#8B5CF6", "#22C55E", "#F59E0B", "#06B6D4", "#EC4899", "#3B82F6", "#F97316"];
            var hash = 0;
            foreach (var c in Puuid)
                hash = unchecked(hash * 31 + c);
            var hex = palette[(hash & 0x7FFFFFFF) % palette.Length];
            return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,
                Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16)));
        }
    }

    /// <summary>Pastille d'état : « Connecté », « Bascule 1 clic », « Boutique gardée ».</summary>
    public string StatusText => IsLive ? Loc.T("Connecté") : CanSwitch ? Loc.T("Bascule 1 clic") : Loc.T("Boutique gardée");

    public Microsoft.UI.Xaml.Media.Brush StatusBrush => new Microsoft.UI.Xaml.Media.SolidColorBrush(
        IsLive ? Windows.UI.Color.FromArgb(255, 34, 197, 94) : CanSwitch ? Windows.UI.Color.FromArgb(255, 139, 92, 246) : Windows.UI.Color.FromArgb(255, 128, 128, 140));

    /// <summary>Ligne sous le nom : boutique enregistrée, solde de VP.</summary>
    public string CardLine
    {
        get
        {
            var store = Store.DailyEndsAt > DateTimeOffset.UtcNow
                ? Loc.F("Boutique du jour · {0}", Store.FetchedAt.ToLocalTime().ToString("t", Loc.Culture))
                : Loc.T("Boutique expirée");
            return Store.ValorantPoints is { } vp ? $"{store} · {GameFormat.Price(vp)} VP" : store;
        }
    }

    /// <summary>Mot court affiché à droite dans le menu des comptes.</summary>
    public string Tag => IsLive ? Loc.T("connecté") : CanSwitch ? Loc.T("1 clic") : Loc.T("boutique gardée");

    public string Detail
    {
        get
        {
            if (IsLive)
                return CanSwitch ? Loc.T("Connecté dans le Riot Client") : Loc.T("Connecté · coche « Rester connecté » pour la bascule");
            var store = Store.DailyEndsAt > DateTimeOffset.UtcNow
                ? Loc.F("Boutique enregistrée à {0}", Store.FetchedAt.ToLocalTime().ToString("t", Loc.Culture))
                : Loc.F("Boutique du {0} (expirée)", Store.FetchedAt.ToLocalTime().ToString("d", Loc.Culture));
            return CanSwitch ? Loc.F("Bascule en 1 clic · {0}", store) : store;
        }
    }
}

/// <summary>
/// Boutique Valorant personnelle, lue via le Riot Client ouvert sur ce PC. La dernière boutique de chaque compte
/// vu est gardée : on passe de l'une à l'autre dans la liste des comptes. Rechargée toute seule à sa rotation.
/// </summary>
public sealed class ValorantViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private CancellationTokenSource? _cts;
    private ValorantStorefront? _store;
    private ValorantAccountItem? _selected;
    private string? _livePuuid;
    private bool _started;
    private bool _isLoading;
    private bool _needsClient;
    private string _message = "";
    private string _dailyResetIn = "";
    private string _dailyResetAt = "";
    private string _nightResetIn = "";
    private string _nightResetAt = "";
    private string _nightTitle = "";
    private bool _hasNightCard;
    private DateTimeOffset? _nightStartsAt;
    private DateTimeOffset _nightCheckedAt = DateTimeOffset.MinValue;
    private string _summary = "";
    private string _activity = "";
    private DateTimeOffset _nextAttempt = DateTimeOffset.MaxValue;

    // Bascule ou ajout de compte en cours : on attend que le Riot Client rouvert soit connecté.
    private string? _switchTarget;
    private bool _adding;
    private DateTimeOffset _waitUntil;

    public ValorantViewModel()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
    }

    public ObservableCollection<ValorantAccountItem> Accounts { get; } = [];
    public ObservableCollection<ValorantSkinItem> Daily { get; } = [];
    public ObservableCollection<ValorantBundleItem> Bundles { get; } = [];
    public ObservableCollection<ValorantSkinItem> NightMarket { get; } = [];

    public bool HasStore => _store is not null;
    public bool HasNoStore => _store is null;
    public bool HasBundles => Bundles.Count > 0;
    public bool HasNightMarket => NightMarket.Count > 0;
    public bool HasWallet => _store?.ValorantPoints is not null;
    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>Favoris du casier en vente dans la boutique affichée : « Vandal Prime · 1 775 VP, … ».</summary>
    public string FavoritesText { get; private set; } = "";
    public bool HasFavorites => FavoritesText.Length > 0 && !IsExpired;

    /// <summary>Ce que l'app fait en ce moment avec le Riot Client (bascule, attente de connexion), vide sinon.</summary>
    public string Activity
    {
        get => _activity;
        private set
        {
            if (SetProperty(ref _activity, value))
                OnPropertyChanged(nameof(IsBusy));
        }
    }

    public bool IsBusy => _isLoading || _activity.Length > 0;

    /// <summary>La boutique affichée est celle d'un jour passé (compte pas reconnecté depuis).</summary>
    public bool IsExpired => _store is not null && _store.DailyEndsAt <= DateTimeOffset.UtcNow;

    public string VpText => GameFormat.Price(_store?.ValorantPoints ?? 0);
    public string RadianiteText => GameFormat.Price(_store?.Radianite ?? 0);
    public string KingdomText => GameFormat.Price(_store?.KingdomCredits ?? 0);

    /// <summary>Compte dont la boutique est affichée.</summary>
    public ValorantAccountItem? SelectedAccount
    {
        get => _selected;
        private set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(AccountName));
                OnPropertyChanged(nameof(AccountDetail));
            }
        }
    }

    public string AccountName => _selected?.Name ?? Loc.T("Aucun compte");
    public string AccountDetail => _selected?.Detail ?? Loc.T("Ouvre le Riot Client et connecte-toi");

    /// <summary>Clic sur un compte dans le menu : affiche sa boutique gardée et rebascule le Riot Client dessus si possible.</summary>
    public void Choose(ValorantAccountItem account)
    {
        SelectedAccount = account;
        Show(account.Store);
        if (!account.IsLive && account.CanSwitch)
            _ = SwitchAsync(account);
    }

    /// <summary>Clic sur « Ajouter un compte » dans le menu.</summary>
    public void AddAccount() => _ = AddAccountAsync();

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>Riot Client fermé ou déconnecté.</summary>
    public bool NeedsClient
    {
        get => _needsClient;
        private set => SetProperty(ref _needsClient, value);
    }

    public bool CanOpenClient => ValorantStoreService.RiotClientPath() is not null;

    /// <summary>Pourquoi la boutique n'a pas pu être lue (vide si tout va bien).</summary>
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

    /// <summary>Temps restant avant les nouvelles offres du jour (grand chiffre).</summary>
    public string DailyResetIn
    {
        get => _dailyResetIn;
        private set => SetProperty(ref _dailyResetIn, value);
    }

    /// <summary>Quand elles changent, en heure locale (ou quoi faire si la boutique est expirée).</summary>
    public string DailyResetAt
    {
        get => _dailyResetAt;
        private set => SetProperty(ref _dailyResetAt, value);
    }

    public string NightResetIn
    {
        get => _nightResetIn;
        private set => SetProperty(ref _nightResetIn, value);
    }

    public string NightResetAt
    {
        get => _nightResetAt;
        private set => SetProperty(ref _nightResetAt, value);
    }

    /// <summary>« Le marché nocturne ferme dans » (ouvert) ou « ouvre dans » (date annoncée).</summary>
    public string NightTitle
    {
        get => _nightTitle;
        private set => SetProperty(ref _nightTitle, value);
    }

    /// <summary>Encart du marché nocturne : ouvert, ou date d'ouverture connue.</summary>
    public bool HasNightCard
    {
        get => _hasNightCard;
        private set => SetProperty(ref _hasNightCard, value);
    }

    /// <summary>Retourne une carte du marché nocturne, une fois pour toutes (gardé entre deux lancements).</summary>
    public void Reveal(ValorantSkinItem item)
    {
        if (!item.IsHidden || _store is null)
            return;
        item.IsHidden = false;
        var market = NightKey(_store);
        var revealed = AppSettings.Current.NightRevealed;
        revealed.RemoveAll(k => k.StartsWith(_store.Puuid + ":") && !k.StartsWith(market));
        revealed.Add(market + item.Skin.Id);
        AppSettings.Current.Save();
    }

    // Fin du marché arrondie à l'heure : elle est recalculée à chaque lecture (à quelques secondes près).
    private static string NightKey(ValorantStorefront store) =>
        $"{store.Puuid}:{Math.Round((store.NightMarketEndsAt ?? default).ToUnixTimeSeconds() / 3600.0)}:";

    private async Task LoadNightDateAsync()
    {
        try
        {
            _nightStartsAt = await ValorantStoreService.NextNightMarketAsync(CancellationToken.None);
        }
        catch
        {
            // Hors ligne ou fichier absent : pas de compte à rebours, on retentera plus tard.
        }
    }

    /// <summary>Ligne courte pour la liste des jeux.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;

        ReloadAccounts(select: null);
        _timer.Start();
        Refresh();
    }

    public void Refresh()
    {
        if (_isLoading)
            return;
        _ = LoadAsync(userAsked: true);
    }

    public void OpenRiotClient()
    {
        if (ValorantStoreService.RiotClientPath() is not { } path)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            // Le temps qu'il démarre et reconnecte le compte, puis on réessaie tout seul.
            _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(20);
            Message = Loc.T("Riot Client en cours d'ouverture… la boutique se chargera toute seule.");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    /// <summary>Retire le compte affiché de la liste (et sa boutique enregistrée).</summary>
    public void ForgetSelected()
    {
        if (_selected is null)
            return;
        ValorantStoreService.Forget(_selected.Puuid);
        ValorantLockerService.Forget(_selected.Puuid);
        RiotSessions.Delete(_selected.Puuid);
        if (_selected.Puuid == _livePuuid)
            _livePuuid = null;
        ReloadAccounts(select: null);
    }

    /// <summary>Rebascule le Riot Client sur un compte déjà vu (sa session gardée), puis lit sa boutique du jour.</summary>
    private async Task SwitchAsync(ValorantAccountItem account)
    {
        if (_switchTarget is not null || _adding)
            return;
        if (RiotSessions.IsGameRunning)
        {
            Message = Loc.T("Ferme Valorant pour changer de compte (le Riot Client doit redémarrer).");
            return;
        }

        _cts?.Cancel();
        _switchTarget = account.Puuid;
        _waitUntil = DateTimeOffset.UtcNow.AddSeconds(90);
        _nextAttempt = DateTimeOffset.MaxValue;
        Message = "";
        Activity = Loc.F("Passage sur {0} : redémarrage du Riot Client…", account.Name);
        try
        {
            await RiotSessions.SwitchToAsync(_livePuuid, account.Puuid);
            _livePuuid = null;
            _waitUntil = DateTimeOffset.UtcNow.AddSeconds(75);
            _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(6);
        }
        catch (Exception ex)
        {
            _switchTarget = null;
            Activity = "";
            Message = Loc.F("Changement de compte impossible : {0}", ex.Message);
        }
    }

    /// <summary>Déconnecte le Riot Client (la session actuelle reste gardée) pour qu'on y connecte un autre compte.</summary>
    private async Task AddAccountAsync()
    {
        if (_switchTarget is not null || _adding)
            return;
        if (RiotSessions.IsGameRunning)
        {
            Message = Loc.T("Ferme Valorant pour ajouter un compte (le Riot Client doit redémarrer).");
            return;
        }
        if (ValorantStoreService.RiotClientPath() is null)
        {
            Message = Loc.T("Riot Client introuvable sur ce PC.");
            return;
        }

        _cts?.Cancel();
        _adding = true;
        _waitUntil = DateTimeOffset.UtcNow.AddMinutes(10);
        _nextAttempt = DateTimeOffset.MaxValue;
        Message = "";
        Activity = Loc.T("Connecte l'autre compte dans le Riot Client en cochant « Rester connecté » : il s'ajoutera tout seul.");
        try
        {
            await RiotSessions.SignOutAsync(_livePuuid);
            _livePuuid = null;
            ReloadAccounts(select: _selected?.Puuid);
            _waitUntil = DateTimeOffset.UtcNow.AddMinutes(10);
            _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(8);
        }
        catch (Exception ex)
        {
            _adding = false;
            Activity = "";
            Message = Loc.F("Ajout de compte impossible : {0}", ex.Message);
        }
    }

    private async Task LoadAsync(bool userAsked)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        _nextAttempt = DateTimeOffset.MaxValue;
        try
        {
            var store = await ValorantStoreService.FetchAsync(Loc.IsEnglish ? "en-US" : "fr-FR", cts.Token);
            if (cts.IsCancellationRequested)
                return;
            Message = "";
            NeedsClient = false;
            _livePuuid = store.Puuid;
            var waited = _switchTarget;
            var added = _adding;
            EndWait();

            // Session gardée pour la bascule (seulement si « Rester connecté » était coché).
            var kept = RiotSessions.Capture(store.Puuid);
            if (waited is not null && waited != store.Puuid)
                Message = Loc.T("Le Riot Client s'est ouvert sur un autre compte : la session gardée a expiré. Reconnecte ce compte une fois avec « Rester connecté ».");
            else if (added && !kept)
                Message = Loc.T("Compte ajouté, mais sans « Rester connecté » : pour y revenir en 1 clic, reconnecte-le en cochant cette case.");

            // On bascule sur le compte connecté, sauf si l'utilisateur regarde un autre compte et que c'est une mise à jour automatique.
            var follow = userAsked || waited is not null || added || _selected is null || _selected.Puuid == store.Puuid;
            ReloadAccounts(select: follow ? store.Puuid : _selected?.Puuid);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValorantException) when ((_switchTarget is not null || _adding) && DateTimeOffset.UtcNow < _waitUntil)
        {
            // Riot Client en train de redémarrer ou de se connecter : on réessaie vite, sans message.
            _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(_adding ? 5 : 3);
        }
        catch (ValorantException ex)
        {
            if (_switchTarget is not null)
            {
                EndWait();
                Message = Loc.T("Le Riot Client ne s'est pas reconnecté tout seul : la session gardée a sans doute expiré. Reconnecte ce compte une fois avec « Rester connecté ».");
                _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(30);
                return;
            }
            EndWait();
            NeedsClient = ex.Kind is ValorantError.NotRunning or ValorantError.NotLoggedIn;
            if (NeedsClient)
                _livePuuid = null;
            Message = _store is not null && NeedsClient
                ? Loc.T("Boutique enregistrée affichée. Ouvre le Riot Client pour l'actualiser.")
                : ex.Message;
            ReloadAccounts(select: _selected?.Puuid);
            // Riot Client fermé : on revérifie de temps en temps (il peut être ouvert entre-temps).
            _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(NeedsClient ? 30 : 120);
        }
        catch (Exception ex)
        {
            if ((_switchTarget is not null || _adding) && DateTimeOffset.UtcNow < _waitUntil)
            {
                _nextAttempt = DateTimeOffset.UtcNow.AddSeconds(5);
                return;
            }
            EndWait();
            Message = Loc.F("Boutique indisponible : {0}", ex.Message);
            _nextAttempt = DateTimeOffset.UtcNow.AddMinutes(2);
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
        }
    }

    private void EndWait()
    {
        _switchTarget = null;
        _adding = false;
        Activity = "";
    }

    /// <summary>Relit les comptes enregistrés et affiche celui demandé (sinon le premier).</summary>
    private void ReloadAccounts(string? select)
    {
        var stores = ValorantStoreService.LoadAccounts();
        Accounts.Clear();
        foreach (var store in stores)
            Accounts.Add(new ValorantAccountItem(store, store.Puuid == _livePuuid, RiotSessions.Has(store.Puuid)));
        _selected = null;
        SelectedAccount = Accounts.FirstOrDefault(a => a.Puuid == select) ?? Accounts.FirstOrDefault();
        OnPropertyChanged(nameof(HasAccounts));

        if (_selected?.Store is { } shown)
        {
            Show(shown);
        }
        else
        {
            _store = null;
            FavoritesText = "";
            Daily.Clear();
            Bundles.Clear();
            NightMarket.Clear();
            RaiseStoreChanged();
        }
    }

    private void Show(ValorantStorefront store)
    {
        _store = store;
        Daily.Clear();
        foreach (var skin in store.Daily)
            Daily.Add(new ValorantSkinItem(skin));
        Bundles.Clear();
        foreach (var bundle in store.Bundles.Where(b => b.EndsAt > DateTimeOffset.UtcNow || store.DailyEndsAt <= DateTimeOffset.UtcNow))
            Bundles.Add(new ValorantBundleItem(bundle));
        NightMarket.Clear();
        if (store.NightMarketEndsAt > DateTimeOffset.UtcNow)
        {
            var market = NightKey(store);
            foreach (var skin in store.NightMarket)
                NightMarket.Add(new ValorantSkinItem(skin, hidden: !AppSettings.Current.NightRevealed.Contains(market + skin.Id)));
        }
        FavoritesText = string.Join(", ", ValorantStoreService.Favorites(store).Select(s => $"{s.Name} · {GameFormat.Price(s.Price)} VP"));
        RaiseStoreChanged();
        Tick();
    }

    private void RaiseStoreChanged()
    {
        foreach (var name in new[] { nameof(HasStore), nameof(HasNoStore), nameof(HasBundles), nameof(HasNightMarket), nameof(FavoritesText), nameof(HasFavorites),
                     nameof(HasWallet), nameof(IsExpired), nameof(VpText), nameof(RadianiteText), nameof(KingdomText) })
            OnPropertyChanged(name);
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        if (_store is not null)
        {
            DailyResetIn = IsExpired ? Loc.T("Boutique expirée") : GameFormat.CountdownLong(_store.DailyEndsAt - now);
            DailyResetAt = IsExpired
                ? Loc.T("Connecte ce compte dans le Riot Client pour voir celle d'aujourd'hui.")
                : Loc.F("Réinitialisation {0}", GameFormat.When(_store.DailyEndsAt));
            // Marché fermé pendant l'affichage : l'onglet disparaît.
            if (HasNightMarket && !(_store.NightMarketEndsAt > now))
            {
                NightMarket.Clear();
                OnPropertyChanged(nameof(HasNightMarket));
            }
            if (HasNightMarket && _store.NightMarketEndsAt is { } end)
            {
                NightTitle = Loc.T("LE MARCHÉ NOCTURNE FERME DANS");
                NightResetIn = GameFormat.CountdownLong(end - now);
                NightResetAt = Loc.F("Fermeture {0}", GameFormat.When(end));
            }
            else if (_nightStartsAt is { } start && start > now)
            {
                NightTitle = Loc.T("LE MARCHÉ NOCTURNE OUVRE DANS");
                NightResetIn = GameFormat.CountdownLong(start - now);
                NightResetAt = Loc.F("Ouverture {0}", GameFormat.When(start));
            }
            HasNightCard = HasNightMarket || _nightStartsAt > now;
            foreach (var bundle in Bundles)
                bundle.Tick(now);
        }

        Summary = _store is null
            ? (NeedsClient ? Loc.T("Riot Client requis") : "")
            : IsExpired ? Loc.T("Boutique expirée")
            : Loc.F("Offres · {0}", GameFormat.Countdown(_store.DailyEndsAt - now));

        if (now - _nightCheckedAt >= TimeSpan.FromHours(6))
        {
            _nightCheckedAt = now;
            _ = LoadNightDateAsync();
        }

        if (_isLoading)
            return;

        // Rotation de la boutique du compte connecté : on recharge (si le Riot Client est là ; sinon on retentera).
        var live = Accounts.FirstOrDefault(a => a.IsLive)?.Store;
        if (live is not null && now >= live.DailyEndsAt.AddSeconds(5) && _nextAttempt == DateTimeOffset.MaxValue)
            _ = LoadAsync(userAsked: false);
        else if (now >= _nextAttempt)
            _ = LoadAsync(userAsked: false);
        // Riot ne montre le marché nocturne qu'une fois ouvert : tant qu'il n'est pas là, on relit la boutique
        // toutes les 30 min, et tout de suite à l'heure d'ouverture annoncée.
        else if (live is not null && !(live.NightMarketEndsAt > now) && _nextAttempt == DateTimeOffset.MaxValue
                 && (now - live.FetchedAt >= TimeSpan.FromMinutes(30) || (_nightStartsAt is { } opens && live.FetchedAt < opens && now >= opens)))
            _ = LoadAsync(userAsked: false);
    }

    public void Dispose()
    {
        _timer.Stop();
        _cts?.Cancel();
    }
}
