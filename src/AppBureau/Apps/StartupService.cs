using System.Diagnostics;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace AppBureau.Apps;

public enum StartupSource { UserRegistry, MachineRegistry, UserFolder, MachineFolder, Package }

/// <summary>Un programme lancé à l'ouverture de session, tel que le Gestionnaire des tâches les liste.</summary>
public sealed record StartupEntry(
    string Id,
    string Name,
    string Publisher,
    StartupSource Source,
    string? ExePath,
    string? IconPath,
    bool IsEnabled,
    bool IsMissing,
    bool IsLocked,
    // Où vit l'état activé/désactivé
    string ApprovedKey,
    string ValueName)
{
    public bool NeedsAdmin => Source is StartupSource.MachineRegistry or StartupSource.MachineFolder;
}

/// <summary>
/// Lit et bascule les programmes de démarrage. Comme le Gestionnaire des tâches, on ne supprime rien :
/// l'état est écrit dans Explorer\StartupApproved (un octet impair = désactivé), l'entrée Run reste en place.
/// Les entrées « tous les utilisateurs » (HKLM) passent par reg.exe en administrateur.
/// </summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string PackageTasksRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    public static List<StartupEntry> Load()
    {
        var list = new List<StartupEntry>();
        AddRun(list, Registry.CurrentUser, RunKey, "Run", StartupSource.UserRegistry);
        AddRun(list, Registry.LocalMachine, RunKey, "Run", StartupSource.MachineRegistry);
        AddRun(list, Registry.LocalMachine, Run32Key, "Run32", StartupSource.MachineRegistry);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, StartupSource.UserFolder);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, StartupSource.MachineFolder);
        AddPackages(list);
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string SourceLabel(StartupSource source) => source switch
    {
        StartupSource.UserRegistry => Loc.T("Registre (ton compte)"),
        StartupSource.MachineRegistry => Loc.T("Registre (tous les comptes)"),
        StartupSource.UserFolder => Loc.T("Dossier Démarrage"),
        StartupSource.MachineFolder => Loc.T("Dossier Démarrage (tous les comptes)"),
        _ => Loc.T("Application du Store"),
    };

    /// <returns>true si le nouvel état est bien écrit.</returns>
    public static async Task<bool> SetEnabledAsync(StartupEntry entry, bool enabled)
    {
        if (entry.Source == StartupSource.Package)
        {
            // État de la tâche de démarrage du paquet : 2 = activée, 1 = désactivée par l'utilisateur.
            using var key = Registry.CurrentUser.OpenSubKey(entry.ApprovedKey, writable: true);
            if (key is null)
                return false;
            key.SetValue("State", enabled ? 2 : 1, RegistryValueKind.DWord);
            return true;
        }

        var hive = entry.NeedsAdmin ? Registry.LocalMachine : Registry.CurrentUser;
        byte[]? current;
        using (var read = hive.OpenSubKey(entry.ApprovedKey))
            current = read?.GetValue(entry.ValueName) as byte[];
        var data = ApprovedValue(current, enabled);

        if (!entry.NeedsAdmin)
        {
            using var key = Registry.CurrentUser.CreateSubKey(entry.ApprovedKey, writable: true);
            key.SetValue(entry.ValueName, data, RegistryValueKind.Binary);
            return true;
        }

        var hex = Convert.ToHexString(data);
        var name = entry.ValueName.Replace("\"", "\\\"");
        var ok = await Elevation.RunAsync("reg.exe",
            $"add \"HKLM\\{entry.ApprovedKey}\" /v \"{name}\" /t REG_BINARY /d {hex} /f");
        return ok && IsApproved(Registry.LocalMachine, entry.ApprovedKey, entry.ValueName) == enabled;
    }

    // ================= Lecture =================

    private static void AddRun(List<StartupEntry> list, RegistryKey hive, string runKey, string approvedName, StartupSource source)
    {
        using var key = hive.OpenSubKey(runKey);
        if (key is null)
            return;
        var approvedKey = ApprovedRoot + approvedName;
        foreach (var valueName in key.GetValueNames())
        {
            if (key.GetValue(valueName) is not string command || string.IsNullOrWhiteSpace(command))
                continue;
            var exe = ExeFromCommand(command);
            var missing = exe is null || !File.Exists(exe);
            var (name, publisher) = exe is not null && !missing ? Describe(exe) : (valueName, "");
            list.Add(new StartupEntry(
                $"{source}|{runKey}|{valueName}",
                name,
                publisher,
                source,
                missing ? null : exe,
                missing ? null : exe,
                IsApproved(hive, approvedKey, valueName),
                missing,
                false,
                approvedKey,
                valueName));
        }
    }

    private static void AddFolder(List<StartupEntry> list, string folder, RegistryKey hive, StartupSource source)
    {
        if (!Directory.Exists(folder))
            return;
        var approvedKey = ApprovedRoot + "StartupFolder";
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                || File.GetAttributes(file).HasFlag(FileAttributes.Hidden))
                continue;
            var isExe = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var (name, publisher) = isExe ? Describe(file) : (Path.GetFileNameWithoutExtension(file), "");
            list.Add(new StartupEntry(
                $"{source}|{file}",
                name,
                publisher,
                source,
                isExe ? file : null,
                file,
                IsApproved(hive, approvedKey, fileName),
                false,
                false,
                approvedKey,
                fileName));
        }
    }

    private static void AddPackages(List<StartupEntry> list)
    {
        using var root = Registry.CurrentUser.OpenSubKey(PackageTasksRoot);
        if (root is null)
            return;
        var manager = new PackageManager();
        foreach (var family in root.GetSubKeyNames())
        {
            using var familyKey = root.OpenSubKey(family);
            if (familyKey is null)
                continue;
            foreach (var taskId in familyKey.GetSubKeyNames())
            {
                using var task = familyKey.OpenSubKey(taskId);
                if (task?.GetValue("State") is not int state)
                    continue;

                Windows.ApplicationModel.Package? package;
                try { package = manager.FindPackagesForUser(string.Empty, family).FirstOrDefault(); }
                catch (Exception) { package = null; }
                if (package is null)
                    continue; // paquet désinstallé : sa tâche ne se lance plus

                string name, publisher, logo;
                try
                {
                    name = package.DisplayName;
                    publisher = package.PublisherDisplayName;
                    logo = ResolveLogo(package.Logo?.LocalPath);
                }
                catch (Exception)
                {
                    (name, publisher, logo) = (family.Split('_')[0], "", "");
                }

                list.Add(new StartupEntry(
                    $"package|{family}|{taskId}",
                    string.IsNullOrWhiteSpace(name) ? family.Split('_')[0] : name,
                    publisher,
                    StartupSource.Package,
                    null,
                    string.IsNullOrEmpty(logo) ? null : logo,
                    state is 2 or 4,
                    false,
                    state is 3 or 4, // imposé par une stratégie : non modifiable
                    $@"{PackageTasksRoot}\{family}\{taskId}",
                    "State"));
            }
        }
    }

    // ================= StartupApproved =================

    // 12 octets : un DWORD d'état (bit 0 à 1 = désactivé) puis la date de désactivation (FILETIME).
    private static bool IsApproved(RegistryKey hive, string approvedKey, string valueName)
    {
        using var key = hive.OpenSubKey(approvedKey);
        return key?.GetValue(valueName) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;
    }

    private static byte[] ApprovedValue(byte[]? current, bool enabled)
    {
        var data = new byte[12];
        // On garde la « famille » de valeur déjà présente (00/01, 02/03, 06/07) et on bascule seulement le bit 0.
        var flag = current is { Length: > 0 } ? current[0] : (byte)2;
        data[0] = enabled ? (byte)(flag & ~1) : (byte)(flag | 1);
        if (!enabled)
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }

    // ================= Utilitaires =================

    /// <summary>Exécutable d'une ligne de commande, avec ou sans guillemets (« C:\Riot Games\…\x.exe --arg »).</summary>
    public static string? ExeFromCommand(string command)
    {
        var text = Environment.ExpandEnvironmentVariables(command.Trim());
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        // Sans guillemets : le plus long préfixe qui désigne un fichier existant.
        var parts = text.Split(' ');
        for (var n = parts.Length; n >= 1; n--)
        {
            var candidate = string.Join(' ', parts.Take(n));
            if (File.Exists(candidate))
                return candidate;
            if (File.Exists(candidate + ".exe"))
                return candidate + ".exe";
        }
        var first = parts[0];
        return first.Contains('\\') ? first : null;
    }

    // Le manifeste dit « StoreLogo.png » ; sur disque, c'est souvent « StoreLogo.scale-200.png ».
    private static string ResolveLogo(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return "";
        if (File.Exists(path))
            return path;
        var dir = Path.GetDirectoryName(path);
        if (dir is null || !Directory.Exists(dir))
            return "";
        var stem = Path.GetFileNameWithoutExtension(path);
        return Directory.EnumerateFiles(dir, stem + ".*" + Path.GetExtension(path))
            .OrderByDescending(f => f.Contains("scale-200") ? 3 : f.Contains("scale-150") ? 2 : f.Contains("scale-100") ? 1 : 0)
            .FirstOrDefault() ?? "";
    }

    private static (string Name, string Publisher) Describe(string exe)
    {
        var name = ProcessScanner.DisplayName(exe);
        try
        {
            return (name, FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? "");
        }
        catch (Exception)
        {
            return (name, "");
        }
    }
}
