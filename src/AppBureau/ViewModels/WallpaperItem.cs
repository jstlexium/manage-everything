using AppBureau.Wallpaper;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppBureau.ViewModels;

/// <summary>Une vignette de la bibliothèque Wallpaper Engine.</summary>
public sealed class WallpaperItem : ObservableObject
{
    private ImageSource? _preview;
    private string _currentOn = "";

    public WallpaperItem(WallpaperInfo info)
    {
        Info = info;
        Key = WallpaperEngineService.NormalizeFolder(info.Folder);
    }

    public WallpaperInfo Info { get; }
    public string Key { get; }
    public string Title => Info.Title;

    public string TypeLabel => Info.Type switch
    {
        "scene" => Loc.T("Scène"),
        "video" => Loc.T("Vidéo"),
        "web" => "Web",
        "application" => "Application",
        _ => Loc.T("Autre"),
    };

    public string SourceLabel => Info.Source switch
    {
        WallpaperSource.MyProjects => Loc.T("Mes projets"),
        WallpaperSource.Default => Loc.T("Par défaut"),
        _ => "Workshop",
    };

    public string Subtitle => $"{TypeLabel} · {SourceLabel}";

    /// <summary>Créée à la demande : seules les vignettes visibles de la grille chargent leur image.</summary>
    public ImageSource? Preview => _preview ??= Info.PreviewPath is { } path
        ? new BitmapImage(new Uri(path)) { DecodePixelWidth = 360, DecodePixelType = DecodePixelType.Logical }
        : null;

    public bool IsWorkshop => Info.WorkshopId is not null;
    public bool HasPreview => Info.PreviewPath is not null;
    public Visibility NoPreviewVisibility => HasPreview ? Visibility.Collapsed : Visibility.Visible;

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

    private bool _isFavorite;
    public bool IsFavorite { get => _isFavorite; set => SetProperty(ref _isFavorite, value); }

    /// <summary>Place dans l'historique de Wallpaper Engine (0 = le plus récent), int.MaxValue sinon.</summary>
    public int RecentRank { get; set; } = int.MaxValue;

    /// <summary>Ordre d'origine (source puis titre), pour départager.</summary>
    public int Order { get; init; }
}
