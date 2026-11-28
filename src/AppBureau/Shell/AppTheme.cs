using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.Shell;

/// <summary>
/// Apparence sombre / claire. Les couleurs sont dans Themes/Theme.xaml (dictionnaires « Dark » et « Light ») ;
/// en XAML, toujours {ThemeResource …} pour qu'elles suivent le changement à chaud.
/// </summary>
public static class AppTheme
{
    private static ElementTheme _current = AppSettings.Current.Theme == "Light" ? ElementTheme.Light : ElementTheme.Dark;

    /// <summary>Prévenu après un changement d'apparence.</summary>
    public static event Action? Changed;

    public static ElementTheme Current
    {
        get => _current;
        set
        {
            var theme = value == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            if (theme == _current)
                return;
            _current = theme;
            AppSettings.Current.Theme = theme == ElementTheme.Light ? "Light" : "Dark";
            AppSettings.Current.Save();
            Changed?.Invoke();
        }
    }

    public static bool IsLight => _current == ElementTheme.Light;

    /// <summary>Thème de départ de l'application (fixé avant la création de la fenêtre).</summary>
    public static ApplicationTheme StartupTheme => IsLight ? ApplicationTheme.Light : ApplicationTheme.Dark;

    /// <summary>
    /// Pinceau du thème courant, pour les éléments construits en code.
    /// (Application.Current.Resources[clé] rendrait toujours le thème du lancement.)
    /// </summary>
    public static Brush Brush(string key) => (Brush)Resource(key);

    public static object Resource(string key)
    {
        var themeName = IsLight ? "Light" : "Dark";
        var app = Application.Current.Resources;
        for (var i = app.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var dict = app.MergedDictionaries[i];
            if (dict.ThemeDictionaries.TryGetValue(themeName, out var theme)
                && theme is ResourceDictionary themed
                && themed.TryGetValue(key, out var value))
                return value;
        }
        return app[key];
    }

    /// <summary>Couleurs des boutons réduire / agrandir / fermer de la barre de titre.</summary>
    public static void ApplyCaptionButtons(Microsoft.UI.Windowing.AppWindowTitleBar titleBar)
    {
        var light = IsLight;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = light ? Color.FromArgb(255, 0x1F, 0x1F, 0x28) : Color.FromArgb(255, 0xF2, 0xF2, 0xF5);
        titleBar.ButtonInactiveForegroundColor = light ? Color.FromArgb(255, 0x9A, 0x9A, 0xA8) : Color.FromArgb(255, 0x6E, 0x6E, 0x7D);
        titleBar.ButtonHoverBackgroundColor = light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x14, 255, 255, 255);
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonPressedBackgroundColor = light ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x24, 255, 255, 255);
        titleBar.ButtonPressedForegroundColor = titleBar.ButtonForegroundColor;
    }
}
