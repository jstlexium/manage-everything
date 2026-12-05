using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.Shell;

/// <summary>
/// Thèmes complets proposés par le bouton « Thème » de la barre de titre : une teinte de fond,
/// un accent, et l'apparence (sombre ou claire). Les surfaces, textes et dégradés sont calculés
/// à partir de ces couleurs, puis posés par-dessus Themes/Theme.xaml (dictionnaire fusionné en dernier).
/// « Ambre » et « Clair » = les couleurs d'origine de Theme.xaml, sans rien poser par-dessus.
/// </summary>
public static class AppPalettes
{
    /// <param name="Bg">Fond de la coque ; les autres surfaces en sont dérivées.</param>
    public sealed record Palette(string Id, string Name, bool Light, Color Bg, Color Accent);

    public static readonly Palette[] All =
    [
        new("ambre", "Ambre", false, Hex(0x0D1218), Hex(0xF5A524)),
        new("noir", "Noir", false, Hex(0x000000), Hex(0xFFFFFF)),
        new("nuit", "Nuit", false, Hex(0x070B16), Hex(0x7AA2FF)),
        new("citron", "Citron", false, Hex(0x090A0B), Hex(0xC6F432)),
        new("violet", "Violet", false, Hex(0x0C0A14), Hex(0xA78BFA)),
        new("sakura", "Sakura", false, Hex(0x120A0E), Hex(0xFF8FB8)),
        new("clair", "Clair", true, Hex(0xE7ECF0), Hex(0xA65A00)),
        new("lavande", "Lavande", true, Hex(0xEEECF4), Hex(0x6D4AE0)),
        new("papier", "Papier", true, Hex(0xF2EEE8), Hex(0xC2410C)),
    ];

    private static ResourceDictionary? _applied;

    /// <summary>Thème enregistré ; un ancien réglage sans thème garde son apparence sombre / claire.</summary>
    public static Palette Current =>
        All.FirstOrDefault(p => p.Id == AppSettings.Current.Palette)
        ?? (AppSettings.Current.Theme == "Light" ? All.First(p => p.Light) : All[0]);

    /// <summary>Enregistre le thème et règle l'apparence sombre / claire qui va avec.</summary>
    public static void Select(Palette palette)
    {
        AppSettings.Current.Palette = palette.Id;
        AppTheme.Current = palette.Light ? ElementTheme.Light : ElementTheme.Dark; // enregistre aussi les réglages
        AppSettings.Current.Save();
        Apply();
    }

    /// <summary>
    /// Remplace les couleurs du thème courant dans les ressources de l'app. Les {ThemeResource} déjà posés
    /// ne se relisent qu'au prochain changement d'apparence : la fenêtre en force un (MainWindow.ApplyPalette).
    /// </summary>
    public static void Apply()
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_applied is not null)
            merged.Remove(_applied);
        _applied = null;

        var p = Current;
        if (p.Id is "ambre" or "clair") // couleurs d'origine de Theme.xaml
            return;
        var colors = new ResourceDictionary();
        colors.ThemeDictionaries[p.Light ? "Light" : "Dark"] = p.Light ? BuildLight(p) : BuildDark(p);
        merged.Add(colors);
        _applied = colors;
    }

    private static ResourceDictionary BuildDark(Palette p)
    {
        var bg = p.Bg;
        var a = p.Accent;
        var d = new ResourceDictionary();
        AccentRamp(d, a, Mix(a, White, 0.15), a, Mix(a, White, 0.35), Mix(a, Black, 0.15), Mix(a, Black, 0.30), Mix(a, Black, 0.45));

        d["AppShellBrush"] = Solid(WithAlpha(bg, 0xF2));
        Surfaces(d,
            content: Mix(bg, White, 0.03), panel: Mix(bg, White, 0.06), panelHeader: Mix(bg, White, 0.08),
            panelBorder: Mix(bg, White, 0.13), viewport: Mix(bg, White, 0.015), card: Mix(bg, White, 0.085),
            cardHover: Mix(bg, White, 0.11), cardBorder: Mix(bg, White, 0.15), divider: Mix(bg, White, 0.10),
            text: [Mix(bg, White, 0.94), Mix(bg, White, 0.64), Mix(bg, White, 0.40)]);

        AccentBrushes(d, p, subtle: 0x1A, soft: 0x33, selected: 0x1F, badge: Mix(a, White, 0.40),
            meter: [Mix(a, Black, 0.30), a, Mix(a, White, 0.55)]);
        return d;
    }

    private static ResourceDictionary BuildLight(Palette p)
    {
        var bg = p.Bg;
        var a = p.Accent;
        var d = new ResourceDictionary();
        AccentRamp(d, a, Mix(a, White, 0.12), Mix(a, White, 0.25), Mix(a, White, 0.45), Mix(a, Black, 0.12), Mix(a, Black, 0.25), Mix(a, Black, 0.40));

        d["AppShellBrush"] = Solid(WithAlpha(bg, 0xF2));
        Surfaces(d,
            content: Mix(bg, White, 0.60), panel: White, panelHeader: Mix(bg, White, 0.85),
            panelBorder: Mix(bg, Black, 0.08), viewport: Mix(bg, White, 0.30), card: Mix(bg, White, 0.70),
            cardHover: Mix(bg, White, 0.45), cardBorder: Mix(bg, Black, 0.09), divider: Mix(bg, Black, 0.05),
            text: [Mix(bg, Black, 0.92), Mix(bg, Black, 0.66), Mix(bg, Black, 0.45)]);

        AccentBrushes(d, p, subtle: 0x14, soft: 0x29, selected: 0x1A, badge: Mix(a, Black, 0.25),
            meter: [Mix(a, Black, 0.20), a, Mix(a, White, 0.40)]);
        return d;
    }

    private static void AccentRamp(ResourceDictionary d, params Color[] ramp)
    {
        string[] keys = ["SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
                         "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];
        for (var i = 0; i < keys.Length; i++)
            d[keys[i]] = ramp[i];
    }

    private static void Surfaces(ResourceDictionary d, Color content, Color panel, Color panelHeader, Color panelBorder,
        Color viewport, Color card, Color cardHover, Color cardBorder, Color divider, Color[] text)
    {
        d["AppContentBrush"] = Solid(content);
        d["AppPageHeaderBrush"] = Solid(content);
        d["AppPanelBrush"] = Solid(panel);
        d["AppPanelHeaderBrush"] = Solid(panelHeader);
        d["AppPanelBorderBrush"] = Solid(panelBorder);
        d["AppViewportBrush"] = Solid(viewport);
        d["AppCardBrush"] = Solid(card);
        d["AppCardHoverBrush"] = Solid(cardHover);
        d["AppCardBorderBrush"] = Solid(cardBorder);
        d["AppDividerBrush"] = Solid(divider);
        d["AppTextPrimaryBrush"] = Solid(text[0]);
        d["AppTextSecondaryBrush"] = Solid(text[1]);
        d["AppTextTertiaryBrush"] = Solid(text[2]);
    }

    private static void AccentBrushes(ResourceDictionary d, Palette p, byte subtle, byte soft, byte selected, Color badge, Color[] meter)
    {
        var a = p.Accent;
        d["AppAccentBrush"] = Solid(a);
        d["AppAccentSubtleBrush"] = Solid(WithAlpha(a, subtle));
        d["AppAccentSoftBrush"] = Solid(WithAlpha(a, soft));
        d["AppNavItemSelectedBrush"] = Solid(WithAlpha(a, selected));
        d["AppBadgeTextBrush"] = Solid(badge);
        d["AppMeterBrush"] = Gradient(new(0, 0), new(1, 0), (meter[0], 0), (meter[2], 1));
        d["AppMeterVerticalBrush"] = Gradient(new(0, 1), new(0, 0), (meter[0], 0), (meter[1], 0.7), (meter[2], 1));
        d["AppGaugeStartColor"] = meter[0];
        d["AppGaugeEndColor"] = meter[2];
        d["AppAccentGlowBrush"] = Gradient(new(0, 0), new(1, 1), (WithAlpha(a, 0x2E), 0), (WithAlpha(a, 0x0A), 1));
    }

    private static readonly Color White = Colors.White;
    private static readonly Color Black = Colors.Black;

    private static Color Hex(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
    private static SolidColorBrush Solid(Color c) => new(c);

    /// <summary>Mélange <paramref name="a"/> vers <paramref name="b"/> (t = 0 : a, t = 1 : b).</summary>
    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static LinearGradientBrush Gradient(Windows.Foundation.Point start, Windows.Foundation.Point end, params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop { Color = color, Offset = offset });
        return brush;
    }
}
