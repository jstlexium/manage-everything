using AppBureau.Apps;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Une ligne de l'onglet « Démarrage ». L'interrupteur appelle le ViewModel, qui écrit l'état.</summary>
public sealed class StartupItem : ObservableObject
{
    private readonly Func<StartupItem, bool, Task> _toggle;
    private ImageSource? _icon;
    private bool _isEnabled;
    private bool _isBusy;

    public StartupItem(StartupEntry entry, Func<StartupItem, bool, Task> toggle)
    {
        Entry = entry;
        _toggle = toggle;
        _isEnabled = entry.IsEnabled;
        if (entry.IconPath is { } icon)
            _ = LoadIconAsync(icon);
    }

    public StartupEntry Entry { get; private set; }
    public string Name => Entry.Name;

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (Entry.IsMissing)
                parts.Add(Loc.T("Fichier introuvable"));
            else if (!string.IsNullOrEmpty(Entry.Publisher))
                parts.Add(Entry.Publisher);
            parts.Add(StartupService.SourceLabel(Entry.Source));
            if (Entry.IsLocked)
                parts.Add(Loc.T("imposé par une stratégie"));
            return string.Join(" · ", parts);
        }
    }

    public string Tooltip => Entry.ExePath ?? Entry.IconPath ?? Entry.Name;

    public bool NeedsAdmin => Entry.NeedsAdmin;

    /// <summary>Lié en TwoWay à l'interrupteur : un changement venu de l'interface lance l'écriture.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value || _isBusy)
                return;
            _isEnabled = value;
            OnPropertyChanged();
            _ = _toggle(this, value);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(CanToggle));
        }
    }

    public bool CanToggle => !_isBusy && !Entry.IsLocked;

    /// <summary>État réel après écriture (ou retour en arrière si elle a échoué).</summary>
    public void SetState(bool enabled)
    {
        Entry = Entry with { IsEnabled = enabled };
        if (SetProperty(ref _isEnabled, enabled, nameof(IsEnabled)))
            return;
        // Valeur identique côté modèle mais l'interrupteur a peut-être bougé : on le resynchronise.
        OnPropertyChanged(nameof(IsEnabled));
    }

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

    private async Task LoadIconAsync(string path) => Icon = await IconLoader.LoadAsync(path);
}
