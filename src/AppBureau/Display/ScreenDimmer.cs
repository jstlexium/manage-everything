using System.Runtime.InteropServices;

namespace AppBureau.Display;

/// <summary>
/// Luminosité logicielle : un voile noir semi-transparent, posé au-dessus de tout,
/// qui laisse passer la souris. Marche sur tout écran, quel que soit le pilote
/// (sur ce PC, ni le DDC/CI ni la rampe gamma ne sont acceptés).
/// Les voiles vivent avec l'application : la fermer rend la luminosité normale.
/// Limite : un jeu en plein écran exclusif passe par-dessus le voile.
/// </summary>
public static class ScreenDimmer
{
    private const string ClassName = "AppBureau.ScreenDimmer";
    private const double MinimumLevel = 0.10; // Jamais d'écran complètement noir.

    private static readonly Dictionary<string, (IntPtr Window, double Level)> Overlays = new(StringComparer.OrdinalIgnoreCase);
    private static WndProc? _wndProc; // Gardé en vie : Windows l'appelle tant que la classe existe.
    private static bool _classRegistered;

    /// <summary>Niveau actuel (0,1–1) ; 1 = pas de voile.</summary>
    public static double GetLevel(string gdiName) =>
        Overlays.TryGetValue(gdiName, out var overlay) ? overlay.Level : 1.0;

    /// <summary>Pose, ajuste ou retire le voile. À appeler depuis le thread UI.</summary>
    public static void SetLevel(string gdiName, double level)
    {
        level = Math.Clamp(level, MinimumLevel, 1);
        Overlays.TryGetValue(gdiName, out var overlay);

        if (level >= 0.995)
        {
            if (overlay.Window != IntPtr.Zero)
                DestroyWindow(overlay.Window);
            Overlays.Remove(gdiName);
            return;
        }

        if (GetMonitorBounds(gdiName) is not { } bounds)
            return;

        var window = overlay.Window;
        if (window == IntPtr.Zero)
        {
            EnsureClass();
            window = CreateWindowEx(
                WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
                ClassName, "", WsPopup,
                bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (window == IntPtr.Zero)
                return;
            ShowWindow(window, SwShowNoActivate);
        }
        else
        {
            // L'écran a pu changer de résolution ou de place : on recale le voile.
            SetWindowPos(window, HwndTopmost, bounds.Left, bounds.Top,
                bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, SwpNoActivate);
        }

        SetLayeredWindowAttributes(window, 0, (byte)Math.Round((1 - level) * 255), LwaAlpha);
        Overlays[gdiName] = (window, level);
    }

    private static void EnsureClass()
    {
        if (_classRegistered)
            return;

        _wndProc = DefWindowProc;
        var windowClass = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = GetModuleHandle(null),
            Background = GetStockObject(BlackBrush),
            ClassName = ClassName,
        };
        _classRegistered = RegisterClassEx(ref windowClass) != 0;
    }

    private static Rect? GetMonitorBounds(string gdiName)
    {
        Rect? result = null;
        DisplayNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
            if (DisplayNative.GetMonitorInfo(monitor, ref info)
                && string.Equals(info.DeviceName, gdiName, StringComparison.OrdinalIgnoreCase))
            {
                result = info.Monitor;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    // ---- Win32 ----

    private const uint WsPopup = 0x80000000;
    private const uint WsExLayered = 0x80000, WsExTransparent = 0x20, WsExTopmost = 0x8,
        WsExToolWindow = 0x80, WsExNoActivate = 0x8000000;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoActivate = 0x10;
    private const uint LwaAlpha = 0x2;
    private const int BlackBrush = 4;
    private static readonly IntPtr HwndTopmost = new(-1);

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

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

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
