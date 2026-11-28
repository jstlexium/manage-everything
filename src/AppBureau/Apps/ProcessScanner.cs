using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AppBureau.Apps;

/// <summary>Une application en cours : un exécutable « racine » et les processus qui en dépendent.</summary>
public sealed record RunningApp(
    string Key,
    string ExePath,
    string Name,
    AppKind Kind,
    IReadOnlyList<ProcessRef> Processes,
    long PrivateBytes);

public enum AppKind { Window, Tray, Background }

/// <summary>Un processus identifié par son PID et sa date de création (protège contre la réutilisation des PID).</summary>
public readonly record struct ProcessRef(int Pid, long CreateTime);

/// <summary>
/// Photographie des processus de la session : une seule lecture système (NtQuerySystemInformation)
/// donne parent, session, date de création et mémoire privée — la même que celle du Gestionnaire des tâches.
/// </summary>
public static class ProcessScanner
{
    private static readonly string WindowsDir =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    // Chemin complet par (PID, date de création) : évite de rouvrir chaque processus toutes les 3 s.
    private static readonly Dictionary<ProcessRef, string?> PathCache = new();
    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Proc
    {
        public int Pid, ParentPid;
        public long CreateTime, PrivateBytes;
        public string? Path;
        public bool HasWindow;
        public Proc? Root;
    }

    // Deux pages peuvent se chevaucher brièvement (navigation) : les caches ne supportent qu'un balayage à la fois.
    public static List<RunningApp> Scan()
    {
        lock (PathCache)
            return ScanCore();
    }

    private static List<RunningApp> ScanCore()
    {
        var self = Environment.ProcessId;
        var session = (uint)Process.GetCurrentProcess().SessionId;
        var all = ReadSystemProcesses();
        var byPid = all.ToDictionary(p => p.Pid);

        // Seuls les programmes de l'utilisateur : même session, exécutable hors du dossier Windows.
        var live = new HashSet<ProcessRef>();
        var candidates = new Dictionary<int, Proc>();
        foreach (var (pid, parent, sess, create, priv) in all)
        {
            if (sess != session || pid == self || pid <= 4)
                continue;
            var key = new ProcessRef(pid, create);
            live.Add(key);
            if (!PathCache.TryGetValue(key, out var path))
                PathCache[key] = path = QueryPath(pid);
            if (path is null || path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase))
                continue;
            candidates[pid] = new Proc { Pid = pid, ParentPid = parent, CreateTime = create, PrivateBytes = priv, Path = path };
        }
        foreach (var stale in PathCache.Keys.Where(k => !live.Contains(k)).ToList())
            PathCache.Remove(stale);

        foreach (var pid in WindowedProcessIds())
            if (candidates.TryGetValue(pid, out var p))
                p.HasWindow = true;

        // Nos propres processus enfants (speedtest, désabonnement Steam…) ne sont pas listés.
        bool DescendsFromSelf(Proc p)
        {
            var parent = p.ParentPid;
            for (var depth = 0; depth < 32 && parent > 4; depth++)
            {
                if (parent == self)
                    return true;
                if (!byPid.TryGetValue(parent, out var info) || info.CreateTime > p.CreateTime)
                    return false;
                parent = info.Parent;
            }
            return false;
        }

        // Un processus sans fenêtre rejoint son parent (ex. steamwebhelper → Steam) ;
        // un processus avec fenêtre reste à part (un jeu lancé depuis Steam garde sa ligne).
        Proc RootOf(Proc p)
        {
            if (p.Root is not null)
                return p.Root;
            p.Root = p; // garde-fou contre les cycles
            if (!p.HasWindow && candidates.TryGetValue(p.ParentPid, out var parent) && parent.CreateTime <= p.CreateTime)
                p.Root = RootOf(parent);
            return p.Root;
        }

        var tray = TrayExecutables();
        var apps = new List<RunningApp>();
        foreach (var group in candidates.Values.Where(p => !DescendsFromSelf(p)).GroupBy(p => RootOf(p).Path!, StringComparer.OrdinalIgnoreCase))
        {
            var exe = group.Key;
            var kind = group.Any(p => p.HasWindow)
                ? AppKind.Window
                : group.Any(p => tray.Contains(p.Path!) || tray.Contains(Path.GetFileName(p.Path!)))
                    ? AppKind.Tray
                    : AppKind.Background;
            apps.Add(new RunningApp(
                exe.ToLowerInvariant(),
                exe,
                DisplayName(exe),
                kind,
                group.Select(p => new ProcessRef(p.Pid, p.CreateTime)).ToList(),
                group.Sum(p => p.PrivateBytes)));
        }
        return apps;
    }

    public static string DisplayName(string exePath)
    {
        lock (NameCache)
            if (NameCache.TryGetValue(exePath, out var cached))
                return cached;
        string name;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            name = info.FileDescription?.Trim() is { Length: > 0 } d ? d
                : info.ProductName?.Trim() is { Length: > 0 } n ? n
                : Path.GetFileNameWithoutExtension(exePath);
        }
        catch (Exception)
        {
            name = Path.GetFileNameWithoutExtension(exePath);
        }
        lock (NameCache)
            return NameCache[exePath] = name;
    }

    // ================= Fermeture =================

    /// <summary>Demande poliment : WM_CLOSE à chaque fenêtre visible (comme cliquer sur la croix).</summary>
    public static int RequestClose(IEnumerable<ProcessRef> processes)
    {
        var pids = processes.Select(p => p.Pid).ToHashSet();
        var sent = 0;
        foreach (var (hwnd, pid) in VisibleWindows())
            if (pids.Contains(pid) && PostMessage(hwnd, WmClose, 0, 0))
                sent++;
        return sent;
    }

    /// <summary>Termine les processus (Fin de tâche). Renvoie ceux refusés faute de droits.</summary>
    public static List<ProcessRef> Terminate(IEnumerable<ProcessRef> processes)
    {
        var denied = new List<ProcessRef>();
        foreach (var p in processes)
        {
            var handle = OpenProcess(ProcessTerminate | ProcessQueryLimited, false, p.Pid);
            if (handle == 0)
            {
                if (Marshal.GetLastWin32Error() == 5 && IsAlive(p))
                    denied.Add(p);
                continue;
            }
            try
            {
                if (CreateTimeOf(handle) == p.CreateTime && !TerminateProcess(handle, 1) && Marshal.GetLastWin32Error() == 5)
                    denied.Add(p);
            }
            finally { CloseHandle(handle); }
        }
        return denied;
    }

    /// <summary>Processus lancés en administrateur : taskkill élevé (Windows affiche l'invite UAC).</summary>
    public static async Task<bool> TerminateElevatedAsync(IEnumerable<ProcessRef> processes)
    {
        var args = string.Join(" ", processes.Select(p => $"/PID {p.Pid}"));
        return await Elevation.RunAsync("taskkill.exe", "/F " + args);
    }

    public static bool IsAlive(ProcessRef p)
    {
        var handle = OpenProcess(ProcessQueryLimited, false, p.Pid);
        if (handle == 0)
            return Marshal.GetLastWin32Error() == 5; // existe mais protégé
        try
        {
            return CreateTimeOf(handle) == p.CreateTime && GetExitCodeProcess(handle, out var code) && code == StillActive;
        }
        finally { CloseHandle(handle); }
    }

    // ================= Zone de notification =================

    /// <summary>
    /// Exécutables qui ont déjà mis une icône dans la zone de notification, d'après
    /// HKCU\Control Panel\NotifyIconSettings (tenu par l'Explorateur de Windows 11).
    /// Chemins complets et noms de fichiers, pour suivre les dossiers versionnés (Discord\app-1.0.x).
    /// </summary>
    public static HashSet<string> TrayExecutables()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root is null)
            return set;
        foreach (var name in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(name);
            if (key?.GetValue("ExecutablePath") is not string raw)
                continue;
            var path = ResolveKnownFolder(raw);
            set.Add(path);
            set.Add(Path.GetFileName(path));
        }
        return set;
    }

    // « {6D809377-…}\Everything\Everything.exe » : un dossier connu (Program Files…) suivi du reste.
    private static string ResolveKnownFolder(string raw)
    {
        if (!raw.StartsWith('{'))
            return raw;
        var end = raw.IndexOf('}');
        if (end < 0 || !Guid.TryParse(raw.AsSpan(0, end + 1), out var id))
            return raw;
        if (SHGetKnownFolderPath(id, 0, 0, out var ptr) != 0)
            return raw;
        try
        {
            return Marshal.PtrToStringUni(ptr) + raw[(end + 1)..];
        }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    // ================= Fenêtres =================

    private static HashSet<int> WindowedProcessIds() => VisibleWindows().Select(w => w.Pid).ToHashSet();

    /// <summary>
    /// Fenêtres « de la barre des tâches » : visibles, sans propriétaire, pas des palettes, pas masquées
    /// (bureaux virtuels, apps suspendues) et avec un titre. Les apps du Store tournent dans
    /// ApplicationFrameHost : la fenêtre est attribuée au processus de l'app elle-même.
    /// </summary>
    private static List<(nint Hwnd, int Pid)> VisibleWindows()
    {
        var list = new List<(nint, int)>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != 0 || GetWindowTextLength(hwnd) == 0)
                return true;
            if ((GetWindowLongPtr(hwnd, GwlExStyle) & WsExToolWindow) != 0)
                return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            var appPid = (int)pid;
            if (IsFrameHost(hwnd))
            {
                // La vraie app est une fenêtre enfant d'un autre processus. WM_CLOSE reste envoyé au cadre.
                EnumChildWindows(hwnd, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out var childPid);
                    if (childPid == pid)
                        return true;
                    appPid = (int)childPid;
                    return false;
                }, 0);
            }
            list.Add((hwnd, appPid));
            return true;
        }, 0);
        return list;
    }

    private static bool IsFrameHost(nint hwnd)
    {
        var name = new char[64];
        var length = GetClassName(hwnd, name, name.Length);
        return new string(name, 0, length) == "ApplicationFrameWindow";
    }

    // ================= Lecture système =================

    private static List<(int Pid, int Parent, uint Session, long CreateTime, long PrivateBytes)> ReadSystemProcesses()
    {
        var size = 1 << 20;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (64 << 10));
                    continue;
                }
                if (status != 0)
                    throw new InvalidOperationException($"NtQuerySystemInformation: 0x{status:X8}");

                // SYSTEM_PROCESS_INFORMATION (64 bits) : décalages fixes, documentés dans winternl/ntexapi.
                var list = new List<(int, int, uint, long, long)>(512);
                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    var privateWs = Marshal.ReadInt64(entry, 8);
                    var createTime = Marshal.ReadInt64(entry, 32);
                    var pid = (int)Marshal.ReadIntPtr(entry, 80);
                    var parent = (int)Marshal.ReadIntPtr(entry, 88);
                    var sessionId = (uint)Marshal.ReadInt32(entry, 100);
                    list.Add((pid, parent, sessionId, createTime, privateWs));

                    var next = Marshal.ReadInt32(entry, 0);
                    if (next == 0)
                        break;
                    offset += next;
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    private static string? QueryPath(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimited, false, pid);
        if (handle == 0)
            return null;
        try
        {
            var buffer = new char[1024];
            var length = buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally { CloseHandle(handle); }
    }

    private static long CreateTimeOf(nint handle) =>
        GetProcessTimes(handle, out var creation, out _, out _, out _) ? creation : -1;

    // ================= Interop =================

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint ProcessTerminate = 0x0001, ProcessQueryLimited = 0x1000;
    private const uint StillActive = 259;
    private const uint WmClose = 0x0010, GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const int DwmwaCloaked = 14;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, nint buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(nint handle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint handle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(nint handle, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(nint handle, uint flags, [Out] char[] buffer, ref int size);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token, out nint path);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint cmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, [Out] char[] name, int max);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern long GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
