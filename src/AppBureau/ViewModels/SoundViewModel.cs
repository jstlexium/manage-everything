using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using AppBureau.Audio;
using Microsoft.UI.Dispatching;

namespace AppBureau.ViewModels;

/// <summary>
/// État de la page Son. Une seule horloge (~30 i/s) sur le thread UI :
/// vu-mètres à chaque image, volumes relus toutes les ~330 ms,
/// sorties et applications relues toutes les secondes.
/// </summary>
public sealed class SoundViewModel : ObservableObject, IDisposable
{
    private const int SyncEvery = 10;
    private const int RefreshEvery = 30;

    private readonly AudioService _audio = new();
    private readonly DispatcherQueueTimer _timer;
    private IReadOnlyList<OutputDevice> _outputList = [];
    private string? _defaultId;
    private OutputDevice? _selectedOutput;
    private MasterChannel? _master;
    private bool _applyingSystemState;
    private int _tick;

    public SoundViewModel()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => OnTick();

        Refresh();
    }

    public ObservableCollection<OutputDevice> Outputs { get; } = [];
    public ObservableCollection<AppChannel> Apps { get; } = [];

    public MasterChannel? Master
    {
        get => _master;
        private set
        {
            var old = _master;
            if (!SetProperty(ref _master, value))
                return;
            old?.Dispose();
            OnPropertyChanged(nameof(HasOutput));
        }
    }

    public bool HasOutput => _master is not null;
    public bool HasNoApps => Apps.Count == 0;

    public string AppsSummary => Apps.Count switch
    {
        0 => Loc.T("Aucune application ne joue de son"),
        1 => Loc.T("1 application"),
        var n => Loc.F("{0} applications", n),
    };

    /// <summary>Choisir une sortie ici la rend sortie par défaut de Windows.</summary>
    public OutputDevice? SelectedOutput
    {
        get => _selectedOutput;
        set
        {
            if (!SetProperty(ref _selectedOutput, value) || _applyingSystemState || value is null || value.Id == _defaultId)
                return;

            try
            {
                _audio.SetDefaultOutput(value.Id);
            }
            catch (COMException)
            {
                // Refusé par Windows : on revient à la sortie réelle au prochain passage.
            }
            RefreshOutputs();
        }
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    private void OnTick()
    {
        _tick++;

        if (_tick % RefreshEvery == 0)
            Refresh();
        else if (_tick % SyncEvery == 0)
        {
            _master?.Sync();
            foreach (var app in Apps)
                app.Sync();
        }

        _master?.TickPeak();
        foreach (var app in Apps)
            app.TickPeak();
    }

    private void Refresh()
    {
        RefreshOutputs();
        RefreshApps();
    }

    private void RefreshOutputs()
    {
        IReadOnlyList<OutputDevice> outputs;
        string? defaultId;
        try
        {
            outputs = _audio.GetOutputs();
            defaultId = _audio.GetDefaultOutputId();
        }
        catch (COMException)
        {
            return; // Service audio occupé : on réessaie à la seconde suivante.
        }
        _outputList = outputs;

        _applyingSystemState = true;
        try
        {
            if (!outputs.SequenceEqual(Outputs))
            {
                Outputs.Clear();
                foreach (var output in outputs)
                    Outputs.Add(output);
            }

            if (defaultId != _defaultId || (_master is null) != (defaultId is null))
            {
                _defaultId = defaultId;
                Master = defaultId is null ? null : OpenMaster();
            }
            else
            {
                _master?.Sync();
            }

            SelectedOutput = Outputs.FirstOrDefault(o => o.Id == _defaultId);
        }
        finally
        {
            _applyingSystemState = false;
        }
    }

    private MasterChannel? OpenMaster()
    {
        var endpoint = _audio.OpenDefaultOutput();
        return endpoint is null ? null : new MasterChannel(endpoint);
    }

    private void RefreshApps()
    {
        IReadOnlyCollection<AudioSession> sessions;
        try { sessions = _audio.RefreshSessions(_outputList); }
        catch (COMException) { return; }

        var groups = sessions
            .Select(s => (Session: s, Path: s.IsSystemSounds ? null : NativeMethods.GetProcessPath(s.ProcessId)))
            .GroupBy(x => AppChannel.GroupKey(x.Session, x.Path))
            .ToDictionary(g => g.Key, g => g.ToList());

        // Retirer les apps qui ne jouent plus.
        for (var i = Apps.Count - 1; i >= 0; i--)
        {
            if (!groups.ContainsKey(Apps[i].Key))
                Apps.RemoveAt(i);
        }

        foreach (var (key, members) in groups)
        {
            var list = members.Select(m => m.Session).ToList();
            var existing = Apps.FirstOrDefault(a => a.Key == key);
            if (existing is not null)
            {
                existing.UpdateSessions(list);
                continue;
            }

            var first = members[0];
            var app = new AppChannel(key, AppChannel.ResolveName(first.Session, first.Path), first.Path, list);
            InsertSorted(app);
        }

        OnPropertyChanged(nameof(HasNoApps));
        OnPropertyChanged(nameof(AppsSummary));
    }

    // Ordre alphabétique, sons système toujours en dernier.
    private void InsertSorted(AppChannel app)
    {
        static (bool, string) SortKey(AppChannel a) => (a.Key == "system", a.Name);

        var index = 0;
        while (index < Apps.Count && Comparer<(bool, string)>.Default.Compare(SortKey(Apps[index]), SortKey(app)) <= 0)
            index++;
        Apps.Insert(index, app);
    }

    public void Dispose()
    {
        _timer.Stop();
        Apps.Clear();
        Master = null;
        _audio.Dispose();
    }
}
