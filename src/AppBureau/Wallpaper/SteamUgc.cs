using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AppBureau.Wallpaper;

/// <summary>
/// Désabonnement Workshop par l'API Steam (steam_api64.dll fourni avec Wallpaper Engine),
/// comme le fait Wallpaper Engine lui-même. Steam associe l'API au processus qui l'ouvre
/// (il affiche « En jeu : Wallpaper Engine ») : on fait donc le travail dans un processus
/// à part, l'app relancée avec --steam-unsubscribe, qui se ferme aussitôt après.
/// </summary>
public static class SteamUgc
{
    public const string HelperFlag = "--steam-unsubscribe";

    // ================= Côté app =================

    public static bool IsSteamRunning() => Process.GetProcessesByName("steam").Length > 0;

    /// <summary>Compte Steam connecté (ActiveUser ≠ 0) : l'API ne répond qu'à ce moment-là.</summary>
    private static bool IsSteamLoggedIn()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            return key?.GetValue("ActiveUser") is int user && user != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Lance Steam en arrière-plan (-silent : directement dans la zone de notification) s'il est fermé,
    /// puis attend que le compte soit connecté. False si Steam n'est pas prêt au bout de 2 minutes.
    /// </summary>
    public static async Task<bool> EnsureSteamReadyAsync()
    {
        if (IsSteamRunning() && IsSteamLoggedIn())
            return true;

        if (!IsSteamRunning())
        {
            string? exe = null;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                exe = (key?.GetValue("SteamExe") as string)?.Replace('/', '\\');
            }
            catch { }
            if (exe is null || !File.Exists(exe))
                throw new InvalidOperationException(Loc.T("Steam est introuvable sur ce PC."));
            Process.Start(new ProcessStartInfo(exe, "-silent") { UseShellExecute = true })?.Dispose();
        }

        for (var i = 0; i < 240; i++)
        {
            await Task.Delay(500);
            if (IsSteamRunning() && IsSteamLoggedIn())
            {
                // Connecté : on laisse au client quelques secondes pour ouvrir son canal avec les jeux.
                await Task.Delay(4000);
                return true;
            }
        }
        return false;
    }

    /// <summary>Résultat par id : null = OK, sinon le message d'erreur.</summary>
    public static async Task<Dictionary<string, string?>> UnsubscribeAsync(string weExe, IReadOnlyList<string> ids)
    {
        var resultFile = Path.Combine(Path.GetTempPath(), $"me-unsub-{Guid.NewGuid():N}.txt");
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(HelperFlag);
        psi.ArgumentList.Add(Path.GetDirectoryName(weExe)!);
        psi.ArgumentList.Add(resultFile);
        foreach (var id in ids)
            psi.ArgumentList.Add(id);
        // L'API Steam lit l'appid ici (Wallpaper Engine = 431960).
        psi.Environment["SteamAppId"] = WorkshopService.AppId;
        psi.Environment["SteamGameId"] = WorkshopService.AppId;

        using var p = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("Impossible de lancer l'assistant Steam."));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30 + ids.Count * 2));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } }

        var results = ids.ToDictionary(id => id, _ => (string?)Loc.T("Pas de réponse de Steam."));
        if (!File.Exists(resultFile))
            throw new InvalidOperationException(Loc.T("L'assistant Steam n'a rien renvoyé."));
        try
        {
            foreach (var line in File.ReadAllLines(resultFile))
            {
                var parts = line.Split('\t', 2);
                if (parts[0] == "error")
                    throw new InvalidOperationException(parts.Length > 1 ? parts[1] : Loc.T("Erreur Steam."));
                if (parts.Length == 2 && results.ContainsKey(parts[0]))
                    results[parts[0]] = parts[1] == "ok" ? null : parts[1];
            }
        }
        finally
        {
            try { File.Delete(resultFile); } catch { }
        }
        return results;
    }

    // ================= Côté assistant (processus séparé) =================

    /// <summary>Exécuté au démarrage si l'app est lancée avec --steam-unsubscribe &lt;dossier WE&gt; &lt;fichier&gt; id…</summary>
    public static void RunHelper(string[] args)
    {
        var flag = Array.IndexOf(args, HelperFlag);
        var weDir = args[flag + 1];
        var resultFile = args[flag + 2];
        var ids = args.Skip(flag + 3).ToList();
        var output = new StringBuilder();

        try
        {
            var lib = NativeLibrary.Load(Path.Combine(weDir, "bin", "steam_api64.dll"));
            T F<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));

            var initOk = false;
            string initError = Loc.T("Steam n'est pas lancé, ou n'est pas connecté.");
            if (NativeLibrary.TryGetExport(lib, "SteamAPI_InitFlat", out var initFlat))
            {
                var err = new byte[1024];
                var code = Marshal.GetDelegateForFunctionPointer<InitFlatFn>(initFlat)(err);
                initOk = code == 0;
                var msg = Encoding.UTF8.GetString(err).TrimEnd('\0');
                if (!initOk && msg.Contains("not running", StringComparison.OrdinalIgnoreCase))
                    initError = Loc.T("Steam n'est pas lancé : ouvre Steam (connecté à ton compte) puis réessaie.");
                else if (!initOk && msg.Length > 0)
                    initError = Loc.F("Steam a refusé : {0}", msg);
            }
            else
            {
                initOk = F<InitFn>("SteamAPI_Init")();
            }
            if (!initOk)
                throw new InvalidOperationException(initError);

            var ugc = F<PtrFn>("SteamAPI_SteamUGC_v020")();
            var utils = F<PtrFn>("SteamAPI_SteamUtils_v010")();
            var unsubscribe = F<UnsubscribeFn>("SteamAPI_ISteamUGC_UnsubscribeItem");
            var isCompleted = F<IsCompletedFn>("SteamAPI_ISteamUtils_IsAPICallCompleted");
            var getResult = F<GetResultFn>("SteamAPI_ISteamUtils_GetAPICallResult");
            var runCallbacks = F<VoidFn>("SteamAPI_RunCallbacks");
            var shutdown = F<VoidFn>("SteamAPI_Shutdown");

            var calls = new Dictionary<string, ulong>();
            foreach (var id in ids)
            {
                if (ulong.TryParse(id, out var fileId))
                    calls[id] = unsubscribe(ugc, fileId);
                else
                    output.AppendLine($"{id}\t{Loc.T("Identifiant invalide.")}");
            }

            var deadline = DateTime.UtcNow.AddSeconds(20 + ids.Count);
            var pending = new HashSet<string>(calls.Keys);
            while (pending.Count > 0 && DateTime.UtcNow < deadline)
            {
                runCallbacks();
                foreach (var id in pending.ToList())
                {
                    var call = calls[id];
                    if (call == 0)
                    {
                        output.AppendLine($"{id}\t{Loc.T("Steam a refusé la demande.")}");
                        pending.Remove(id);
                        continue;
                    }
                    if (!isCompleted(utils, call, out var failed))
                        continue;
                    pending.Remove(id);

                    // RemoteStorageUnsubscribePublishedFileResult_t (callback 1315) : EResult + id, 16 octets.
                    var buffer = Marshal.AllocHGlobal(16);
                    try
                    {
                        if (failed || !getResult(utils, call, buffer, 16, 1315, out failed) || failed)
                        {
                            output.AppendLine($"{id}\t{Loc.T("Échec de l'appel Steam.")}");
                            continue;
                        }
                        var eresult = Marshal.ReadInt32(buffer);
                        output.AppendLine(eresult == 1 ? $"{id}\tok" : $"{id}\t{Loc.F("Steam a répondu le code {0}.", eresult)}");
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                Thread.Sleep(50);
            }
            foreach (var id in pending)
                output.AppendLine($"{id}\t{Loc.T("Pas de réponse de Steam.")}");

            shutdown();
        }
        catch (Exception ex)
        {
            output.Clear();
            output.AppendLine($"error\t{ex.Message}");
        }

        File.WriteAllText(resultFile, output.ToString());
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitFlatFn([Out] byte[] errMsg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    private delegate bool InitFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PtrFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void VoidFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate ulong UnsubscribeFn(IntPtr ugc, ulong publishedFileId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    private delegate bool IsCompletedFn(IntPtr utils, ulong call, [MarshalAs(UnmanagedType.U1)] out bool failed);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    private delegate bool GetResultFn(IntPtr utils, ulong call, IntPtr result, int size, int expectedCallback,
        [MarshalAs(UnmanagedType.U1)] out bool failed);
}
