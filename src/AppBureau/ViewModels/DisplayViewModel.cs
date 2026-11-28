using System.Collections.ObjectModel;
using AppBureau.Display;

namespace AppBureau.ViewModels;

/// <summary>État de la page Écran : la liste des écrans et l'écran sélectionné.</summary>
public sealed class DisplayViewModel : ObservableObject, IDisposable
{
    private readonly DisplayService _service = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private MonitorItem? _selected;
    private bool _changingMode;

    public DisplayViewModel()
    {
        foreach (var display in _service.GetDisplays())
            Monitors.Add(new MonitorItem(display, _service, this) { Number = Monitors.Count + 1 });
        _selected = Monitors.FirstOrDefault();

        // Résolution, orientation et échelle peuvent changer ailleurs (Paramètres Windows, panneau NVIDIA, jeu) :
        // on relit chaque seconde.
        _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) =>
        {
            if (_changingMode)
                return;
            foreach (var monitor in Monitors)
                monitor.RefreshFromWindows();
        };
        _timer.Start();
    }

    public ObservableCollection<MonitorItem> Monitors { get; } = [];

    public MonitorItem? SelectedMonitor
    {
        get => _selected;
        set
        {
            // La liste peut renvoyer null pendant une mise à jour : on garde l'écran courant.
            if (value is not null)
                SetProperty(ref _selected, value);
        }
    }

    /// <summary>
    /// Fourni par la page : affiche « Garder ces paramètres ? » et renvoie true pour garder.
    /// Sans réponse dans le délai, la page renvoie false.
    /// </summary>
    public Func<Task<bool>>? ConfirmModeChange { get; set; }

    internal Task ChangeModeAsync(MonitorItem monitor, DisplayMode target)
    {
        var previous = monitor.CurrentMode;
        return ApplyWithConfirmAsync(
            () => _service.SetMode(monitor.GdiName, target),
            () => previous is { } mode && _service.SetMode(monitor.GdiName, mode));
    }

    internal Task ChangeOrientationAsync(MonitorItem monitor, int orientation)
    {
        var previous = _service.GetOrientation(monitor.GdiName);
        return ApplyWithConfirmAsync(
            () => _service.SetOrientation(monitor.GdiName, orientation),
            () => _service.SetOrientation(monitor.GdiName, previous));
    }

    internal Task SetPrimaryAsync(MonitorItem monitor)
    {
        var all = Monitors.Select(m => m.GdiName).ToList();
        var previous = Monitors.FirstOrDefault(m => m.IsPrimary)?.GdiName;
        return ApplyWithConfirmAsync(
            () => _service.SetPrimary(monitor.GdiName, all),
            () => previous is not null && _service.SetPrimary(previous, all));
    }

    /// <summary>
    /// Applique un changement d'affichage, puis « Garder ces paramètres ? » comme Windows :
    /// sans confirmation dans le délai, on rétablit. Un changement à la fois.
    /// </summary>
    private async Task ApplyWithConfirmAsync(Func<bool> apply, Func<bool> revert)
    {
        if (_changingMode)
        {
            ReloadAll(); // remet les listes sur l'état réel
            return;
        }

        _changingMode = true;
        try
        {
            var applied = apply();
            ReloadAll();
            if (!applied)
                return;

            var keep = ConfirmModeChange is null || await ConfirmModeChange();
            if (!keep)
            {
                revert();
                ReloadAll();
            }
        }
        finally
        {
            _changingMode = false;
        }
    }

    // Un changement sur un écran peut décaler les autres (position, écran principal) : on relit tout.
    private void ReloadAll()
    {
        var primary = _service.GetDisplays().FirstOrDefault(d => d.IsPrimary)?.GdiName;
        foreach (var monitor in Monitors)
            monitor.Reload(isPrimary: string.Equals(monitor.GdiName, primary, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var monitor in Monitors)
            monitor.Dispose();
    }
}
