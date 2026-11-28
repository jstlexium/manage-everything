using System.Collections.ObjectModel;
using AppBureau.Wallpaper;
using Microsoft.UI.Dispatching;

namespace AppBureau.ViewModels;

/// <summary>Onglet Workshop : recherche de fonds pas encore téléchargés.</summary>
public sealed class WorkshopViewModel : ObservableObject, IDisposable
{
    private static readonly WorkshopSort[] Sorts = [WorkshopSort.Trend, WorkshopSort.Popular, WorkshopSort.Recent, WorkshopSort.TopRated];
    private static readonly string?[] Types = [null, "Scene", "Video", "Web"];

    private readonly DispatcherQueueTimer _debounce;
    private readonly Func<string, bool> _isInstalled;
    private CancellationTokenSource? _cts;
    private int _page;
    private int _totalPages;
    private bool _started;

    public WorkshopViewModel(Func<string, bool> isInstalled)
    {
        _isInstalled = isInstalled;
        _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(500);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => NewSearch();
    }

    public ObservableCollection<WorkshopItem> Items { get; } = [];

    /// <summary>Première recherche à la première ouverture de l'onglet.</summary>
    public void EnsureStarted()
    {
        if (_started)
            return;
        _started = true;
        NewSearch();
    }

    // ================= Critères =================

    private string _search = "";
    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
            {
                _debounce.Stop();
                _debounce.Start();
            }
        }
    }

    private int _sortIndex;
    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (SetProperty(ref _sortIndex, value))
                NewSearch();
        }
    }

    private int _typeIndex;
    public int TypeIndex
    {
        get => _typeIndex;
        set
        {
            if (SetProperty(ref _typeIndex, value))
                NewSearch();
        }
    }

    // ================= État =================

    private bool _isSearching;
    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            if (SetProperty(ref _isSearching, value))
                OnPropertyChanged(nameof(CanLoadMore));
        }
    }

    private string _status = "";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public bool CanLoadMore => !IsSearching && _page > 0 && _page < _totalPages;

    // ================= Recherche =================

    public void NewSearch()
    {
        _debounce.Stop();
        _page = 0;
        _totalPages = 0;
        Items.Clear();
        _ = LoadPageAsync(1);
    }

    public void LoadMore()
    {
        if (CanLoadMore)
            _ = LoadPageAsync(_page + 1);
    }

    private async Task LoadPageAsync(int page)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsSearching = true;
        Status = Loc.T("Recherche dans le Workshop…");
        try
        {
            var result = await WorkshopService.SearchAsync(Search, Sorts[SortIndex], Types[TypeIndex], page, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            var known = Items.Select(i => i.Id).ToHashSet();
            foreach (var r in result.Results.Where(r => known.Add(r.Id)))
                Items.Add(new WorkshopItem(r) { IsInstalled = _isInstalled(r.Id) });

            _page = page;
            _totalPages = result.TotalPages;
            Status = result.Total == 0
                ? Loc.T("Aucun fond trouvé.")
                : Loc.F("{0} fonds sur le Workshop · {1} affichés", result.Total.ToString("N0", Loc.Culture), Items.Count);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Status = ex is HttpRequestException or TaskCanceledException
                ? Loc.T("Le Workshop ne répond pas. Vérifie la connexion puis réessaie.")
                : ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsSearching = false;
                OnPropertyChanged(nameof(CanLoadMore));
            }
        }
    }

    /// <summary>Appelé quand la bibliothèque change (un abonnement vient d'être téléchargé).</summary>
    public void RefreshInstalled()
    {
        foreach (var item in Items)
            item.IsInstalled = _isInstalled(item.Id);
    }

    public void Dispose()
    {
        _debounce.Stop();
        _cts?.Cancel();
    }
}
