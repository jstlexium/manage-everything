using System.Globalization;
using AppBureau.Wallpaper;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppBureau.ViewModels;

/// <summary>Une vignette de la recherche Workshop.</summary>
public sealed class WorkshopItem : ObservableObject
{
    private static CultureInfo Fr => Loc.Culture;
    private ImageSource? _preview;
    private bool _isInstalled;

    public WorkshopItem(WorkshopResult result) => Result = result;

    public WorkshopResult Result { get; }
    public string Id => Result.Id;
    public string Title => Result.Title;

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            var type = Result.Type switch
            {
                "scene" => Loc.T("Scène"),
                "video" => Loc.T("Vidéo"),
                "web" => "Web",
                "application" => "Application",
                _ => null,
            };
            if (type is not null)
                parts.Add(type);
            if (Result.Subscriptions > 0)
                parts.Add(Loc.F("{0} abonnés", Compact(Result.Subscriptions)));
            if (Result.FileSize > 0)
                parts.Add(Size(Result.FileSize));
            return string.Join(" · ", parts);
        }
    }

    public ImageSource? Preview => _preview ??= Result.PreviewUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        ? new BitmapImage(uri) { DecodePixelWidth = 360, DecodePixelType = DecodePixelType.Logical }
        : null;

    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (SetProperty(ref _isInstalled, value))
                OnPropertyChanged(nameof(IsNotInstalled));
        }
    }

    public bool IsNotInstalled => !_isInstalled;

    private static string Compact(long n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000.0).ToString("0.#", Fr) + " M",
        >= 1_000 => (n / 1_000.0).ToString("0.#", Fr) + " k",
        _ => n.ToString(Fr),
    };

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.#", Fr) + Loc.T(" Go"),
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", Fr) + Loc.T(" Mo"),
        _ => Math.Max(1, bytes / 1024).ToString(Fr) + Loc.T(" Ko"),
    };
}
