using System.Text.Json.Serialization;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AppBureau.Music;

public enum TrackSource { YouTube, Spotify, Local }

/// <summary>
/// Un titre, d'où qu'il vienne : YouTube Music (Id = videoId), Spotify (Id = uri spotify:track:…)
/// ou un fichier téléchargé (Id = chemin complet).
/// </summary>
public sealed class MusicTrack
{
    public TrackSource Source { get; init; }
    public string Id { get; init; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public int DurationSeconds { get; init; }
    public string? CoverUrl { get; set; }

    /// <summary>Contexte Spotify (album / playlist) d'où vient le titre : la lecture enchaîne la suite.</summary>
    public string? SpotifyContext { get; init; }

    public override string ToString() => Artist.Length > 0 ? $"{Title} — {Artist}" : Title;

    [JsonIgnore]
    public string Subtitle => string.Join(" · ", new[] { Artist, Album }.Where(s => s.Length > 0));

    [JsonIgnore]
    public string DurationText => FormatTime(DurationSeconds);

    [JsonIgnore]
    public bool IsYouTube => Source == TrackSource.YouTube;

    private ImageSource? _cover;

    [JsonIgnore]
    public ImageSource? Cover => _cover ??= Image(CoverUrl, 96);

    /// <summary>Pochette lue dans le fichier (titres téléchargés).</summary>
    public void SetCover(ImageSource? image) => _cover = image;

    [JsonIgnore]
    public bool HasNoCover => Cover is null;

    public static ImageSource? Image(string? url, int width)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        return new BitmapImage(uri) { DecodePixelWidth = width, DecodePixelType = DecodePixelType.Logical };
    }

    public static string FormatTime(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds))
            return "0:00";
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    /// <summary>« 3:45 » ou « 1:02:03 » → secondes.</summary>
    public static int ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;
        var total = 0;
        foreach (var part in text.Trim().Split(':'))
        {
            if (!int.TryParse(part, out var n))
                return 0;
            total = total * 60 + n;
        }
        return total;
    }

    /// <summary>Plus grande vignette YouTube Music : l'URL finit par =w120-h120… qu'on remplace.</summary>
    public static string? BigThumbnail(string? url, int size = 544)
    {
        if (url is null)
            return null;
        var i = url.LastIndexOf("=w", StringComparison.Ordinal);
        return i > 0 && url.Contains("googleusercontent", StringComparison.Ordinal) ? $"{url[..i]}=w{size}-h{size}-l90-rj" : url;
    }
}
