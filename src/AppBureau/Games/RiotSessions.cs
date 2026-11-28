using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AppBureau.Games;

/// <summary>
/// Change le compte du Riot Client, comme un sélecteur de comptes : quand un compte est connecté avec « Rester connecté »,
/// le Riot Client garde sa session dans RiotGamesPrivateSettings.yaml. L'app en garde une copie par compte, chiffrée
/// pour l'utilisateur Windows (DPAPI), et la remet en place pour basculer (Riot Client fermé puis rouvert).
/// Aucun mot de passe n'est vu ni enregistré ; « Oublier » efface la copie.
/// </summary>
internal static class RiotSessions
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ManageEverything.RiotSession");
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string SettingsPath = Path.Combine(LocalAppData, "Riot Games", "Riot Client", "Data", "RiotGamesPrivateSettings.yaml");
    private static readonly string Dir = Path.Combine(GameHttp.CacheDir, "valorant-sessions");
    private static readonly string[] ClientProcesses = ["RiotClientServices", "Riot Client", "RiotClientUx", "RiotClientUxRender", "RiotClientCrashHandler"];

    private static string FileFor(string puuid) => Path.Combine(Dir, puuid + ".bin");

    /// <summary>Une session de ce compte est gardée (bascule possible).</summary>
    public static bool Has(string puuid) => File.Exists(FileFor(puuid));

    /// <summary>Valorant est lancé : on ne ferme pas le Riot Client sous ses pieds.</summary>
    public static bool IsGameRunning =>
        Process.GetProcessesByName("VALORANT-Win64-Shipping").Length > 0 || Process.GetProcessesByName("VALORANT").Length > 0;

    /// <summary>
    /// Garde la session du compte connecté, si le Riot Client l'a enregistrée (« Rester connecté ») et qu'elle est bien
    /// à ce compte (le cookie « sub » de la session porte son puuid). Renvoie false sinon.
    /// </summary>
    public static bool Capture(string puuid)
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return false;
            var text = File.ReadAllText(SettingsPath);
            if (LoginSection(text) is not { } login || !login.Contains(puuid, StringComparison.OrdinalIgnoreCase))
                return false;
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(FileFor(puuid), ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Delete(string puuid)
    {
        try
        {
            File.Delete(FileFor(puuid));
        }
        catch
        {
        }
    }

    /// <summary>Ferme le Riot Client, garde la session du compte actuel, met celle de <paramref name="puuid"/> et rouvre le client.</summary>
    public static async Task SwitchToAsync(string? currentPuuid, string puuid)
    {
        var saved = Encoding.UTF8.GetString(ProtectedData.Unprotect(await File.ReadAllBytesAsync(FileFor(puuid)), Entropy, DataProtectionScope.CurrentUser));
        await CloseClientAsync();
        if (currentPuuid is not null && currentPuuid != puuid)
            Capture(currentPuuid);
        await File.WriteAllTextAsync(SettingsPath, saved);
        StartClient();
    }

    /// <summary>Ferme le Riot Client, le déconnecte (sa session reste gardée par l'app) et le rouvre sur l'écran de connexion.</summary>
    public static async Task SignOutAsync(string? currentPuuid)
    {
        await CloseClientAsync();
        if (currentPuuid is not null)
            Capture(currentPuuid);
        if (File.Exists(SettingsPath))
        {
            var text = await File.ReadAllTextAsync(SettingsPath);
            if (LoginSection(text) is { } login)
                await File.WriteAllTextAsync(SettingsPath, text.Replace(login, ""));
        }
        StartClient();
    }

    /// <summary>Bloc « riot-login: » du fichier (la session enregistrée), jusqu'à la clé suivante du premier niveau.</summary>
    private static string? LoginSection(string text)
    {
        var lines = text.Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd('\r') == "riot-login:");
        if (start < 0)
            return null;
        var end = start + 1;
        while (end < lines.Length && (lines[end].Length == 0 || char.IsWhiteSpace(lines[end][0])))
            end++;
        var section = string.Join('\n', lines[start..end]);
        if (end < lines.Length)
            section += "\n";
        return section.Contains("ssid", StringComparison.Ordinal) ? section : null;
    }

    private static async Task CloseClientAsync()
    {
        var processes = ClientProcesses.SelectMany(Process.GetProcessesByName).ToList();
        foreach (var process in processes)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var process in processes)
        {
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch
            {
            }
            process.Dispose();
        }
        await Task.Delay(500);
    }

    private static void StartClient()
    {
        if (ValorantStoreService.RiotClientPath() is { } path)
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
