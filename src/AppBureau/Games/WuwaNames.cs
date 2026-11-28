namespace AppBureau.Games;

/// <summary>
/// Noms de Wuthering Waves dans la langue de l'app. Le wiki ne les donne qu'en anglais ; la table française
/// (WuwaNames.Fr.cs) vient des textes du jeu. Un nom absent de la table (objet plus récent) reste en anglais.
/// </summary>
public static partial class WuwaNames
{
    /// <summary>« Absolute Pulsation: Lullaby » → « Pulsation tranchante : La Berceuse ».</summary>
    public static string Show(string english)
    {
        if (Loc.IsEnglish)
            return english;
        if (Fr.TryGetValue(english, out var french))
            return french;
        // Bannière d'arme « Préfixe: Arme » : chaque partie, avec la ponctuation française.
        var parts = english.Split(": ");
        return parts.Length > 1 ? string.Join(" : ", parts.Select(p => Fr.GetValueOrDefault(p, p))) : english;
    }
}
