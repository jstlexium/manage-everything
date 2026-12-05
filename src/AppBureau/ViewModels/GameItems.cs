using System.Globalization;
using AppBureau.Games;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace AppBureau.ViewModels;

/// <summary>Outils d'affichage communs aux boutiques.</summary>
internal static class GameFormat
{
    public static string Price(int amount) => amount.ToString("N0", Loc.Culture);

    /// <summary>« 5 h 12 min », « 2 j 4 h », « 42 s ».</summary>
    public static string Countdown(TimeSpan left)
    {
        if (left <= TimeSpan.Zero)
            return Loc.T("maintenant");
        if (left.TotalDays >= 1)
            return Loc.F("{0} j {1} h", (int)left.TotalDays, left.Hours);
        if (left.TotalHours >= 1)
            return Loc.F("{0} h {1:00} min", (int)left.TotalHours, left.Minutes);
        if (left.TotalMinutes >= 1)
            return Loc.F("{0} min {1:00} s", left.Minutes, left.Seconds);
        return Loc.F("{0} s", left.Seconds);
    }

    /// <summary>Compte à rebours détaillé, à la seconde : « 5 h 59 min 32 s », « 2 j 4 h 12 min ».</summary>
    public static string CountdownLong(TimeSpan left)
    {
        if (left <= TimeSpan.Zero)
            return Loc.T("maintenant");
        if (left.TotalDays >= 1)
            return Loc.F("{0} j {1} h {2:00} min", (int)left.TotalDays, left.Hours, left.Minutes);
        if (left.TotalHours >= 1)
            return Loc.F("{0} h {1:00} min {2:00} s", (int)left.TotalHours, left.Minutes, left.Seconds);
        if (left.TotalMinutes >= 1)
            return Loc.F("{0} min {1:00} s", left.Minutes, left.Seconds);
        return Loc.F("{0} s", left.Seconds);
    }

    /// <summary>Moment d'une réinitialisation, en heure locale : « aujourd'hui à 18:00 », « demain à 01:00 », « mardi 2 déc. à 01:00 ».</summary>
    public static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        var time = local.ToString("t", Loc.Culture);
        var days = (local.Date - DateTime.Now.Date).Days;
        return days switch
        {
            0 => Loc.F("aujourd'hui à {0}", time),
            1 => Loc.F("demain à {0}", time),
            _ => Loc.F("{0} à {1}", local.ToString(Loc.IsEnglish ? "ddd, MMM d" : "dddd d MMM", Loc.Culture), time),
        };
    }

    public static ImageSource? Image(string? url, int width) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new BitmapImage(uri) { DecodePixelWidth = width, DecodePixelType = DecodePixelType.Logical }
            : null;

    /// <summary>Couleur « RRGGBBAA » (format des deux API) ; l'alpha est ignoré.</summary>
    public static Color? Hex(string? rrggbbaa)
    {
        if (rrggbbaa is not { Length: >= 6 })
            return null;
        if (!uint.TryParse(rrggbbaa.AsSpan(0, 6), NumberStyles.HexNumber, null, out var rgb))
            return null;
        return Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}

/// <summary>Une vignette de la boutique Fortnite.</summary>
public sealed class ShopOfferItem
{
    private ImageSource? _image;

    public ShopOfferItem(FortniteOffer offer, ImageSource? vbuckIcon)
    {
        Offer = offer;
        VbuckIcon = vbuckIcon;
    }

    public FortniteOffer Offer { get; }
    public string Name => Offer.Name;
    public override string ToString() => Name; // nom lu par le lecteur d'écran
    public string Type => Offer.Type;
    public string PriceText => GameFormat.Price(Offer.FinalPrice);
    public string RegularPriceText => GameFormat.Price(Offer.RegularPrice);
    public bool HasDiscount => Offer.RegularPrice > Offer.FinalPrice;
    public string? Banner => Offer.Banner;
    public bool HasBanner => !string.IsNullOrWhiteSpace(Offer.Banner);
    public bool HasVideo => Offer.VideoId is not null;
    public ImageSource? VbuckIcon { get; }
    public ImageSource? Image => _image ??= GameFormat.Image(Offer.ImageUrl, 180);

    /// <summary>Fond de la vignette : couleurs de l'offre dans la boutique du jeu, sinon couleur de rareté.</summary>
    public Brush Background
    {
        get
        {
            var top = GameFormat.Hex(Offer.Color1) ?? RarityColor(Offer.Rarity);
            var bottom = GameFormat.Hex(Offer.Color2) ?? Darker(top);
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
            brush.GradientStops.Add(new GradientStop { Color = bottom, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = top, Offset = 1 });
            return brush;
        }
    }

    private static Color RarityColor(string rarity) => rarity switch
    {
        "legendary" => Color.FromArgb(255, 0xB8, 0x5E, 0x22),
        "epic" => Color.FromArgb(255, 0x7A, 0x34, 0xB0),
        "rare" => Color.FromArgb(255, 0x2A, 0x6F, 0xC0),
        "uncommon" => Color.FromArgb(255, 0x4E, 0x8C, 0x24),
        "icon" => Color.FromArgb(255, 0x1F, 0x8E, 0x9C),
        "marvel" => Color.FromArgb(255, 0xA8, 0x26, 0x26),
        "dc" => Color.FromArgb(255, 0x2B, 0x4A, 0x9C),
        "gaminglegends" => Color.FromArgb(255, 0x3B, 0x2F, 0x8C),
        _ => Color.FromArgb(255, 0x4A, 0x4A, 0x58),
    };

    private static Color Darker(Color c) => Color.FromArgb(255, (byte)(c.R * 0.45), (byte)(c.G * 0.45), (byte)(c.B * 0.45));
}

/// <summary>Une rubrique de la boutique Fortnite (« Pistes musicales », un pack d'artiste…).</summary>
public sealed class ShopSection(string name, List<ShopOfferItem> items)
{
    public string Name { get; } = name;
    public override string ToString() => Name;
    public List<ShopOfferItem> Items { get; } = items;
    public string CountText => Loc.Plural(Items.Count, "{0} offre", "{0} offres");
}

/// <summary>Un skin de la boutique Valorant (offre du jour ou marché nocturne).</summary>
public sealed class ValorantSkinItem(ValorantSkin skin, bool hidden = false) : ObservableObject
{
    private ImageSource? _image;
    private ImageSource? _tierIcon;
    private bool _hidden = hidden;

    /// <summary>Carte du marché nocturne pas encore retournée.</summary>
    public bool IsHidden
    {
        get => _hidden;
        set
        {
            if (SetProperty(ref _hidden, value))
                OnPropertyChanged(nameof(IsShown));
        }
    }

    public bool IsShown => !_hidden;

    public ValorantSkin Skin { get; } = skin;
    public string Name => Skin.Name;
    public override string ToString() => Name;
    public string PriceText => Skin.Price > 0 ? GameFormat.Price(Skin.Price) : "—";
    public string BasePriceText => GameFormat.Price(Skin.BasePrice);
    public bool HasDiscount => Skin.BasePrice > Skin.Price && Skin.Price > 0;
    public string DiscountText => Skin.DiscountPercent > 0 ? $"-{Skin.DiscountPercent} %" : "";
    public bool HasDiscountBadge => Skin.DiscountPercent > 0;
    public ImageSource? Image => _image ??= GameFormat.Image(Skin.ImageUrl, 360);
    public ImageSource? TierIcon => _tierIcon ??= GameFormat.Image(Skin.TierIcon, 24);

    public Brush Accent => new SolidColorBrush(GameFormat.Hex(Skin.TierColor) ?? Color.FromArgb(255, 0x8B, 0x7C, 0xF6));

    public Brush Glow
    {
        get
        {
            var c = GameFormat.Hex(Skin.TierColor) ?? Color.FromArgb(255, 0x8B, 0x7C, 0xF6);
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x40, c.R, c.G, c.B), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x08, c.R, c.G, c.B), Offset = 1 });
            return brush;
        }
    }
}

/// <summary>Un pack mis en avant dans la boutique Valorant.</summary>
public sealed class ValorantBundleItem(ValorantBundle bundle) : ObservableObject
{
    private ImageSource? _image;
    private string _countdown = "";

    public ValorantBundle Bundle { get; } = bundle;
    public string Name => Bundle.Name;
    public string PriceText => Bundle.Price > 0 ? GameFormat.Price(Bundle.Price) : "—";
    public string BasePriceText => GameFormat.Price(Bundle.BasePrice);
    public bool HasDiscount => Bundle.BasePrice > Bundle.Price && Bundle.Price > 0;
    // Image absente (boutique gardée d'une lecture ratée) : même adresse que valorant-api donne pour chaque pack.
    public ImageSource? Image => _image ??= GameFormat.Image(Bundle.ImageUrl ?? $"https://media.valorant-api.com/bundles/{Bundle.Id}/displayicon.png", 640);

    public string Countdown
    {
        get => _countdown;
        private set => SetProperty(ref _countdown, value);
    }

    public void Tick(DateTimeOffset now) =>
        Countdown = Loc.F("Encore {0}", GameFormat.Countdown(Bundle.EndsAt - now));
}

/// <summary>Un objet dans la fiche d'une offre Fortnite (contenu d'un pack).</summary>
public sealed class FortniteContentItem(FortniteItemInfo info)
{
    private ImageSource? _icon;

    public FortniteItemInfo Info { get; } = info;
    public string Name => Info.Name;
    public override string ToString() => Name;
    public string Type => Info.Type;
    public bool HasVideo => Info.VideoId is not null;
    public ImageSource? Icon => _icon ??= GameFormat.Image(Info.Icon, 64);
}

/// <summary>Un jeu de la liste à gauche de la page Jeux.</summary>
public sealed class GameEntry(string key, string name, string glyph) : ObservableObject
{
    private ImageSource? _icon;
    private string _subtitle = "";

    public string Key { get; } = key;
    public string Name { get; } = name;
    public override string ToString() => Name;

    /// <summary>Icône de secours tant que celle du jeu installé n'est pas chargée.</summary>
    public string Glyph { get; } = glyph;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (SetProperty(ref _icon, value))
                OnPropertyChanged(nameof(HasNoIcon));
        }
    }

    public bool HasNoIcon => _icon is null;

    public string Subtitle
    {
        get => _subtitle;
        set => SetProperty(ref _subtitle, value);
    }
}

/// <summary>Une ligne de la fiche Valorant : niveau, variante de couleur ou objet d'un pack.</summary>
public sealed class ValorantVariantItem(string name, string type, string? image, string? icon, string? video, string? skinLevelId = null,
    string? youTubeId = null, bool owned = false)
{
    /// <summary>Objet d'un pack déjà possédé : grisé dans la liste.</summary>
    public double Opacity => owned ? 0.45 : 1;
    private ImageSource? _icon;
    private ImageSource? _image;

    public string Name { get; } = name;
    public string Type { get; } = type;
    public override string ToString() => Name;
    public string? Video { get; } = video;

    /// <summary>Vidéo de présentation complète sur YouTube (lue dans le lecteur YouTube de la fiche).</summary>
    public string? YouTubeId { get; } = youTubeId;

    public bool HasVideo => !string.IsNullOrEmpty(Video) || YouTubeId is not null;

    /// <summary>Skin d'un pack : un clic charge ses vidéos.</summary>
    public string? SkinLevelId { get; } = skinLevelId;

    public ImageSource? Icon => _icon ??= GameFormat.Image(icon ?? image, 64);
    public ImageSource? Image => _image ??= GameFormat.Image(image, 1024);
}
