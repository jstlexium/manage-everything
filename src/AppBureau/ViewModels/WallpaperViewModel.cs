using System.Collections.ObjectModel;
using AppBureau.Wallpaper;
using Microsoft.UI.Dispatching;

namespace AppBureau.ViewModels;

public sealed record MonitorChoice(int Index, string Label)
{
    public const int All = -1;
}

/// <summary>État de la page Fond d'écran : bibliothèque Wallpaper Engine, filtre, écran visé et commandes.</summary>
public sealed class WallpaperViewModel : ObservableObject, IDisposable
{
    private static readonly string[] TypeFilters = ["", "scene", "video", "web"];

    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    private string? _exe = WallpaperEngineService.FindExecutable();
    private List<WallpaperItem> _all = [];
    private Dictionary<int, string> _current = [];
    private bool _disposed;
    private int _readyCount = -1;
    private HashSet<string> _installedIds = [];

    public WallpaperViewModel()
    {
        // Le fond peut changer ailleurs (playlist, interface de Wallpaper Engine) : on relit config.json.
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(3);
        _timer.Tick += (_, _) =>
        {
            if (_exe is null)
            {
                DetectInstall();
                return;
            }
            RefreshCurrent();
            CheckNewDownloads();
        };
    }

    public ObservableCollection<WallpaperItem> Items { get; } = [];
    public ObservableCollection<MonitorChoice> Monitors { get; } = [];

    public bool IsInstalled => _exe is not null;
    public bool IsMissing => _exe is null;

    // ================= Chargement =================

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Wallpaper Engine vient d'être installé (Steam a fini) : la page bascule toute seule.</summary>
    private void DetectInstall()
    {
        var exe = WallpaperEngineService.FindExecutable();
        if (exe is null)
            return;
        _exe = exe;
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsMissing));
        Start();
    }

    public async void Start()
    {
        if (_exe is null)
        {
            _timer.Start(); // on guette l'installation de Wallpaper Engine
            return;
        }

        IsLoading = true;
        var exe = _exe;
        var (library, state, ready) = await Task.Run(() => (WallpaperEngineService.LoadLibrary(exe), WallpaperEngineService.ReadState(exe), WallpaperEngineService.CountWorkshopReady(exe)));
        if (_disposed)
            return;

        _all = library
            .OrderBy(w => w.Source)
            .ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select((w, i) => new WallpaperItem(w) { Order = i })
            .ToList();
        _current = state.Current;
        _readyCount = ready;
        _installedIds = _all.Select(i => i.Info.WorkshopId).OfType<string>().ToHashSet();
        BuildMonitors();
        ApplyState(state);
        ApplyCurrent();
        ApplyFilter();
        IsLoading = false;
        _timer.Start();
        LibraryChanged?.Invoke();
    }

    /// <summary>La bibliothèque vient d'être (re)chargée.</summary>
    public event Action? LibraryChanged;

    public bool IsWorkshopInstalled(string id) => _installedIds.Contains(id);

    /// <summary>Applique un fond Workshop déjà téléchargé ; false s'il n'est pas (encore) dans la bibliothèque.</summary>
    public bool ApplyWorkshop(string id)
    {
        var item = _all.FirstOrDefault(i => i.Info.WorkshopId == id);
        if (item is null)
            return false;
        Apply(item);
        return true;
    }

    /// <summary>Un abonnement Steam vient de finir de se télécharger : on recharge la bibliothèque.</summary>
    private void CheckNewDownloads()
    {
        if (_exe is null || IsLoading || _readyCount < 0)
            return;
        if (WallpaperEngineService.CountWorkshopReady(_exe) != _readyCount)
            Start();
    }

    public void Reload()
    {
        if (!IsLoading)
            Start();
    }

    private void BuildMonitors()
    {
        var count = Math.Max(GetSystemMetrics(80 /* SM_CMONITORS */), _current.Count == 0 ? 1 : _current.Keys.Max() + 1);
        var previous = SelectedMonitor?.Index ?? MonitorChoice.All;

        Monitors.Clear();
        if (count > 1)
            Monitors.Add(new MonitorChoice(MonitorChoice.All, Loc.T("Tous les écrans")));
        for (var i = 0; i < count; i++)
            Monitors.Add(new MonitorChoice(i, Loc.F("Écran {0}", i + 1)));

        if (Screens.Count != count)
        {
            Screens.Clear();
            for (var i = 0; i < count; i++)
                Screens.Add(new ScreenSlot(i));
        }

        SelectedMonitor = Monitors.FirstOrDefault(m => m.Index == previous) ?? Monitors[0];
        foreach (var s in Screens)
            s.IsTarget = SelectedMonitor is null || SelectedMonitor.Index < 0 || SelectedMonitor.Index == s.Index;
        OnPropertyChanged(nameof(HasSeveralMonitors));
    }

    public bool HasSeveralMonitors => Monitors.Count > 1;

    private MonitorChoice? _selectedMonitor;
    public MonitorChoice? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (!SetProperty(ref _selectedMonitor, value))
                return;
            foreach (var s in Screens)
                s.IsTarget = value is null || value.Index < 0 || value.Index == s.Index;
        }
    }

    /// <summary>Une carte par écran dans « En cours ».</summary>
    public ObservableCollection<ScreenSlot> Screens { get; } = [];

    /// <summary>Clic sur la carte d'un écran : il devient l'écran visé.</summary>
    public void SelectScreen(ScreenSlot screen) =>
        SelectedMonitor = Monitors.FirstOrDefault(m => m.Index == screen.Index) ?? SelectedMonitor;

    // ================= Fond actuel =================

    private string _currentSummary = "";
    public string CurrentSummary { get => _currentSummary; private set => SetProperty(ref _currentSummary, value); }

    private void RefreshCurrent()
    {
        if (_exe is null)
            return;
        var state = WallpaperEngineService.ReadState(_exe);
        var signature = Signature(state);
        if (signature == _signature)
            return;
        _current = state.Current;
        ApplyState(state);
        ApplyCurrent();
        ApplyFilter(); // re-trie : le fond affiché remonte en tête
    }

    private string _signature = "";

    private static string Signature(WallpaperState s) =>
        string.Join("|", s.Current.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"))
        + "#" + string.Join("|", s.Favorites.Order())
        + "#" + string.Join("|", s.Recent);

    private void ApplyState(WallpaperState state)
    {
        _signature = Signature(state);
        var recent = state.Recent.Select((key, i) => (key, i)).ToDictionary(x => x.key, x => x.i);
        foreach (var item in _all)
        {
            item.IsFavorite = state.Favorites.Contains(item.Key)
                || (item.Info.WorkshopId is { } id && state.Favorites.Contains(id));
            item.RecentRank = recent.TryGetValue(item.Key, out var r) ? r : int.MaxValue;
        }
    }

    /// <summary>En tête : fonds affichés, puis favoris, puis récents (du plus récent), puis le reste.</summary>
    private static int Group(WallpaperItem i) =>
        i.IsCurrent ? 0 : i.IsFavorite ? 1 : i.RecentRank != int.MaxValue ? 2 : 3;

    private void ApplyCurrent()
    {
        var byFolder = _current
            .GroupBy(kv => kv.Value)
            .ToDictionary(g => g.Key, g => g.Select(kv => kv.Key + 1).Order().ToList());

        foreach (var item in _all)
            item.CurrentOn = byFolder.TryGetValue(item.Key, out var screens)
                ? (screens.Count == 1 ? Loc.F("Écran {0}", screens[0]) : Loc.F("Écrans {0}", string.Join(", ", screens)))
                : "";

        foreach (var screen in Screens)
        {
            var shown = _current.TryGetValue(screen.Index, out var key) ? _all.FirstOrDefault(i => i.Key == key) : null;
            screen.Title = shown?.Title ?? (_current.ContainsKey(screen.Index) ? Loc.T("Fond inconnu") : Loc.T("Aucun fond"));
            screen.Preview = shown?.Preview;
        }

        if (_current.Count == 0)
        {
            CurrentSummary = Loc.T("Aucun fond Wallpaper Engine actif.");
            return;
        }

        var lines = _current.OrderBy(kv => kv.Key).Select(kv =>
        {
            var title = _all.FirstOrDefault(i => i.Key == kv.Value)?.Title ?? Path.GetFileName(kv.Value);
            return _current.Count == 1 ? title : Loc.F("Écran {0} : {1}", kv.Key + 1, title);
        });
        CurrentSummary = string.Join("   ·   ", lines);
    }

    // ================= Filtre =================

    private string _search = "";
    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
                ApplyFilter();
        }
    }

    private int _typeFilter;
    public int TypeFilter
    {
        get => _typeFilter;
        set
        {
            if (SetProperty(ref _typeFilter, value))
                ApplyFilter();
        }
    }

    private string _countText = "";
    public string CountText { get => _countText; private set => SetProperty(ref _countText, value); }

    public bool IsEmpty => !IsLoading && Items.Count == 0;

    private void ApplyFilter()
    {
        var type = TypeFilters[Math.Clamp(TypeFilter, 0, TypeFilters.Length - 1)];
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var filtered = _all.Where(i => !(i.Info.WorkshopId is { } wid && s_unsubscribed.Contains(wid)) &&
            (type.Length == 0 || i.Info.Type == type)
            && words.All(w => i.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(Group)
            .ThenBy(i => i.RecentRank)
            .ThenBy(i => i.Order);

        // Mise à jour au cas par cas, jamais Clear() : une remise à zéro de la grille lui fait
        // voler le focus, et la recherche (dans son en-tête) perdait la saisie à chaque lettre.
        var target = filtered.ToList();
        var keep = target.ToHashSet();
        for (var i = Items.Count - 1; i >= 0; i--)
            if (!keep.Contains(Items[i]))
                Items.RemoveAt(i);
        for (var i = 0; i < target.Count; i++)
        {
            if (i < Items.Count && ReferenceEquals(Items[i], target[i]))
                continue;
            var at = Items.IndexOf(target[i]);
            if (at >= 0)
                Items.Move(at, i);
            else
                Items.Insert(i, target[i]);
        }

        CountText = Items.Count == _all.Count
            ? Loc.F("{0} fonds", _all.Count)
            : Loc.F("{0} sur {1} fonds", Items.Count, _all.Count);
        OnPropertyChanged(nameof(IsEmpty));
    }

    // ================= Commandes =================

    private string _status = "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !_isBusy;

    /// <param name="monitor">Écran précis (0, 1…), -1 pour tous, null pour l'écran choisi dans la page.</param>
    public async void Apply(WallpaperItem item, int? monitor = null)
    {
        if (_exe is null || IsBusy)
            return;

        var chosen = monitor ?? SelectedMonitor?.Index ?? MonitorChoice.All;
        var targets = chosen >= 0
            ? [chosen]
            : Monitors.Where(x => x.Index >= 0).Select(x => x.Index).ToList();
        if (targets.Count == 0)
            targets = [0];

        await RunAsync(Loc.F("Application de « {0} »…", item.Title), async () =>
        {
            foreach (var index in targets)
                await WallpaperEngineService.SendAsync(_exe, "openWallpaper", "-file", item.Info.ProjectJson, "-monitor", index.ToString());

            // Affichage immédiat ; config.json confirmera au prochain passage du minuteur.
            foreach (var index in targets)
                _current[index] = item.Key;
            ApplyCurrent();
            ApplyFilter();
            return targets.Count == 1 && Monitors.Count > 1
                ? Loc.F("« {0} » sur l'écran {1}.", item.Title, targets[0] + 1)
                : Loc.F("« {0} » appliqué.", item.Title);
        });
    }

    public void Play() => Command("play", Loc.T("Lecture reprise."));
    public void Pause() => Command("pause", Loc.T("Fonds en pause."));
    public void Stop() => Command("stop", Loc.T("Fonds arrêtés."));
    public void Mute() => Command("mute", Loc.T("Son coupé."));
    public void Unmute() => Command("unmute", Loc.T("Son rétabli."));
    public void Next() => Command("nextWallpaper", Loc.T("Fond suivant de la playlist."));
    public void HideIcons() => Command("hideIcons", Loc.T("Icônes du bureau masquées."));
    public void ShowIcons() => Command("showIcons", Loc.T("Icônes du bureau affichées."));

    public void OpenApp()
    {
        if (_exe is null)
            return;
        try
        {
            WallpaperEngineService.OpenApp(_exe);
        }
        catch (Exception ex)
        {
            Status = Loc.F("Impossible d'ouvrir Wallpaper Engine : {0}", ex.Message);
        }
    }

    private async void Command(string command, string done)
    {
        if (_exe is null || IsBusy)
            return;
        await RunAsync(Loc.T("Envoi à Wallpaper Engine…"), async () =>
        {
            await WallpaperEngineService.SendAsync(_exe, command);
            return done;
        });
    }

    private async Task RunAsync(string working, Func<Task<string>> action)
    {
        IsBusy = true;
        Status = WallpaperEngineService.IsRunning() ? working : Loc.T("Démarrage de Wallpaper Engine…");
        try
        {
            Status = await action();
        }
        catch (Exception ex)
        {
            Status = Loc.F("Échec : {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ================= Désabonnement groupé =================

    // Steam supprime les fichiers un peu après : en attendant, on cache les fonds désabonnés.
    private static readonly HashSet<string> s_unsubscribed = [];

    /// <summary>Peut être désabonné : vient du Workshop et n'est affiché sur aucun écran.</summary>
    public static bool CanUnsubscribe(WallpaperItem item) => item.IsWorkshop && !item.IsCurrent;

    /// <summary>Désabonne via Steam ; renvoie le texte du bilan.</summary>
    public async Task UnsubscribeAsync(IReadOnlyList<WallpaperItem> items)
    {
        if (_exe is null || IsBusy)
            return;
        var targets = items.Where(CanUnsubscribe).ToList();
        if (targets.Count == 0)
            return;

        await RunAsync(Loc.F("Désabonnement de {0} fond(s) via Steam…", targets.Count), async () =>
        {
            if (!SteamUgc.IsSteamRunning())
                Status = Loc.T("Lancement de Steam… (connecte-toi s'il te le demande)");
            if (!await SteamUgc.EnsureSteamReadyAsync())
                return Loc.T("Steam n'est pas prêt : vérifie qu'il est ouvert et connecté à ton compte, puis réessaie.");

            Status = Loc.F("Désabonnement de {0} fond(s) via Steam…", targets.Count);
            var ids = targets.Select(t => t.Info.WorkshopId!).ToList();
            Dictionary<string, string?> results;
            try
            {
                results = await SteamUgc.UnsubscribeAsync(_exe, ids);
            }
            catch (InvalidOperationException) when (SteamUgc.IsSteamRunning())
            {
                // Steam vient de démarrer et n'accepte pas encore l'API : un second essai un peu plus tard.
                await Task.Delay(8000);
                results = await SteamUgc.UnsubscribeAsync(_exe, ids);
            }
            var ok = results.Where(r => r.Value is null).Select(r => r.Key).ToList();
            foreach (var id in ok)
            {
                s_unsubscribed.Add(id);
                _installedIds.Remove(id);
            }
            ApplyFilter();
            LibraryChanged?.Invoke();

            var failed = results.Where(r => r.Value is not null).ToList();
            if (failed.Count == 0)
                return Loc.F("{0} fond(s) désabonné(s). Steam supprime les fichiers.", ok.Count);
            var first = targets.First(t => t.Info.WorkshopId == failed[0].Key).Title;
            return Loc.F("{0} désabonné(s), {1} en échec (« {2} » : {3})", ok.Count, failed.Count, first, failed[0].Value);
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
