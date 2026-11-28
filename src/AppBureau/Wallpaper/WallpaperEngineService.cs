using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace AppBureau.Wallpaper;

public enum WallpaperSource { Workshop, MyProjects, Default }

/// <summary>Un fond d'écran trouvé sur le disque (dossier avec un project.json).</summary>
public sealed record WallpaperInfo(
    string Title,
    string Type,          // "scene", "video", "web" (minuscules)
    string Folder,
    string ProjectJson,
    string? PreviewPath,
    WallpaperSource Source,
    string? WorkshopId);

public sealed class WallpaperState
{
    public Dictionary<int, string> Current { get; } = [];
    public HashSet<string> Favorites { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Recent { get; } = [];
}

/// <summary>
/// Wallpaper Engine piloté par sa ligne de commande officielle (wallpaper64.exe -control …).
/// Il n'y a pas d'API réseau : la bibliothèque est lue sur le disque (project.json du Workshop
/// et des projets locaux) et le fond actuel dans son config.json.
/// </summary>
public static class WallpaperEngineService
{
    /// <summary>wallpaper64.exe (ou 32) si Wallpaper Engine est installé, sinon null.</summary>
    public static string? FindExecutable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\WallpaperEngine");
            if (key?.GetValue("installPath") is string path && File.Exists(path))
                return path;
        }
        catch { }

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            @"Steam\steamapps\common\wallpaper_engine");
        foreach (var name in new[] { "wallpaper64.exe", "wallpaper32.exe" })
        {
            var exe = Path.Combine(dir, name);
            if (File.Exists(exe))
                return exe;
        }
        return null;
    }

    public static bool IsRunning() =>
        Process.GetProcessesByName("wallpaper64").Length > 0 || Process.GetProcessesByName("wallpaper32").Length > 0;

    /// <summary>Tous les fonds : Workshop (abonnements Steam), puis « mes projets » et ceux fournis par défaut.</summary>
    public static List<WallpaperInfo> LoadLibrary(string exe)
    {
        var installDir = Path.GetDirectoryName(exe)!;
        // Le contenu Workshop vit dans la même bibliothèque Steam que le jeu : steamapps\workshop\content\431960.
        var steamapps = Path.GetFullPath(Path.Combine(installDir, "..", ".."));
        var result = new List<WallpaperInfo>();

        Scan(Path.Combine(steamapps, "workshop", "content", "431960"), WallpaperSource.Workshop, result);
        Scan(Path.Combine(installDir, "projects", "myprojects"), WallpaperSource.MyProjects, result);
        Scan(Path.Combine(installDir, "projects", "defaultprojects"), WallpaperSource.Default, result);
        return result;
    }

    public static string WorkshopDir(string exe) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe)!, "..", "..", "workshop", "content", "431960"));

    /// <summary>Nombre de fonds Workshop prêts (dossier avec project.json) : change quand Steam finit un téléchargement.</summary>
    public static int CountWorkshopReady(string exe)
    {
        try
        {
            return Directory.EnumerateDirectories(WorkshopDir(exe)).Count(d => File.Exists(Path.Combine(d, "project.json")));
        }
        catch
        {
            return 0;
        }
    }

    private static void Scan(string root, WallpaperSource source, List<WallpaperInfo> into)
    {
        if (!Directory.Exists(root))
            return;

        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var project = Path.Combine(folder, "project.json");
            if (!File.Exists(project))
                continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(project),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var r = doc.RootElement;
                var title = Str(r, "title") ?? Path.GetFileName(folder);
                var type = (Str(r, "type") ?? "").ToLowerInvariant();
                var preview = Str(r, "preview") is { } p && File.Exists(Path.Combine(folder, p))
                    ? Path.Combine(folder, p)
                    : null;
                var id = source == WallpaperSource.Workshop ? Path.GetFileName(folder) : null;
                into.Add(new WallpaperInfo(title.Trim(), type, folder, project, preview, source, id));
            }
            catch
            {
                // project.json illisible : on ignore ce dossier.
            }
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Dossier du fond affiché sur chaque écran (index 0, 1…), lu dans config.json.</summary>
    public static Dictionary<int, string> ReadCurrent(string exe) => ReadState(exe).Current;

    /// <summary>
    /// Fond actuel par écran, favoris (cœur de l'onglet Découvrir/Workshop) et fonds récents,
    /// lus dans config.json. Les favoris et récents sont des clés : id Workshop ou dossier normalisé.
    /// </summary>
    public static WallpaperState ReadState(string exe)
    {
        var state = new WallpaperState();
        var current = state.Current;
        var config = Path.Combine(Path.GetDirectoryName(exe)!, "config.json");
        try
        {
            string text;
            // Wallpaper Engine peut être en train d'écrire le fichier : lecture partagée.
            using (var fs = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs))
                text = reader.ReadToEnd();

            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true });
            foreach (var user in doc.RootElement.EnumerateObject())
            {
                if (user.Value.ValueKind != JsonValueKind.Object
                    || !user.Value.TryGetProperty("general", out var general)
                    || !general.TryGetProperty("wallpaperconfig", out var wc)
                    || !wc.TryGetProperty("selectedwallpapers", out var selected)
                    || selected.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var monitor in selected.EnumerateObject())
                {
                    if (!monitor.Name.StartsWith("Monitor", StringComparison.OrdinalIgnoreCase)
                        || !int.TryParse(monitor.Name.AsSpan(7), out var index)
                        || Str(monitor.Value, "file") is not { Length: > 0 } file)
                        continue;
                    current[index] = FolderOf(file);
                }

                if (general.TryGetProperty("browser", out var browser)
                    && browser.TryGetProperty("explore", out var explore)
                    && explore.TryGetProperty("favorites", out var favorites)
                    && favorites.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in favorites.EnumerateArray())
                        CollectKeys(f, state.Favorites);
                }

                // Historique des configurations appliquées, le plus récent en premier.
                if (general.TryGetProperty("wallpaperconfigrecent", out var recent) && recent.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in recent.EnumerateArray())
                    {
                        if (entry.TryGetProperty("config", out var cfg)
                            && cfg.TryGetProperty("selectedwallpapers", out var sw)
                            && sw.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var m in sw.EnumerateObject())
                                if (Str(m.Value, "file") is { Length: > 0 } f && !state.Recent.Contains(FolderOf(f)))
                                    state.Recent.Add(FolderOf(f));
                        }
                    }
                }
                break;
            }
        }
        catch { }
        return state;
    }

    private static string FolderOf(string file) => NormalizeFolder(Path.GetDirectoryName(file.Replace('/', '\\'))!);

    /// <summary>Un favori peut être un id Workshop, un chemin, ou un objet qui contient l'un des deux.</summary>
    private static void CollectKeys(JsonElement e, HashSet<string> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number:
                into.Add(e.GetRawText());
                break;
            case JsonValueKind.String when e.GetString() is { Length: > 0 } s:
                if (s.All(char.IsAsciiDigit))
                    into.Add(s);
                else if (s.Contains('/') || s.Contains('\\'))
                {
                    try
                    {
                        into.Add(Path.HasExtension(s) ? FolderOf(s) : NormalizeFolder(s.Replace('/', '\\')));
                    }
                    catch { }
                }
                break;
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                    if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                        CollectKeys(p.Value, into);
                break;
        }
    }

    public static string NormalizeFolder(string folder) =>
        Path.GetFullPath(folder).TrimEnd('\\').ToLowerInvariant();

    /// <summary>
    /// Envoie une commande à Wallpaper Engine. Il doit tourner pour l'accepter :
    /// s'il est fermé, on le lance d'abord et on lui laisse le temps de démarrer.
    /// </summary>
    public static async Task SendAsync(string exe, params string[] args)
    {
        if (!IsRunning())
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
            for (var i = 0; i < 30 && !IsRunning(); i++)
                await Task.Delay(250);
            await Task.Delay(4000);
        }

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add("-control");
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi);
        if (p is not null)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>Ouvre la fenêtre de Wallpaper Engine (le relancer quand il tourne affiche son interface).</summary>
    public static void OpenApp(string exe) =>
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
}
