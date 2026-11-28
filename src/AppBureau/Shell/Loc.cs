using System.Globalization;

namespace AppBureau.Shell;

/// <summary>
/// Traduction français / anglais. Le texte français sert de clé : <c>Loc.T("Actualiser")</c>
/// rend « Refresh » en anglais et le texte tel quel en français (ou s'il manque une traduction).
/// Les traductions sont dans Strings.En.cs. Côté XAML, voir <see cref="Tr"/>.
/// </summary>
public static class Loc
{
    private static string _language = AppSettings.Current.Language == "en" ? "en" : "fr";

    /// <summary>Prévenu après un changement de langue (les pages se rechargent, les textes XAML se mettent à jour).</summary>
    public static event Action? Changed;

    /// <summary>« fr » ou « en ».</summary>
    public static string Language
    {
        get => _language;
        set
        {
            var lang = value == "en" ? "en" : "fr";
            if (lang == _language)
                return;
            _language = lang;
            AppSettings.Current.Language = lang;
            AppSettings.Current.Save();
            Changed?.Invoke();
        }
    }

    public static bool IsEnglish => _language == "en";

    /// <summary>Culture des dates et nombres affichés.</summary>
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-US" : "fr-FR");

    /// <summary>Traduit un texte français.</summary>
    public static string T(string french) =>
        IsEnglish && Strings.En.TryGetValue(Strings.Key(french), out var english) ? english : french;

    /// <summary>Traduit un modèle français (« {0} écrans ») puis le remplit.</summary>
    public static string F(string frenchFormat, params object?[] args) =>
        string.Format(Culture, T(frenchFormat), args);

    /// <summary>Singulier ou pluriel : <c>Loc.Plural(n, "{0} écran", "{0} écrans")</c>.</summary>
    public static string Plural(long count, string singular, string plural) =>
        F(count is 1 or -1 || (!IsEnglish && count == 0) ? singular : plural, count);
}
