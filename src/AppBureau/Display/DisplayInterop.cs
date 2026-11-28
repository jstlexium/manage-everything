using System.Runtime.InteropServices;

namespace AppBureau.Display;

// Interop affichage : modes (GDI), noms et HDR (DisplayConfig), luminosité (DDC/CI via dxva2).
// Les tailles de structures doivent correspondre exactement aux en-têtes Windows.

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DevMode
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    public short SpecVersion;
    public short DriverVersion;
    public short Size;
    public short DriverExtra;
    public int Fields;
    public int PositionX;
    public int PositionY;
    public int DisplayOrientation;
    public int DisplayFixedOutput;
    public short Color;
    public short Duplex;
    public short YResolution;
    public short TTOption;
    public short Collate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
    public short LogPixels;
    public int BitsPerPel;
    public int PelsWidth;
    public int PelsHeight;
    public int DisplayFlags;
    public int DisplayFrequency;
    public int IcmMethod;
    public int IcmIntent;
    public int MediaType;
    public int DitherType;
    public int Reserved1;
    public int Reserved2;
    public int PanningWidth;
    public int PanningHeight;

    public static DevMode Create() => new() { Size = (short)Marshal.SizeOf<DevMode>(), DeviceName = "", FormName = "" };
}

[StructLayout(LayoutKind.Sequential)]
public struct Luid
{
    public uint LowPart;
    public int HighPart;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigRational
{
    public uint Numerator;
    public uint Denominator;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathSourceInfo
{
    public Luid AdapterId;
    public uint Id;
    public uint ModeInfoIdx;
    public uint StatusFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathTargetInfo
{
    public Luid AdapterId;
    public uint Id;
    public uint ModeInfoIdx;
    public uint OutputTechnology;
    public uint Rotation;
    public uint Scaling;
    public DisplayConfigRational RefreshRate;
    public uint ScanLineOrdering;
    public int TargetAvailable;
    public uint StatusFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigPathInfo
{
    public DisplayConfigPathSourceInfo SourceInfo;
    public DisplayConfigPathTargetInfo TargetInfo;
    public uint Flags;
}

// Seule la taille compte ici (64 octets) : l'app ne lit pas les modes DisplayConfig.
[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigModeInfo
{
    public uint InfoType;
    public uint Id;
    public Luid AdapterId;
    public ulong Union0, Union1, Union2, Union3, Union4, Union5;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigDeviceInfoHeader
{
    public uint Type;
    public uint Size;
    public Luid AdapterId;
    public uint Id;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DisplayConfigSourceDeviceName
{
    public DisplayConfigDeviceInfoHeader Header;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string ViewGdiDeviceName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DisplayConfigTargetDeviceName
{
    public DisplayConfigDeviceInfoHeader Header;
    public uint Flags;
    public uint OutputTechnology;
    public ushort EdidManufactureId;
    public ushort EdidProductCodeId;
    public uint ConnectorInstance;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string MonitorFriendlyDeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string MonitorDevicePath;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigGetAdvancedColorInfo
{
    public DisplayConfigDeviceInfoHeader Header;
    public uint Value; // bit 0 : HDR possible, bit 1 : HDR actif
    public uint ColorEncoding;
    public uint BitsPerColorChannel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigSetAdvancedColorState
{
    public DisplayConfigDeviceInfoHeader Header;
    public uint Value; // bit 0 : activer le HDR
}

// Échelle (100 %, 125 %…) : requêtes non documentées, celles de Paramètres › Affichage.
// Les valeurs sont des crans relatifs à l'échelle recommandée.
[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigGetDpiScale
{
    public DisplayConfigDeviceInfoHeader Header;
    public int MinScaleRel;
    public int CurScaleRel;
    public int MaxScaleRel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DisplayConfigSetDpiScale
{
    public DisplayConfigDeviceInfoHeader Header;
    public int ScaleRel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MonitorInfoEx
{
    public int Size;
    public Rect Monitor;
    public Rect Work;
    public uint Flags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PhysicalMonitor
{
    public IntPtr Handle;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
}

internal static class DisplayNative
{
    public const int EnumCurrentSettings = -1;
    public const int DmPelsWidth = 0x80000;
    public const int DmPelsHeight = 0x100000;
    public const int DmDisplayFrequency = 0x400000;
    public const int DmPosition = 0x20;
    public const int DmDisplayOrientation = 0x80;
    public const uint CdsUpdateRegistry = 0x1;
    public const uint CdsSetPrimary = 0x10;
    public const uint CdsNoReset = 0x10000000;
    public const int DispChangeSuccessful = 0;

    public const uint QdcOnlyActivePaths = 0x2;
    public const uint GetSourceName = 1;
    public const uint GetTargetName = 2;
    public const uint GetAdvancedColorInfo = 9;
    public const uint SetAdvancedColorState = 10;
    public const uint GetDpiScale = unchecked((uint)-3);
    public const uint SetDpiScale = unchecked((uint)-4);

    public const uint MonitorInfoPrimary = 0x1;

    // Codes VCP (norme MCCS) lus/écrits en DDC/CI.
    public const byte VcpBrightness = 0x10;
    public const byte VcpContrast = 0x12;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    // Sans écran ni mode : applique d'un coup les changements préparés avec CdsNoReset.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int ChangeDisplaySettingsEx(string? deviceName, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

    [DllImport("user32.dll")]
    public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] DisplayConfigPathInfo[] paths,
        ref uint numModes, [Out] DisplayConfigModeInfo[] modes, IntPtr topologyId);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName request);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName request);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigGetAdvancedColorInfo request);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigSetDeviceInfo(ref DisplayConfigSetAdvancedColorState request);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigGetDpiScale request);

    [DllImport("user32.dll")]
    public static extern int DisplayConfigSetDeviceInfo(ref DisplayConfigSetDpiScale request);

    public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool DestroyPhysicalMonitor(IntPtr physicalMonitor);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr physicalMonitor, byte code, IntPtr type, out uint current, out uint maximum);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool SetVCPFeature(IntPtr physicalMonitor, byte code, uint value);
}
