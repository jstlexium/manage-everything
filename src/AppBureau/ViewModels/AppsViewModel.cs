using System.Collections.ObjectModel;
using AppBureau.Apps;
using Microsoft.UI.Dispatching;

namespace AppBureau.ViewModels;

/// <summary>
/// Page Applications : programmes en cours (fenêtres, zone de notification, arrière-plan)
/// et programmes lancés au démarrage.
/// </summary>
public sealed class AppsViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private readonly Dictionary<string, RunningAppItem> _items = new();
    private HashSet<string> _startupExeNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _scanning;
    private bool _disposed;

    public AppsViewModel()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(3);
        _timer.Tick += (_, _) => _ = RefreshAsync();
    }

    public ObservableCollection<RunningAppItem> WindowApps { get; } = new();
    public ObservableCollection<RunningAppItem> TrayApps { get; } = new();
    public ObservableCollection<RunningAppItem> BackgroundApps { get; } = new();
    public ObservableCollection<StartupItem> StartupItems { get; } = new();

    public void Start()
    {
        _ = RefreshAsync();
        _ = LoadStartupAsync();
        _timer.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }

    // ================= En cours =================

    private string _status = "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public string WindowCount => WindowApps.Count.ToString();
    public string TrayCount => TrayApps.Count.ToString();
    public string BackgroundCount => BackgroundApps.Count.ToString();
    public bool HasNoTrayApps => TrayApps.Count == 0;
    public bool HasNoWindowApps => WindowApps.Count == 0;
    public bool HasNoBackgroundApps => BackgroundApps.Count == 0;

    public async Task RefreshAsync()
    {
        if (_scanning || _disposed)
            return;
        _scanning = true;
        try
        {
            var apps = await Task.Run(ProcessScanner.Scan);
            if (!_disposed)
                Apply(apps);
        }
        catch (Exception ex)
        {
            Status = Loc.T("Lecture des programmes impossible : ") + ex.Message;
        }
        finally { _scanning = false; }
    }

    private void Apply(List<RunningApp> apps)
    {
        var seen = new HashSet<string>();
        foreach (var app in apps)
        {
            seen.Add(app.Key);
            if (_items.TryGetValue(app.Key, out var item))
            {
                var oldKind = item.Kind;
                item.Update(app);
                if (oldKind != app.Kind)
                {
                    ListFor(oldKind).Remove(item);
                    InsertSorted(ListFor(app.Kind), item);
                    item.NeedsForce = false;
                }
            }
            else
            {
                item = new RunningAppItem(app);
                _items[app.Key] = item;
                InsertSorted(ListFor(app.Kind), item);
            }
            item.StartsAtLogon = _startupExeNames.Contains(Path.GetFileName(app.ExePath));
        }

        foreach (var key in _items.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            var item = _items[key];
            ListFor(item.Kind).Remove(item);
            _items.Remove(key);
        }

        OnPropertyChanged(nameof(WindowCount));
        OnPropertyChanged(nameof(TrayCount));
        OnPropertyChanged(nameof(BackgroundCount));
        OnPropertyChanged(nameof(HasNoTrayApps));
        OnPropertyChanged(nameof(HasNoWindowApps));
        OnPropertyChanged(nameof(HasNoBackgroundApps));
    }

    private ObservableCollection<RunningAppItem> ListFor(AppKind kind) => kind switch
    {
        AppKind.Window => WindowApps,
        AppKind.Tray => TrayApps,
        _ => BackgroundApps,
    };

    private static void InsertSorted(ObservableCollection<RunningAppItem> list, RunningAppItem item)
    {
        var i = 0;
        while (i < list.Count && string.Compare(list[i].Name, item.Name, StringComparison.CurrentCultureIgnoreCase) <= 0)
            i++;
        list.Insert(i, item);
    }

    /// <summary>
    /// Fenêtres : on demande la fermeture (WM_CLOSE) et on attend ; si elles restent, le bouton devient « Forcer ».
    /// Zone de notification / arrière-plan, ou « Forcer » : fin de tâche. Un programme lancé en administrateur
    /// passe par taskkill élevé (invite UAC).
    /// </summary>
    public async Task CloseAsync(RunningAppItem item, bool force)
    {
        if (item.IsBusy)
            return;
        item.IsBusy = true;
        Status = "";
        try
        {
            var processes = item.Processes;
            if (!force && item.Kind == AppKind.Window && !item.NeedsForce)
            {
                ProcessScanner.RequestClose(processes);
                var closed = await WaitForExitAsync(processes, TimeSpan.FromSeconds(6));
                await RefreshNowAsync();
                // Encore là avec une fenêtre : elle attend une réponse (enregistrer ?) ou refuse.
                if (!closed && _items.TryGetValue(item.Key, out var still) && still.Kind == AppKind.Window)
                    still.NeedsForce = true;
                return;
            }

            var denied = await Task.Run(() => ProcessScanner.Terminate(processes));
            if (denied.Count > 0)
            {
                Status = Loc.F("{0} tourne en administrateur : Windows te demande l'autorisation.", item.Name);
                if (!await ProcessScanner.TerminateElevatedAsync(denied))
                    Status = Loc.F("{0} n'a pas été fermée (autorisation refusée ou programme protégé).", item.Name);
                else
                    Status = "";
            }
            await WaitForExitAsync(processes, TimeSpan.FromSeconds(3));
            await RefreshNowAsync();
            if (_items.ContainsKey(item.Key) && processes.Any(ProcessScanner.IsAlive) && Status.Length == 0)
                Status = Loc.F("{0} est toujours en cours : elle s'est peut-être relancée toute seule.", item.Name);
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    // Attend la fin d'un balayage déjà lancé par l'horloge, puis en refait un : la liste reflète la fermeture.
    private async Task RefreshNowAsync()
    {
        while (_scanning)
            await Task.Delay(50);
        await RefreshAsync();
    }

    private static async Task<bool> WaitForExitAsync(IReadOnlyList<ProcessRef> processes, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            if (!await Task.Run(() => processes.Any(ProcessScanner.IsAlive)))
                return true;
            await Task.Delay(250);
        }
        return false;
    }

    // ================= Démarrage =================

    private string _startupSummary = "";
    private string _startupStatus = "";
    private bool _startupLoading = true;

    public string StartupSummary { get => _startupSummary; private set => SetProperty(ref _startupSummary, value); }
    public string StartupStatus { get => _startupStatus; private set => SetProperty(ref _startupStatus, value); }
    public bool StartupLoading { get => _startupLoading; private set => SetProperty(ref _startupLoading, value); }

    public async Task LoadStartupAsync()
    {
        StartupLoading = true;
        try
        {
            var entries = await Task.Run(StartupService.Load);
            if (_disposed)
                return;
            StartupItems.Clear();
            foreach (var entry in entries)
                StartupItems.Add(new StartupItem(entry, ToggleStartupAsync));
            UpdateStartupSummary();
        }
        catch (Exception ex)
        {
            StartupStatus = Loc.T("Lecture du démarrage impossible : ") + ex.Message;
        }
        finally { StartupLoading = false; }
    }

    private async Task ToggleStartupAsync(StartupItem item, bool enabled)
    {
        item.IsBusy = true;
        StartupStatus = item.NeedsAdmin ? Loc.F("{0} concerne tous les comptes : Windows te demande l'autorisation.", item.Name) : "";
        bool ok;
        try
        {
            ok = await StartupService.SetEnabledAsync(item.Entry, enabled);
        }
        catch (Exception)
        {
            ok = false;
        }
        item.IsBusy = false;
        item.SetState(ok ? enabled : !enabled);
        StartupStatus = ok
            ? Loc.F(enabled ? "{0} se lancera à la prochaine ouverture de session." : "{0} ne se lancera plus à la prochaine ouverture de session.", item.Name)
            : Loc.F(item.NeedsAdmin ? "{0} : changement non enregistré (autorisation refusée)." : "{0} : changement non enregistré.", item.Name);
        UpdateStartupSummary();
    }

    private void UpdateStartupSummary()
    {
        var on = StartupItems.Count(i => i.IsEnabled);
        StartupSummary = Loc.F(on > 1 ? "{0} activés sur {1}" : "{0} activé sur {1}", on, StartupItems.Count);
        _startupExeNames = StartupItems
            .Where(i => i.IsEnabled && i.Entry.ExePath is not null)
            .Select(i => Path.GetFileName(i.Entry.ExePath!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _items.Values)
            item.StartsAtLogon = _startupExeNames.Contains(Path.GetFileName(item.ExePath));
    }
}
