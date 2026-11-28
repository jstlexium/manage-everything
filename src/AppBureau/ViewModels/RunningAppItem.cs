using AppBureau.Apps;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Une ligne de l'onglet « En cours » : un programme et ses processus.</summary>
public sealed class RunningAppItem : ObservableObject
{
    private RunningApp _app;
    private ImageSource? _icon;
    private bool _isBusy;
    private bool _needsForce;
    private bool _startsAtLogon;

    public RunningAppItem(RunningApp app)
    {
        _app = app;
        _ = LoadIconAsync();
    }

    public string Key => _app.Key;
    public string ExePath => _app.ExePath;
    public string Name => _app.Name;
    public AppKind Kind => _app.Kind;
    public IReadOnlyList<ProcessRef> Processes => _app.Processes;

    public string Subtitle
    {
        get
        {
            var n = _app.Processes.Count;
            var text = (n == 1 ? Loc.T("1 processus") : Loc.F("{0} processus", n)) + " · " + FormatBytes(_app.PrivateBytes);
            return _startsAtLogon ? text + " · " + Loc.T("se lance au démarrage") : text;
        }
    }

    public bool StartsAtLogon
    {
        get => _startsAtLogon;
        set
        {
            if (SetProperty(ref _startsAtLogon, value))
                OnPropertyChanged(nameof(Subtitle));
        }
    }

    /// <summary>Une fenêtre a refusé de se fermer (ou a demandé d'enregistrer) : il faut forcer.</summary>
    public bool NeedsForce
    {
        get => _needsForce;
        set
        {
            if (SetProperty(ref _needsForce, value))
                OnPropertyChanged(nameof(ActionLabel));
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!SetProperty(ref _isBusy, value))
                return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(ActionLabel));
        }
    }

    public bool IsIdle => !_isBusy;

    public string ActionLabel => _isBusy ? Loc.T("Fermeture…") : _needsForce ? Loc.T("Forcer") : Loc.T("Fermer");

    public string ActionTooltip => Kind == AppKind.Window
        ? Loc.T("Ferme ses fenêtres, comme la croix. Elle peut te demander d'enregistrer.")
        : Loc.T("Termine le programme (comme « Fin de tâche »).");

    public ImageSource? Icon
    {
        get => _icon;
        private set
        {
            if (!SetProperty(ref _icon, value))
                return;
            OnPropertyChanged(nameof(HasIcon));
            OnPropertyChanged(nameof(HasNoIcon));
        }
    }

    public bool HasIcon => _icon is not null;
    public bool HasNoIcon => _icon is null;

    public void Update(RunningApp app)
    {
        var kindChanged = app.Kind != _app.Kind;
        var subtitleChanged = app.Processes.Count != _app.Processes.Count || app.PrivateBytes != _app.PrivateBytes;
        _app = app;
        if (subtitleChanged)
            OnPropertyChanged(nameof(Subtitle));
        if (kindChanged)
        {
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(ActionTooltip));
        }
    }

    public static string FormatBytes(long bytes)
    {
        var mb = bytes / (1024.0 * 1024.0);
        return mb >= 1024 ? Loc.F("{0:0.0} Go", mb / 1024) : Loc.F("{0:0} Mo", mb);
    }

    private async Task LoadIconAsync() => Icon = await IconLoader.LoadAsync(_app.ExePath);
}
