using System.Runtime.InteropServices;

namespace AppBureau.Shell;

/// <summary>
/// Icône dans la zone de notification. Clic gauche : ouvrir. Clic droit : menu (sombre).
/// Une fenêtre invisible reçoit les clics ; elle sert aussi de point de contact
/// pour une seconde instance qui demande à afficher la première.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    public const string WindowClass = "AppBureau.Tray";
    public const uint ShowRequestMessage = WmApp + 2; // envoyé par une seconde instance

    private const uint WmApp = 0x8000;
    private const uint CallbackMessage = WmApp + 1;
    private const int MenuOpen = 1, MenuQuit = 2, MenuProfileBase = 100;

    private readonly WndProc _wndProc; // Gardé en vie : Windows l'appelle.
    private readonly IntPtr _window;
    private readonly IntPtr _icon;
    private readonly uint _taskbarCreated;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? QuitRequested;

    /// <summary>Un profil choisi dans le sous-menu « Appliquer un profil » (son id).</summary>
    public event Action<string>? ProfileRequested;

    /// <summary>Profils proposés dans le menu : id, nom, actif.</summary>
    public Func<IReadOnlyList<(string Id, string Name, bool Active)>>? ProfilesProvider { get; set; }

    public TrayIcon(string iconPath, string tooltip)
    {
        EnableDarkMenus();

        _wndProc = OnMessage;
        var instance = GetModuleHandle(null);
        var windowClass = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = instance,
            ClassName = WindowClass,
        };
        RegisterClassEx(ref windowClass);

        // Fenêtre de premier niveau jamais affichée (pas « message-only ») : elle reçoit
        // le message diffusé « TaskbarCreated » et une seconde instance la trouve par FindWindow.
        _window = CreateWindowEx(WsExToolWindow, WindowClass, "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        _icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon,
            GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon), LrLoadFromFile);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        Tooltip = tooltip;

        Add();
    }

    private string Tooltip { get; }

    private void Add()
    {
        var data = NewData(NifMessage | NifIcon | NifTip);
        Shell_NotifyIcon(NimAdd, ref data);
    }

    /// <summary>Notification Windows (bulle de l'icône). Un clic dessus ouvre l'app.</summary>
    public void Notify(string title, string text)
    {
        var data = NewData(NifInfo);
        data.InfoTitle = title.Length > 63 ? title[..63] : title;
        data.Info = text.Length > 255 ? text[..255] : text;
        data.InfoFlags = NiifInfo;
        Shell_NotifyIcon(NimModify, ref data);
    }

    private NotifyIconData NewData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = _window,
        Id = 1,
        Flags = flags,
        CallbackMessage = CallbackMessage,
        Icon = _icon,
        Tip = Tooltip,
        Info = "",
        InfoTitle = "",
    };

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == CallbackMessage)
        {
            switch ((uint)lParam.ToInt64() & 0xFFFF)
            {
                case WmLButtonUp:
                case NinBalloonUserClick:
                    OpenRequested?.Invoke();
                    break;
                case WmRButtonUp:
                    ShowMenu();
                    break;
            }
            return IntPtr.Zero;
        }

        if (message == ShowRequestMessage)
        {
            OpenRequested?.Invoke();
            return IntPtr.Zero;
        }

        // L'Explorateur a redémarré : la zone de notification est neuve, on se réinscrit.
        if (message == _taskbarCreated && !_disposed)
            Add();

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        var profiles = ProfilesProvider?.Invoke() ?? [];
        try
        {
            AppendMenu(menu, MfString, MenuOpen, Loc.T("Ouvrir Manage Everything"));
            AppendMenu(menu, MfSeparator, 0, null);

            // Sous-menu : appliquer un profil sans ouvrir la fenêtre (détruit avec le menu parent).
            if (profiles.Count > 0)
            {
                var sub = CreatePopupMenu();
                for (var i = 0; i < profiles.Count; i++)
                    AppendMenu(sub, MfString | (profiles[i].Active ? MfChecked : 0), MenuProfileBase + i, profiles[i].Name);
                AppendMenu(menu, MfPopup, (int)sub, Loc.T("Appliquer un profil"));
                AppendMenu(menu, MfSeparator, 0, null);
            }
            AppendMenu(menu, MfString, MenuQuit, Loc.T("Quitter"));
            SetMenuDefaultItem(menu, MenuOpen, 0);

            GetCursorPos(out var point);
            // Sans cela, le menu ne se ferme pas quand on clique ailleurs.
            SetForegroundWindow(_window);
            var command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, point.X, point.Y, _window, IntPtr.Zero);
            PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);

            if (command == MenuOpen)
                OpenRequested?.Invoke();
            else if (command == MenuQuit)
                QuitRequested?.Invoke();
            else if (command >= MenuProfileBase && command - MenuProfileBase < profiles.Count)
                ProfileRequested?.Invoke(profiles[command - MenuProfileBase].Id);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    // Menus Win32 en thème sombre : fonctions non documentées d'uxtheme (Windows 10 1903+).
    // Si elles manquent, le menu reste clair : rien d'autre ne change.
    private static void EnableDarkMenus()
    {
        try
        {
            SetPreferredAppMode(2); // 2 = toujours sombre
            FlushMenuThemes();
        }
        catch (EntryPointNotFoundException) { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var data = NewData(0);
        Shell_NotifyIcon(NimDelete, ref data);
        DestroyIcon(_icon);
        DestroyWindow(_window);
    }

    // ---- Win32 ----

    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NiifInfo = 0x1;
    private const uint WmLButtonUp = 0x202, WmRButtonUp = 0x205, NinBalloonUserClick = 0x405;
    private const uint MfString = 0x0, MfSeparator = 0x800, MfChecked = 0x8, MfPopup = 0x10;
    private const uint TpmReturnCmd = 0x100, TpmRightButton = 0x2;
    private const uint ImageIcon = 1, LrLoadFromFile = 0x10;
    private const int SmCxSmIcon = 49, SmCySmIcon = 50;
    private const uint WsExToolWindow = 0x80;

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, int id, string? text);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr menu, int item, uint byPosition);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
}
