using System.Collections.ObjectModel;
using AppBureau.Wallpaper;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppBureau.ViewModels;

/// <summary>Une photo de la galerie intégrée.</summary>
public sealed class BuiltinWallpaperItem : ObservableObject
{
    private ImageSource? _preview;
    private string _currentOn = "";

    public BuiltinWallpaperItem(BuiltinWallpaper info) => Info = info;

    public BuiltinWallpaper Info { get; }
    public string Title => Loc.T(Info.Title);
    public string Subtitle => $"{Loc.T(Info.Category)} · {Info.Author}";
    public string Credit => Loc.F("Photo : {0} ({1}, Wikimedia Commons)", Info.Author, Info.License);

    /// <summary>Créée à la demande : seules les vignettes visibles chargent leur image.</summary>
    public ImageSource Preview => _preview ??= new BitmapImage(new Uri(Info.Path)) { DecodePixelWidth = 360, DecodePixelType = DecodePixelType.Logical };

    /// <summary>« Écran 1 », « Écrans 1, 2 » ou vide.</summary>
    public string CurrentOn
    {
        get => _currentOn;
        set
        {
            if (SetProperty(ref _currentOn, value))
                OnPropertyChanged(nameof(IsCurrent));
        }
    }

    public bool IsCurrent => _currentOn.Length > 0;
}

/// <summary>
/// Fonds d'écran sans Wallpaper Engine : les photos fournies avec l'app (ou une image du PC),
/// posées comme fond Windows classique, écran par écran.
/// </summary>
public sealed class WindowsWallpaperViewModel : ObservableObject, IDisposable
{
    public static readonly string[] Categories = ["", "Montagne", "Ciel", "Forêt", "Mer", "Désert"];

    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timer;
    private List<BuiltinWallpaperItem> _all = [];
    private List<WindowsMonitor> _monitors = [];
    private string[] _current = [];
    private bool _started;

    public WindowsWallpaperViewModel()
    {
        // Le fond peut aussi changer depuis les Paramètres de Windows : on relit régulièrement.
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(3);
        _timer.Tick += (_, _) => RefreshCurrent();
    }

    public ObservableCollection<BuiltinWallpaperItem> Items { get; } = [];
    public ObservableCollection<ScreenSlot> Screens { get; } = [];
    public ObservableCollection<MonitorChoice> Monitors { get; } = [];

    public void Start()
    {
        if (!_started)
        {
            _started = true;
            _all = WindowsWallpaperService.LoadBuiltin().Select(w => new BuiltinWallpaperItem(w)).ToList();
            ApplyFilter();
        }
        BuildMonitors();
        RefreshCurrent();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    // ================= Filtre =================

    private int _categoryIndex;
    public int CategoryIndex
    {
        get => _categoryIndex;
        set
        {
            if (SetProperty(ref _categoryIndex, value))
                ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        var cat = Categories[Math.Clamp(_categoryIndex, 0, Categories.Length - 1)];
        Items.Clear();
        foreach (var item in _all.Where(i => cat.Length == 0 || i.Info.Category == cat))
            Items.Add(item);
        CountText = Loc.Plural(Items.Count, "{0} fond", "{0} fonds");
    }

    private string _countText = "";
    public string CountText { get => _countText; private set => SetProperty(ref _countText, value); }

    // ================= Écrans =================

    private MonitorChoice? _selectedMonitor;
    public MonitorChoice? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (value is null || !SetProperty(ref _selectedMonitor, value))
                return;
            foreach (var s in Screens)
                s.IsTarget = value.Index < 0 || value.Index == s.Index;
        }
    }

    public bool HasSeveralMonitors => Monitors.Count > 1;

    public void SelectScreen(ScreenSlot screen) =>
        SelectedMonitor = Monitors.FirstOrDefault(m => m.Index == screen.Index) ?? SelectedMonitor;

    private void BuildMonitors()
    {
        _monitors = WindowsWallpaperService.GetMonitors();
        var previous = SelectedMonitor?.Index ?? MonitorChoice.All;

        Monitors.Clear();
        if (_monitors.Count > 1)
            Monitors.Add(new MonitorChoice(MonitorChoice.All, Loc.T("Tous les écrans")));
        for (var i = 0; i < _monitors.Count; i++)
            Monitors.Add(new MonitorChoice(i, Loc.F("Écran {0}", i + 1)));

        Screens.Clear();
        for (var i = 0; i < _monitors.Count; i++)
            Screens.Add(new ScreenSlot(i));
        // Écrans non identifiables : une seule carte, le fond commun à tous.
        if (_monitors.Count == 0)
            Screens.Add(new ScreenSlot(MonitorChoice.All, Loc.T("Tous les écrans")) { IsTarget = true });
        _current = new string[Screens.Count];

        _selectedMonitor = null;
        SelectedMonitor = Monitors.FirstOrDefault(m => m.Index == previous) ?? Monitors.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedMonitor));
        OnPropertyChanged(nameof(HasSeveralMonitors));
    }

    private void RefreshCurrent()
    {
        if (_current.Length != Screens.Count)
            return;
        for (var i = 0; i < Screens.Count; i++)
        {
            var path = (_monitors.Count == 0
                ? WindowsWallpaperService.GetGlobalWallpaper()
                : WindowsWallpaperService.GetWallpaper(_monitors[i].Id)) ?? "";
            if (string.Equals(path, _current[i], StringComparison.OrdinalIgnoreCase))
                continue;
            _current[i] = path;
            var builtin = _all.FirstOrDefault(b => string.Equals(b.Info.Path, path, StringComparison.OrdinalIgnoreCase));
            Screens[i].Title = builtin?.Title ?? (path.Length > 0 ? Path.GetFileNameWithoutExtension(path) : Loc.T("Couleur unie"));
            Screens[i].Preview = File.Exists(path)
                ? new BitmapImage(new Uri(path)) { DecodePixelWidth = 480, DecodePixelType = DecodePixelType.Logical }
                : null;
        }

        foreach (var item in _all)
        {
            var on = Enumerable.Range(0, _current.Length)
                .Where(i => string.Equals(_current[i], item.Info.Path, StringComparison.OrdinalIgnoreCase))
                .Select(i => i + 1)
                .ToList();
            item.CurrentOn = on.Count switch
            {
                0 => "",
                1 when _monitors.Count == 0 => Loc.T("En fond"),
                1 => Loc.F("Écran {0}", on[0]),
                _ when on.Count == _current.Length && on.Count > 1 => Loc.T("Tous les écrans"),
                _ => Loc.F("Écrans {0}", string.Join(", ", on)),
            };
        }
    }

    // ================= Application =================

    private string _status = "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    public Task ApplyAsync(BuiltinWallpaperItem item, int? monitor = null) => ApplyAsync(item.Info.Path, item.Title, monitor);

    /// <summary>Pose l'image sur l'écran visé (ou celui demandé, ou tous).</summary>
    public async Task ApplyAsync(string path, string title, int? monitor = null)
    {
        if (IsBusy)
            return;
        var index = monitor ?? SelectedMonitor?.Index ?? MonitorChoice.All;
        string? id = index >= 0 && index < _monitors.Count ? _monitors[index].Id : null;

        IsBusy = true;
        Status = Loc.F("Application de « {0} »…", title);
        try
        {
            await Task.Run(() => WindowsWallpaperService.SetWallpaper(id, path));
            Status = id is null || _monitors.Count < 2
                ? Loc.F("« {0} » appliqué.", title)
                : Loc.F("« {0} » appliqué sur l'écran {1}.", title, index + 1);
        }
        catch (Exception ex)
        {
            Status = Loc.F("Impossible d'appliquer le fond : {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
        RefreshCurrent();
    }

    public void Dispose() => _timer.Stop();
}
