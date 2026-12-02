using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.UI.Dispatching;

namespace AppBureau.Optimization;

/// <summary>
/// Petit compteur de FPS posé en haut à droite de la fenêtre au premier plan (le jeu).
/// Les images sont comptées par ETW (événements Present de DXGI et du noyau graphique DxgKrnl, comme PresentMon) :
/// rien n'est injecté dans le jeu, donc rien que les anti-triche puissent reprocher.
/// ETW en temps réel exige l'administrateur : le comptage tourne dans l'app relancée en admin
/// (--fps-trace), qui écrit chaque seconde « pid fps » dans un fichier lu ici.
/// DxgKrnl couvre aussi OpenGL et Vulkan (vu sur Minecraft Java). Limite : un vrai plein écran exclusif peut passer devant.
/// </summary>
public static class FpsOverlay
{
    public const string HelperFlag = "--fps-trace";
    private const string ClassName = "AppBureau.FpsOverlay";
    private const int PresentStartId = 42;
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private const int KernelPresentId = 184;
    private const ulong KernelPresentKeyword = 0x8000000; // Mot-clé des événements Present : évite le flot des autres (≈ 10 000/s).
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private static readonly string DataFile = Path.Combine(Path.GetTempPath(), "ManageEverything-fps.txt");
    private static readonly string StopFile = DataFile + ".stop";

    private static DispatcherQueueTimer? _timer;
    private static IntPtr _window, _background;
    private static string _text = "";
    private static int? _lastFps;
    private static WndProc? _wndProc; // Gardé en vie : Windows l'appelle tant que la classe existe.

    public static bool IsRunning => _timer is not null;

    /// <summary>Lance le comptage (invite UAC) et le compteur. false si l'invite a été refusée. Thread UI.</summary>
    public static bool Start()
    {
        if (IsRunning)
            return true;
        File.Delete(StopFile);
        File.Delete(DataFile);
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{HelperFlag} {Environment.ProcessId} \"{DataFile}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
            })?.Dispose();
        }
        catch (Win32Exception)
        {
            return false; // 1223 : « Non » dans l'invite UAC
        }

        CreateWindow();
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        return true;
    }

    public static void Stop()
    {
        if (!IsRunning)
            return;
        _timer!.Stop();
        _timer = null;
        File.WriteAllText(StopFile, ""); // L'assistant admin ne peut pas être tué d'ici : il lit ce signal.
        DestroyWindow(_window);
        _window = IntPtr.Zero;
    }

    private static void Update()
    {
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out var pid);
        var fps = pid != Environment.ProcessId ? ReadFps((int)pid) : null;
        if (fps is not > 0 || DwmGetWindowAttribute(foreground, DwmwaExtendedFrameBounds, out var game, Marshal.SizeOf<Rect>()) != 0)
        {
            ShowWindow(_window, SwHide);
            return;
        }

        var scale = GetDpiForWindow(foreground) / 96.0;
        int width = (int)(150 * scale), height = (int)(48 * scale), margin = (int)(10 * scale);
        // Remis au premier plan à chaque passage : le jeu peut repasser devant en changeant de mode.
        SetWindowPos(_window, HwndTopmost, game.Right - width - margin, game.Top + margin, width, height, SwpNoActivate | SwpShowWindow);

        var text = $"{fps} FPS";
        if (text != _text)
        {
            _text = text;
            InvalidateRect(_window, IntPtr.Zero, true);
        }
    }

    /// <summary>FPS du processus d'après le dernier relevé de l'assistant ; null si absent ou périmé.</summary>
    private static int? ReadFps(int pid)
    {
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(DataFile) > TimeSpan.FromSeconds(2))
                return null;
            // FileShare.Delete : l'assistant peut remplacer le fichier pendant la lecture.
            using var reader = new StreamReader(new FileStream(DataFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            _lastFps = null;
            while (reader.ReadLine() is { } line)
                if (line.Split(' ') is [var p, var f] && p == pid.ToString())
                    _lastFps = int.Parse(f);
        }
        catch (IOException) { } // Fichier en cours de remplacement : on garde la dernière valeur au lieu de faire clignoter.
        return _lastFps;
    }

    /// <summary>Mode assistant (admin, sans fenêtre) : compte les Present par processus jusqu'à l'arrêt ou la fermeture de l'app.</summary>
    public static void RunHelper(string[] cli)
    {
        var i = Array.IndexOf(cli, HelperFlag);
        if (i + 2 >= cli.Length || !int.TryParse(cli[i + 1], out var parentId))
            return;
        var file = cli[i + 2];
        Process parent;
        try
        {
            parent = Process.GetProcessById(parentId);
        }
        catch (ArgumentException)
        {
            return; // L'app s'est fermée entre-temps.
        }

        // Heures des images de la dernière seconde, à part par source (true = noyau) :
        // un jeu DirectX émet les deux, on garde le plus grand, sans additionner.
        var frames = new Dictionary<(int Pid, bool Kernel), Queue<long>>();
        var clock = Stopwatch.StartNew();
        using var session = new TraceEventSession("ManageEverything-FPS"); // Même nom : remplace une session restée ouverte.
        session.EnableProvider(DxgiProvider, TraceEventLevel.Informational);
        session.EnableProvider(DxgKrnlProvider, TraceEventLevel.Verbose, KernelPresentKeyword);
        session.Source.AllEvents += e =>
        {
            bool kernel = e.ProviderGuid == DxgKrnlProvider && (int)e.ID == KernelPresentId;
            if (kernel || (e.ProviderGuid == DxgiProvider && (int)e.ID == PresentStartId))
                lock (frames)
                {
                    if (!frames.TryGetValue((e.ProcessID, kernel), out var times))
                        frames[(e.ProcessID, kernel)] = times = new Queue<long>();
                    times.Enqueue(clock.ElapsedMilliseconds);
                }
        };

        new Thread(() =>
        {
            while (!parent.HasExited && !File.Exists(file + ".stop"))
            {
                Thread.Sleep(100);
                session.Flush(); // Sinon ETW ne livre les événements qu'une fois par seconde, par paquets.
                string text;
                lock (frames)
                {
                    var oneSecondAgo = clock.ElapsedMilliseconds - 1000;
                    foreach (var times in frames.Values)
                        while (times.Count > 0 && times.Peek() < oneSecondAgo)
                            times.Dequeue();
                    text = string.Join("\n", frames.Where(f => f.Value.Count > 0).GroupBy(f => f.Key.Pid)
                        .Select(g => $"{g.Key} {g.Max(f => f.Value.Count)}"));
                }
                try
                {
                    File.WriteAllText(file + ".tmp", text);
                    File.Move(file + ".tmp", file, true);
                }
                catch (IOException) { }
            }
            session.Dispose(); // Débloque Process() ci-dessous.
        }) { IsBackground = true }.Start();

        session.Source.Process();
    }

    // ---- Fenêtre : popup posée au-dessus de tout, traversée par la souris, jamais activée ----

    private static void CreateWindow()
    {
        if (_wndProc is null)
        {
            _wndProc = WindowProc;
            _background = CreateSolidBrush(0x141414);
            var windowClass = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                Instance = GetModuleHandle(null),
                Background = _background,
                ClassName = ClassName,
            };
            RegisterClassEx(ref windowClass);
        }
        _text = "";
        _window = CreateWindowEx(WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
            ClassName, "", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        SetLayeredWindowAttributes(_window, 0, 215, LwaAlpha);
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message != WmPaint)
            return DefWindowProc(hwnd, message, wParam, lParam);

        var dc = GetDC(hwnd);
        GetClientRect(hwnd, out var rect);
        FillRect(dc, ref rect, _background);
        SetBkMode(dc, Transparent);
        SetTextColor(dc, 0x7CFF5A); // BGR : vert vif
        var font = CreateFont(-(int)(rect.Bottom * 0.6), 0, 0, 0, 700, 0, 0, 0, 0, 0, 0, ClearTypeQuality, 0, "Segoe UI");
        var old = SelectObject(dc, font);
        DrawText(dc, _text, -1, ref rect, DtCenter | DtVCenter | DtSingleLine);
        SelectObject(dc, old);
        DeleteObject(font);
        ReleaseDC(hwnd, dc);
        ValidateRect(hwnd, IntPtr.Zero);
        return IntPtr.Zero;
    }

    // ---- Win32 ----

    private const uint WsPopup = 0x80000000;
    private const uint WsExLayered = 0x80000, WsExTransparent = 0x20, WsExTopmost = 0x8,
        WsExToolWindow = 0x80, WsExNoActivate = 0x8000000;
    private const int SwHide = 0;
    private const uint SwpNoActivate = 0x10, SwpShowWindow = 0x40;
    private const uint LwaAlpha = 0x2;
    private const uint WmPaint = 0xF;
    private const int Transparent = 1;
    private const uint ClearTypeQuality = 5;
    private const uint DtCenter = 0x1, DtVCenter = 0x4, DtSingleLine = 0x20;
    private const int DwmwaExtendedFrameBounds = 9;
    private static readonly IntPtr HwndTopmost = new(-1);

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);

    [DllImport("user32.dll")]
    private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawText(IntPtr dc, string text, int length, ref Rect rect, uint format);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr dc, uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision,
        uint quality, uint pitchAndFamily, string face);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
