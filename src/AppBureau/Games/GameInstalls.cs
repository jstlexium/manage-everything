using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBureau.Games;

/// <summary>Exe des jeux installés sur ce PC (pour leur icône dans la liste des jeux).</summary>
internal static class GameInstalls
{
    /// <summary>Routes (<see cref="Shell.AppSettings.GameRoutes"/>) des jeux installés sur ce PC.</summary>
    public static List<string> InstalledRoutes() =>
    [
        .. new (string Route, Func<string?> Exe)[] { ("Fortnite", FortniteExe), ("Valorant", ValorantExe), ("Wuwa", WuwaExe), ("Zzz", ZzzExe) }
            .Where(g => g.Exe() is not null).Select(g => g.Route),
    ];

    public static string? FortniteExe()
    {
        var folders = new List<string>();
        try
        {
            // Liste des jeux du launcher Epic.
            var dat = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat");
            if (File.Exists(dat))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(dat));
                folders.AddRange(doc.RootElement.Arr("InstallationList")
                    .Where(i => i.Str("NamespaceId") == "fn" || i.Str("AppName") == "Fortnite")
                    .Select(i => i.Str("InstallLocation"))
                    .OfType<string>());
            }
        }
        catch
        {
        }
        folders.Add(@"C:\Program Files\Epic Games\Fortnite");

        return folders
            .Select(f => Path.Combine(f, "FortniteGame", "Binaries", "Win64", "FortniteLauncher.exe"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Exe de Wuthering Waves (Steam, Epic ou launcher Kuro), trouvé par son entrée de désinstallation.</summary>
    public static string? WuwaExe()
    {
        var folders = UninstallFolders("Wuthering Waves");
        folders.Add(@"C:\Wuthering Waves");

        return folders
            .SelectMany(f => new[] { Path.Combine(f, "Wuthering Waves Game", "Wuthering Waves.exe"), Path.Combine(f, "launcher.exe") })
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Exe de Zenless Zone Zero (Steam, Epic ou HoYoPlay), trouvé par son entrée de désinstallation.</summary>
    public static string? ZzzExe()
    {
        var folders = UninstallFolders("Zenless Zone Zero");
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HoYoPlay"));

        return folders
            .SelectMany(f => new[]
            {
                Path.Combine(f, "games", "ZenlessZoneZero Game", "ZenlessZoneZero.exe"),
                Path.Combine(f, "ZenlessZoneZero Game", "ZenlessZoneZero.exe"),
                Path.Combine(f, "ZenlessZoneZero.exe"),
            })
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Dossiers d'installation notés par les entrées de désinstallation qui portent ce nom.</summary>
    private static List<string> UninstallFolders(string displayName)
    {
        var folders = new List<string>();
        foreach (var root in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            try
            {
                using var uninstall = root.OpenSubKey(path);
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var app = uninstall!.OpenSubKey(name);
                    if (app?.GetValue("DisplayName") as string == displayName && app.GetValue("InstallLocation") is string folder)
                        folders.Add(folder);
                }
            }
            catch
            {
            }
        }
        return folders;
    }

    public static string? ValorantExe()
    {
        // Icône rangée par le Riot Client (les exe du jeu, protégés par Vanguard, ne donnent pas la leur).
        var ico = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "Metadata", "valorant.live", "valorant.live.ico");
        if (File.Exists(ico))
            return ico;

        var folders = new List<string>();
        try
        {
            // Réglages du produit écrits par le Riot Client.
            var yaml = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Riot Games", "Metadata", "valorant.live", "valorant.live.product_settings.yaml");
            if (File.Exists(yaml) && Regex.Match(File.ReadAllText(yaml), "product_install_full_path:\\s*\"?([^\"\\r\\n]+)") is { Success: true } m)
                folders.Add(m.Groups[1].Value.Trim());
        }
        catch
        {
        }
        folders.Add(@"C:\Riot Games\VALORANT\live");

        return folders
            .SelectMany(f => new[] { Path.Combine(f, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe"), Path.Combine(f, "VALORANT.exe") })
            .FirstOrDefault(File.Exists);
    }
}
