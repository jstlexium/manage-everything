using Microsoft.UI.Xaml.Media;

namespace AppBureau.ViewModels;

/// <summary>Un écran dans la carte « En cours » : son fond actuel, et s'il est l'écran visé.</summary>
public sealed class ScreenSlot : ObservableObject
{
    private string _title = Loc.T("Aucun fond");
    private ImageSource? _preview;
    private bool _isTarget;

    private readonly string? _label;

    public ScreenSlot(int index, string? label = null)
    {
        Index = index;
        _label = label;
    }

    public int Index { get; }
    public string Label => _label ?? Loc.F("Écran {0}", Index + 1);

    public string Title { get => _title; set => SetProperty(ref _title, value); }
    public ImageSource? Preview { get => _preview; set => SetProperty(ref _preview, value); }

    public bool IsTarget
    {
        get => _isTarget;
        set
        {
            if (SetProperty(ref _isTarget, value))
                OnPropertyChanged(nameof(TargetOpacity));
        }
    }

    /// <summary>Les écrans non visés sont estompés.</summary>
    public double TargetOpacity => _isTarget ? 1.0 : 0.55;
}
