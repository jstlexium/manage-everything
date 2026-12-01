using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AppBureau.Apps;
using AppBureau.Profiles;
using Microsoft.Win32;

namespace AppBureau.Optimization;

/// <summary>
/// Un réglage du PC : sa valeur se lit et s'écrit sous forme de texte (null = valeur absente).
/// Soit l'app l'écrit elle-même (<see cref="Write"/>), soit il faut les droits admin
/// (<see cref="Command"/> : une ligne de script lancée avec les autres sous une seule invite UAC).
/// </summary>
public sealed record Tweak(
    string Id,
    string Label,
    string? Optimized,
    Func<Task<string?>> Read,
    Func<string?, Task>? Write = null,
    Func<string?, string>? Command = null);

/// <summary>Les deux profils (performance, réseau), la sauvegarde et la restauration.</summary>
public static class Tweaks
{
    private static readonly string BackupPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "optimization-backup.json");

    public sealed record Backup(DateTime Date, Dictionary<string, string?> Values);

    // ======================= Profils =======================

    public static async Task<List<Tweak>> PerformanceAsync()
    {
        var list = new List<Tweak>
        {
            // Animations et effets de Windows (appliqués tout de suite, gardés après redémarrage).
            SpiBool("Animations dans les fenêtres", 0x1042, 0x1043),
            SpiBool("Animation des menus", 0x1002, 0x1003),
            SpiBool("Animation des listes déroulantes", 0x1004, 0x1005),
            SpiBool("Défilement fluide des listes", 0x1006, 0x1007),
            SpiBool("Animation des info-bulles", 0x1016, 0x1017),
            SpiBool("Fondu des éléments sélectionnés", 0x1014, 0x1015),
            SpiBool("Ombre sous le curseur", 0x101A, 0x101B),
            SpiBool("Ombre sous les fenêtres", 0x1024, 0x1025),
            MinimizeAnimation(),
            Reg("Effets de transparence", RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0u),
            Reg("Animations de la barre des tâches", RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAnimations", 0u),
            Reg("Aperçu du bureau (Aero Peek)", RegistryHive.CurrentUser, @"Software\Microsoft\Windows\DWM", "EnableAeroPeek", 0u),
            Reg("Délai d'ouverture des menus à 0", RegistryHive.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", "0"),
            MouseAcceleration(),

            // Jeux.
            Reg("Mode Jeu activé", RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1u),
            Reg("Enregistrement en arrière-plan (Game DVR) coupé", RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 0u),
            Reg("Captures de la Xbox Game Bar coupées", RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0u),
            Reg("Priorité au premier plan (SystemResponsiveness)", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 10u),
            Reg("Planification GPU accélérée (au redémarrage)", RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2u),
        };

        var (plans, _) = await PowerPlans.ListAsync();
        if (plans.Any(p => p.Guid == PowerPlans.HighPerformance))
            list.Add(new Tweak("power", "Mode d'alimentation « Performances élevées »", PowerPlans.HighPerformance,
                async () => (await PowerPlans.ListAsync()).Active,
                Write: async v => { if (v is not null) await PowerPlans.SetActiveAsync(v); }));

        if (NvDrs.IsAvailable)
        {
            list.Add(Nvidia("NVIDIA : gestion de l'alimentation « performances maximales »", NvDrs.PreferredPState, 1));
            list.Add(Nvidia("NVIDIA : mode faible latence (1 image pré-rendue)", NvDrs.PrerenderLimit, 1));
        }
        return list;
    }

    public static Task<List<Tweak>> NetworkAsync()
    {
        var list = new List<Tweak>
        {
            Reg("Pas de bridage réseau pendant le multimédia", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 0xFFFFFFFFu),
            Reg("Windows Update ne partage plus ta connexion (P2P)", RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0u),
        };

        // Nagle : chaque carte réseau qui a une adresse IP.
        const string interfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
        using var root = Registry.LocalMachine.OpenSubKey(interfaces);
        foreach (var guid in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(guid);
            var ip = key?.GetValue("DhcpIPAddress") as string ?? (key?.GetValue("IPAddress") as string[])?.FirstOrDefault();
            if (string.IsNullOrEmpty(ip) || ip == "0.0.0.0")
                continue;
            list.Add(Reg("Algorithme de Nagle désactivé (moins de latence en jeu)", RegistryHive.LocalMachine, $@"{interfaces}\{guid}", "TcpAckFrequency", 1u));
            list.Add(Reg("Algorithme de Nagle désactivé (moins de latence en jeu)", RegistryHive.LocalMachine, $@"{interfaces}\{guid}", "TCPNoDelay", 1u));
        }

        // Sans sauvegarde à garder : vider le cache DNS ne change aucun réglage.
        list.Add(new Tweak("dns-flush", "Cache DNS vidé", null, () => Task.FromResult<string?>(null),
            Write: async _ => await RunHiddenAsync("ipconfig.exe", "/flushdns")));
        return Task.FromResult(list);
    }

    // ======================= Sauvegarde =======================

    public static Backup? LoadBackup()
    {
        try
        {
            return File.Exists(BackupPath) ? JsonSerializer.Deserialize<Backup>(File.ReadAllText(BackupPath)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lit la valeur actuelle de tous les réglages des deux profils et l'enregistre.</summary>
    public static async Task<Backup> SaveBackupAsync()
    {
        var values = new Dictionary<string, string?>();
        foreach (var t in (await PerformanceAsync()).Concat(await NetworkAsync()))
            if (t.Id != "dns-flush")
                values[t.Id] = await SafeRead(t);

        var backup = new Backup(DateTime.Now, values);
        Directory.CreateDirectory(Path.GetDirectoryName(BackupPath)!);
        File.WriteAllText(BackupPath, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
        return backup;
    }

    /// <summary>Remet les valeurs sauvegardées. Sauvegarde supprimée seulement si tout est revenu.</summary>
    public static async Task<(int Done, int Total)> RestoreAsync(Backup backup)
    {
        var all = (await PerformanceAsync()).Concat(await NetworkAsync())
            .Where(t => backup.Values.ContainsKey(t.Id)).ToList();
        var result = await ApplyAsync(all.Select(t => (t, backup.Values[t.Id])).ToList());
        if (result.Done == result.Total)
            File.Delete(BackupPath);
        return result;
    }

    /// <summary>Applique les valeurs optimisées du profil.</summary>
    public static Task<(int Done, int Total)> ApplyProfileAsync(List<Tweak> tweaks) =>
        ApplyAsync(tweaks.Select(t => (t, t.Optimized)).ToList());

    /// <summary>Écrit chaque valeur, puis relit pour compter ce qui a vraiment pris.</summary>
    private static async Task<(int Done, int Total)> ApplyAsync(List<(Tweak Tweak, string? Value)> targets)
    {
        var commands = new StringBuilder("@echo off\r\n");
        var elevated = false;
        foreach (var (tweak, value) in targets)
        {
            if (tweak.Id != "dns-flush" && await SafeRead(tweak) == value)
                continue;
            if (tweak.Command is not null)
            {
                commands.Append(tweak.Command(value)).Append(" >nul 2>&1\r\n");
                elevated = true;
            }
            else
            {
                try { await tweak.Write!(value); } catch { /* compté comme raté à la relecture */ }
            }
        }

        // HKLM : une seule invite UAC pour toutes les lignes.
        if (elevated)
        {
            var script = Path.Combine(Path.GetTempPath(), "ManageEverything-optimization.cmd");
            File.WriteAllText(script, commands.Append("exit /b 0\r\n").ToString(), Encoding.ASCII);
            await Elevation.RunAsync("cmd.exe", $"/c \"\"{script}\"\"");
            File.Delete(script);
        }

        var done = 0;
        foreach (var (tweak, value) in targets)
            if (tweak.Id == "dns-flush" || await SafeRead(tweak) == value)
                done++;
        return (done, targets.Count);
    }

    /// <summary>Lecture qui ne lève pas : une erreur (pilote, droits) donne une valeur qui ne correspond à rien.</summary>
    private static async Task<string?> SafeRead(Tweak t)
    {
        try { return await t.Read(); }
        catch { return "<erreur>"; }
    }

    // ======================= Types de réglages =======================

    /// <summary>Valeur du registre. uint = REG_DWORD, string = REG_SZ. HKLM passe par reg.exe en admin.</summary>
    private static Tweak Reg(string label, RegistryHive hive, string key, string name, object value)
    {
        var dword = value is uint;
        var root = hive == RegistryHive.LocalMachine ? Registry.LocalMachine : Registry.CurrentUser;

        Task<string?> Read()
        {
            using var k = root.OpenSubKey(key);
            return Task.FromResult(k?.GetValue(name) switch
            {
                int i => ((uint)i).ToString(),
                string s => s,
                _ => null, // absente (ou d'un autre type : on la traite comme absente)
            });
        }

        if (hive == RegistryHive.LocalMachine)
            return new Tweak($@"HKLM\{key}\{name}", label, value.ToString(), Read,
                Command: v => v is null
                    ? $"reg delete \"HKLM\\{key}\" /v {name} /f"
                    : $"reg add \"HKLM\\{key}\" /v {name} /t {(dword ? "REG_DWORD" : "REG_SZ")} /d \"{v}\" /f");

        return new Tweak($@"HKCU\{key}\{name}", label, value.ToString(), Read, Write: v =>
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            if (v is null)
                k.DeleteValue(name, throwOnMissingValue: false);
            else if (dword)
                k.SetValue(name, unchecked((int)uint.Parse(v)), RegistryValueKind.DWord);
            else
                k.SetValue(name, v, RegistryValueKind.String);
            return Task.CompletedTask;
        });
    }

    /// <summary>Effet visuel on/off de SystemParametersInfo (valeur passée dans pvParam).</summary>
    private static Tweak SpiBool(string label, uint get, uint set) => new($"spi:{get:X}", label, "0",
        () =>
        {
            var b = new int[1];
            return Task.FromResult<string?>(SystemParametersInfo(get, 0, b, 0) ? b[0].ToString() : null);
        },
        Write: v =>
        {
            if (v is not null)
                SystemParametersInfo(set, 0, (nint)int.Parse(v), SpifUpdate);
            return Task.CompletedTask;
        });

    /// <summary>Animation à la réduction / l'agrandissement des fenêtres (ANIMATIONINFO).</summary>
    private static Tweak MinimizeAnimation() => new("spi:animation", "Animation à la réduction des fenêtres", "0",
        () =>
        {
            var info = new[] { 8, 0 };
            return Task.FromResult<string?>(SystemParametersInfo(0x0048, 8, info, 0) ? info[1].ToString() : null);
        },
        Write: v =>
        {
            if (v is not null)
                SystemParametersInfo(0x0049, 8, new[] { 8, int.Parse(v) }, SpifUpdate);
            return Task.CompletedTask;
        });

    /// <summary>« Améliorer la précision du pointeur » : seuils + accélération (SPI_GETMOUSE).</summary>
    private static Tweak MouseAcceleration() => new("spi:mouse", "Accélération de la souris coupée", "0,0,0",
        () =>
        {
            var m = new int[3];
            return Task.FromResult<string?>(SystemParametersInfo(0x0003, 0, m, 0) ? string.Join(",", m) : null);
        },
        Write: v =>
        {
            if (v is not null)
                SystemParametersInfo(0x0004, 0, v.Split(',').Select(int.Parse).ToArray(), SpifUpdate);
            return Task.CompletedTask;
        });

    private static Tweak Nvidia(string label, uint setting, uint value) => new($"nvidia:{setting:X}", label, value.ToString(),
        () => Task.FromResult(NvDrs.Get(setting)?.ToString()),
        Write: v => { NvDrs.Set(setting, v is null ? null : uint.Parse(v)); return Task.CompletedTask; });

    private static async Task RunHiddenAsync(string exe, string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false });
        if (p is not null)
            await p.WaitForExitAsync();
    }

    private const uint SpifUpdate = 0x01 | 0x02; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint uiParam, [In, Out] int[] pvParam, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint uiParam, nint pvParam, uint winIni);
}
