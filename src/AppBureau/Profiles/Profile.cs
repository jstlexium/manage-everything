using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using AppBureau.Shell;
using AppBureau.ViewModels;

namespace AppBureau.Profiles;

/// <summary>Une ligne du résumé d'un profil : icône + texte (« 🔊 Casque G432 · 40 % »).</summary>
public sealed record SummaryLine(string Glyph, string Text);

/// <summary>
/// Un profil : ce qu'il faut régler quand on l'applique. Chaque partie (son, écran, fond d'écran,
/// alimentation, applications) a son interrupteur « Include » : une partie éteinte n'est pas touchée.
/// Les choix « 0 » veulent toujours dire « ne pas changer ».
/// Gardé dans %LOCALAPPDATA%\ManageEverything\profiles.json (voir <see cref="ProfileStore"/>).
/// </summary>
public sealed class Profile : ObservableObject
{
    public const string SoundGlyph = "", DisplayGlyph = "", WallpaperGlyph = "",
        PowerGlyph = "", AppsGlyph = "";

    private string _name = "";
    private string _glyph = "";
    private bool _isActive;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
                OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>Nom affiché : le preset d'origine est traduit.</summary>
    [JsonIgnore]
    public string DisplayName => IsBuiltIn ? Loc.T(Name) : (string.IsNullOrWhiteSpace(Name) ? Loc.T("Sans nom") : Name);

    public string Glyph { get => _glyph; set => SetProperty(ref _glyph, value); }

    /// <summary>Ancien champ (non affiché) : gardé pour relire les fichiers existants.</summary>
    public string Description { get; set; } = "";

    /// <summary>Preset fourni avec l'app (« Jeu »).</summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>Identifiant stable d'un preset d'origine (« game »).</summary>
    public string? BuiltInKey { get; set; }

    public DateTime? LastApplied { get; set; }

    public SoundPart Sound { get; set; } = new();
    public DisplayPart Display { get; set; } = new();
    public WallpaperPart Wallpaper { get; set; } = new();
    public PowerPart Power { get; set; } = new();
    public AppsPart Apps { get; set; } = new();

    /// <summary>Dernier profil appliqué (affiché « Actif »).</summary>
    [JsonIgnore]
    public bool IsActive { get => _isActive; set => SetProperty(ref _isActive, value); }

    /// <summary>Ce que fait le profil, une ligne par partie incluse.</summary>
    [JsonIgnore]
    public IReadOnlyList<SummaryLine> Lines
    {
        get
        {
            var lines = new List<SummaryLine>();
            void Add(ProfilePart part, string glyph, string text)
            {
                if (part.Include && text.Length > 0)
                    lines.Add(new SummaryLine(glyph, text));
            }
            Add(Power, PowerGlyph, DescribePower());
            Add(Display, DisplayGlyph, DescribeDisplay());
            Add(Sound, SoundGlyph, DescribeSound());
            Add(Wallpaper, WallpaperGlyph, DescribeWallpaper());
            Add(Apps, AppsGlyph, DescribeApps());
            return lines;
        }
    }

    [JsonIgnore]
    public bool IsEmpty => Lines.Count == 0;

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Lines));
        OnPropertyChanged(nameof(IsEmpty));
    }

    // Nom lu par les lecteurs d'écran (élément de liste).
    public override string ToString() => DisplayName;

    // ======================= Descriptions (aussi utilisées par le dialogue) =======================

    public string DescribeSound()
    {
        var parts = new List<string>();
        if (Sound.OutputName is { Length: > 0 } output)
            parts.Add(output);
        if (Sound.MuteMode == 2)
            parts.Add(Loc.T("muet"));
        else if (Sound.SetVolume)
            parts.Add($"{Math.Round(Sound.Volume)} %");
        return string.Join(" · ", parts);
    }

    public string DescribeDisplay()
    {
        var parts = new List<string>();
        foreach (var m in Display.Monitors.Where(m => m.Width > 0))
            parts.Add($"{m.Width}×{m.Height} {m.Hz} Hz");
        if (Display.RefreshRule == 1) parts.Add(Loc.T("Fréquence la plus haute"));
        else if (Display.RefreshRule == 2) parts.Add("60 Hz");
        if (Display.HdrRule == 1 || Display.Monitors.Any(m => m.HdrMode == 1)) parts.Add("HDR");
        var dim = Display.SetBrightness ? Display.Brightness
            : Display.Monitors.Where(m => m.SetBrightness).Select(m => m.Brightness).DefaultIfEmpty(100).Min();
        if (dim < 99.5)
            parts.Add(Loc.F("luminosité {0} %", Math.Round(dim)));
        return string.Join(" · ", parts);
    }

    public string DescribeWallpaper()
    {
        var parts = Wallpaper.Slots.Select(s => s.Title).Where(t => t.Length > 0).Distinct().ToList();
        // Sans fond précis, la ligne dit de quoi elle parle : « Fond d'écran en pause ».
        var named = parts.Count > 0;
        if (Wallpaper.Playback == 2) parts.Add(Loc.T(named ? "en pause" : "Fond d'écran en pause"));
        else if (Wallpaper.Playback == 3) parts.Add(Loc.T(named ? "arrêté" : "Fond d'écran arrêté"));
        if (Wallpaper.Audio == 2) parts.Add(Loc.T(parts.Count > 0 ? "sans son" : "Fond d'écran sans son"));
        return string.Join(" · ", parts);
    }

    public string DescribePower() =>
        Power.PlanGuid is { Length: > 0 } ? PowerPlans.LocalizedName(Power.PlanGuid, Power.PlanName) : "";

    public string DescribeApps() =>
        Apps.Launch.Count == 0 ? "" : Loc.F("Ouvre {0}", string.Join(", ", Apps.Launch.Select(a => a.Name)));
}

/// <summary>Base des parties : l'interrupteur « inclure dans le profil ».</summary>
public abstract class ProfilePart : ObservableObject
{
    private bool _include;
    public bool Include { get => _include; set => SetProperty(ref _include, value); }
}

// ============================ Son ============================

public sealed class SoundPart : ProfilePart
{
    /// <summary>Sortie par défaut ; null = ne pas changer.</summary>
    public string? OutputId { get; set; }
    public string? OutputName { get; set; }

    public bool SetVolume { get; set; }

    /// <summary>Volume général, 0–100.</summary>
    public double Volume { get; set; } = 50;

    /// <summary>0 ne pas changer, 1 son actif, 2 muet.</summary>
    public int MuteMode { get; set; }

    /// <summary>Volume par application (par nom d'exécutable), appliqué aux apps qui ont un son ouvert.</summary>
    public List<AppVolume> AppVolumes { get; set; } = [];
}

public sealed class AppVolume
{
    /// <summary>Nom de fichier de l'exécutable, ex. « Discord.exe ».</summary>
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public double Volume { get; set; } = 100;
    public bool Muted { get; set; }
}

// ============================ Écran ============================

public sealed class DisplayPart : ProfilePart
{
    /// <summary>Tous les écrans : 0 ne pas changer, 1 fréquence la plus haute, 2 60 Hz.</summary>
    public int RefreshRule { get; set; }

    /// <summary>Tous les écrans qui le gèrent : 0 ne pas changer, 1 HDR activé, 2 désactivé.</summary>
    public int HdrRule { get; set; }

    /// <summary>Luminosité logicielle (voile) de tous les écrans.</summary>
    public bool SetBrightness { get; set; }
    public double Brightness { get; set; } = 100;

    /// <summary>Réglages enregistrés écran par écran (prioritaires sur les règles « tous les écrans »).</summary>
    public List<MonitorSnapshot> Monitors { get; set; } = [];
}

public sealed class MonitorSnapshot
{
    /// <summary>Nom lu dans l'EDID (sert à retrouver l'écran) et nom GDI de secours.</summary>
    public string Name { get; set; } = "";
    public string GdiName { get; set; } = "";

    /// <summary>Mode voulu ; 0 = ne pas changer.</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    public int Hz { get; set; }

    /// <summary>0 ne pas changer, 1 activé, 2 désactivé.</summary>
    public int HdrMode { get; set; }

    public bool SetBrightness { get; set; }
    public double Brightness { get; set; } = 100;
}

// ============================ Fond d'écran ============================

public sealed class WallpaperPart : ProfilePart
{
    /// <summary>Fond par écran de Wallpaper Engine.</summary>
    public List<WallpaperSlot> Slots { get; set; } = [];

    /// <summary>0 ne pas changer, 1 lecture, 2 pause, 3 arrêt.</summary>
    public int Playback { get; set; }

    /// <summary>0 ne pas changer, 1 son actif, 2 muet.</summary>
    public int Audio { get; set; }

    /// <summary>Icônes du bureau : 0 ne pas changer, 1 affichées, 2 masquées.</summary>
    public int Icons { get; set; }
}

public sealed class WallpaperSlot
{
    /// <summary>Index d'écran de Wallpaper Engine (0, 1…).</summary>
    public int Monitor { get; set; }
    public string ProjectJson { get; set; } = "";
    public string Title { get; set; } = "";
}

// ============================ Alimentation ============================

public sealed class PowerPart : ProfilePart
{
    /// <summary>GUID du mode de gestion de l'alimentation (powercfg).</summary>
    public string? PlanGuid { get; set; }
    public string? PlanName { get; set; }
}

// ============================ Applications ============================

public sealed class AppsPart : ProfilePart
{
    /// <summary>Programmes à ouvrir (s'ils ne tournent pas déjà).</summary>
    public ObservableCollection<AppEntry> Launch { get; set; } = [];

    /// <summary>Programmes à fermer (anciens profils ; plus proposé dans l'interface).</summary>
    public List<AppEntry> Close { get; set; } = [];
}

public sealed class AppEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";

    [JsonIgnore]
    public string Exe => System.IO.Path.GetFileName(Path);
}
