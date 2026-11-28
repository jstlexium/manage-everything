using System.Collections.ObjectModel;
using System.Text.Json;

namespace AppBureau.Profiles;

/// <summary>
/// Les profils, gardés dans %LOCALAPPDATA%\ManageEverything\profiles.json.
/// Au premier lancement, le fichier est créé avec le preset « Jeu » (<see cref="BuiltInPresets"/>).
/// </summary>
public sealed class ProfileStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "profiles.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // Version du preset « Jeu » : une version plus récente remplace l'ancien (simplifié en v2).
    private const string GamePresetV2 = "game-v2";

    public static ProfileStore Current { get; } = Load();

    public ObservableCollection<Profile> Profiles { get; set; } = [];

    /// <summary>Id du dernier profil appliqué.</summary>
    public string? ActiveId { get; set; }

    /// <summary>Presets déjà proposés une fois (un preset supprimé n'est pas recréé tout seul).</summary>
    public List<string> SeededPresets { get; set; } = [];

    /// <summary>Prévenu après chaque enregistrement (profil appliqué, renommé, supprimé) : menu, zone de notification.</summary>
    public static event Action? ActiveChanged;

    [System.Text.Json.Serialization.JsonIgnore]
    public Profile? Active => Profiles.FirstOrDefault(p => p.Id == ActiveId);

    private static ProfileStore Load()
    {
        ProfileStore? store = null;
        try
        {
            if (File.Exists(FilePath))
                store = JsonSerializer.Deserialize<ProfileStore>(File.ReadAllText(FilePath), Json);
        }
        catch
        {
            // Fichier abîmé : on le met de côté plutôt que de l'écraser.
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
        }

        store ??= new ProfileStore();
        var changed = false;

        // Anciens presets (Bureau, Film, Soirée, Économie) : retirés.
        foreach (var old in store.Profiles.Where(p => p.IsBuiltIn && BuiltInPresets.Retired.Contains(p.BuiltInKey)).ToList())
        {
            store.Profiles.Remove(old);
            changed = true;
        }

        foreach (var preset in BuiltInPresets.All())
        {
            var existing = store.Profiles.FirstOrDefault(p => p.BuiltInKey == preset.BuiltInKey);
            if (!store.SeededPresets.Contains(preset.BuiltInKey!))
            {
                store.SeededPresets.Add(preset.BuiltInKey!);
                if (existing is null)
                    store.Profiles.Insert(0, preset);
                changed = true;
            }
            else if (preset.BuiltInKey == "game" && !store.SeededPresets.Contains(GamePresetV2) && existing is not null)
            {
                // Ancien « Jeu » (luminosité, son…) : remplacé par la version simple, au même endroit.
                preset.Id = existing.Id;
                store.Profiles[store.Profiles.IndexOf(existing)] = preset;
                changed = true;
            }
        }
        if (!store.SeededPresets.Contains(GamePresetV2))
        {
            store.SeededPresets.Add(GamePresetV2);
            changed = true;
        }

        if (store.ActiveId is not null && store.Active is null)
            store.ActiveId = null;
        foreach (var p in store.Profiles)
            p.IsActive = p.Id == store.ActiveId;
        if (changed)
            store.Save();
        return store;
    }

    public void MarkActive(Profile profile)
    {
        ActiveId = profile.Id;
        profile.LastApplied = DateTime.Now;
        foreach (var p in Profiles)
            p.IsActive = p.Id == ActiveId;
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch
        {
            // Pas d'accès en écriture : les changements valent pour cette session seulement.
        }
        ActiveChanged?.Invoke();
    }

    /// <summary>Copie profonde (par JSON) ; même id, pour modifier un profil dans un dialogue puis l'enregistrer.</summary>
    public static Profile Copy(Profile source)
    {
        var copy = JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(source, Json), Json)!;
        copy.IsActive = source.IsActive;
        return copy;
    }
}
