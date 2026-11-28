using System.Collections.ObjectModel;
using AppBureau.Apps;
using AppBureau.Profiles;
using AppBureau.Shell;

namespace AppBureau.ViewModels;

/// <summary>
/// Page Profils, version simple : des cartes (appliquer, modifier, supprimer) et un dialogue
/// pour nommer un profil et choisir ce qu'il change. Les valeurs viennent toujours de l'état
/// réel du PC (« Enregistrer ma config actuelle »), jamais d'un formulaire.
/// </summary>
public sealed class ProfilesViewModel : ObservableObject
{
    private readonly ProfileStore _store = ProfileStore.Current;
    private bool _isBusy;
    private string _status = "";
    private bool _statusIsError;
    private Profile? _draft;

    public ObservableCollection<Profile> Profiles => _store.Profiles;

    /// <summary>Pas encore de profil à soi : on affiche le mode d'emploi.</summary>
    public bool ShowHint => Profiles.All(p => p.IsBuiltIn);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !_isBusy;

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool StatusIsError { get => _statusIsError; private set => SetProperty(ref _statusIsError, value); }

    /// <summary>Glyphes proposés pour l'icône d'un profil.</summary>
    public IReadOnlyList<string> Glyphs { get; } =
    [
        "", "", "", "", "", "", "", "",
        "", "", "", "", "", "", "", "",
    ];

    // ======================= Brouillon (dialogue) =======================

    /// <summary>Copie du profil en cours de création ou de modification.</summary>
    public Profile? Draft
    {
        get => _draft;
        private set
        {
            _draft = value;
            RefreshDraft();
        }
    }

    public string PowerText => _draft?.DescribePower() ?? "";
    public string DisplayText => _draft?.DescribeDisplay() ?? "";
    public string SoundText => _draft?.DescribeSound() ?? "";
    public string WallpaperText => _draft?.DescribeWallpaper() ?? "";
    public string AppsText => _draft?.DescribeApps() ?? "";

    public bool HasPower => PowerText.Length > 0;
    public bool HasDisplay => DisplayText.Length > 0;
    public bool HasSound => SoundText.Length > 0;
    public bool HasWallpaper => WallpaperText.Length > 0;

    private void RefreshDraft()
    {
        foreach (var name in new[]
        {
            nameof(Draft), nameof(PowerText), nameof(DisplayText), nameof(SoundText), nameof(WallpaperText), nameof(AppsText),
            nameof(HasPower), nameof(HasDisplay), nameof(HasSound), nameof(HasWallpaper),
        })
            OnPropertyChanged(name);
    }

    /// <summary>Nouveau profil : photographie l'état actuel du PC. Rien n'est ajouté avant « Enregistrer ».</summary>
    public async Task<bool> StartNewAsync()
    {
        var profile = new Profile { Name = NextName() };
        if (!await CaptureAsync(profile, keepChoices: false))
            return false;
        Draft = profile;
        return true;
    }

    public void StartEdit(Profile profile) => Draft = ProfileStore.Copy(profile);

    /// <summary>Remplace les valeurs du brouillon par l'état actuel (garde ce qui était coché).</summary>
    public async Task RecaptureDraftAsync()
    {
        if (_draft is { } draft && await CaptureAsync(draft, keepChoices: true))
            RefreshDraft();
    }

    public void SetGlyph(string glyph)
    {
        if (_draft is not null)
            _draft.Glyph = glyph;
    }

    public void AddApp(string path, string name)
    {
        if (_draft is not { } draft || draft.Apps.Launch.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)))
            return;
        draft.Apps.Launch.Add(new AppEntry { Path = path, Name = name });
        draft.Apps.Include = true;
        RefreshDraft();
    }

    public void RemoveApp(AppEntry entry)
    {
        _draft?.Apps.Launch.Remove(entry);
        RefreshDraft();
    }

    /// <summary>« Enregistrer » du dialogue : ajoute le nouveau profil, ou remplace l'ancien.</summary>
    public void CommitDraft()
    {
        if (_draft is not { } draft)
            return;
        var index = Profiles.ToList().FindIndex(p => p.Id == draft.Id);
        if (index >= 0)
            Profiles[index] = draft;
        else
            Profiles.Add(draft);
        draft.RefreshTexts();
        _store.Save();
        _draft = null;
        OnPropertyChanged(nameof(ShowHint));
    }

    public void CancelDraft() => _draft = null;

    // ======================= Actions des cartes =======================

    public async Task ApplyAsync(Profile profile)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        SetStatus(Loc.F("Application de « {0} »…", profile.DisplayName), false);
        try
        {
            var report = await ProfileApplier.ApplyAsync(profile);
            _store.MarkActive(profile);
            if (report.Problems.Count > 0)
                SetStatus(Loc.F("« {0} » appliqué, sauf : {1}", profile.DisplayName, string.Join(" · ", report.Problems)), true);
            else
                SetStatus(Loc.F("« {0} » appliqué.", profile.DisplayName), false);
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F("Impossible d'appliquer « {0} » : {1}", profile.DisplayName, ex.Message), true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Delete(Profile profile)
    {
        Profiles.Remove(profile);
        if (_store.ActiveId == profile.Id)
            _store.ActiveId = null;
        _store.Save();
        OnPropertyChanged(nameof(ShowHint));
        SetStatus(Loc.F("« {0} » supprimé.", profile.DisplayName), false);
    }

    /// <summary>Programmes ouverts (fenêtres et zone de notification), pour « Ajouter une application ».</summary>
    public static async Task<List<RunningApp>> RunningAppsAsync()
    {
        var apps = await Task.Run(ProcessScanner.Scan);
        return apps.Where(a => a.Kind != AppKind.Background)
            .GroupBy(a => a.ExePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ======================= Interne =======================

    private async Task<bool> CaptureAsync(Profile profile, bool keepChoices)
    {
        if (IsBusy)
            return false;
        IsBusy = true;
        try
        {
            var choices = (profile.Sound.Include, profile.Display.Include, profile.Wallpaper.Include, profile.Power.Include);
            await ProfileApplier.CaptureAsync(profile);
            if (keepChoices)
            {
                // Une partie décochée le reste ; une partie cochée reste cochée si on a pu la lire.
                profile.Sound.Include &= choices.Item1;
                profile.Display.Include &= choices.Item2;
                profile.Wallpaper.Include &= choices.Item3;
                profile.Power.Include &= choices.Item4;
            }
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F("Impossible de lire les réglages actuels : {0}", ex.Message), true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string NextName()
    {
        var baseName = Loc.T("Mon profil");
        var n = 1;
        string name;
        do
            name = n == 1 ? baseName : $"{baseName} {n}";
        while (_store.Profiles.Any(p => p.Name == name) && ++n < 1000);
        return name;
    }

    private void SetStatus(string text, bool error)
    {
        Status = ""; // même texte qu'avant : la barre fermée se rouvre quand même.
        Status = text;
        StatusIsError = error;
    }
}
