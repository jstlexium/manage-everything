using System.Runtime.InteropServices;

namespace AppBureau.Display;

public readonly record struct DisplayMode(int Width, int Height, int RefreshRate);

/// <summary>Un écran actif, tel que Windows le voit.</summary>
public sealed record DisplayInfo(
    string GdiName,          // "\\.\DISPLAY1" : identifiant pour les modes
    string FriendlyName,     // nom lu dans l'EDID de l'écran
    bool IsPrimary,
    IntPtr MonitorHandle,    // HMONITOR, pour le DDC/CI
    Luid AdapterId,          // adaptateur + cible : pour le HDR
    uint TargetId,
    Luid SourceAdapterId,    // adaptateur + source : pour l'échelle
    uint SourceId);

public sealed class DisplayService
{
    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var monitors = GetMonitorHandles();
        var result = new List<DisplayInfo>();

        foreach (var path in QueryActivePaths())
        {
            var source = new DisplayConfigSourceDeviceName
            {
                Header = Header<DisplayConfigSourceDeviceName>(DisplayNative.GetSourceName, path.SourceInfo.AdapterId, path.SourceInfo.Id),
            };
            if (DisplayNative.DisplayConfigGetDeviceInfo(ref source) != 0)
                continue;

            var target = new DisplayConfigTargetDeviceName
            {
                Header = Header<DisplayConfigTargetDeviceName>(DisplayNative.GetTargetName, path.TargetInfo.AdapterId, path.TargetInfo.Id),
            };
            var name = DisplayNative.DisplayConfigGetDeviceInfo(ref target) == 0 && !string.IsNullOrWhiteSpace(target.MonitorFriendlyDeviceName)
                ? target.MonitorFriendlyDeviceName
                : null;

            var gdi = source.ViewGdiDeviceName;
            monitors.TryGetValue(gdi, out var monitor);
            result.Add(new DisplayInfo(
                gdi,
                name ?? $"Écran {gdi.TrimStart('\\', '.').Replace("DISPLAY", "")}",
                monitor.IsPrimary,
                monitor.Handle,
                path.TargetInfo.AdapterId,
                path.TargetInfo.Id,
                path.SourceInfo.AdapterId,
                path.SourceInfo.Id));
        }

        // Écran principal d'abord, puis l'ordre de Windows.
        return result
            .GroupBy(d => d.GdiName).Select(g => g.First()) // un écran cloné apparaît une fois
            .OrderByDescending(d => d.IsPrimary).ThenBy(d => d.GdiName, StringComparer.Ordinal)
            .ToList();
    }

    public DisplayMode? GetCurrentMode(string gdiName)
    {
        var mode = DevMode.Create();
        return DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref mode)
            ? new DisplayMode(mode.PelsWidth, mode.PelsHeight, mode.DisplayFrequency)
            : null;
    }

    /// <summary>Position et taille de l'écran sur le bureau virtuel, en pixels.</summary>
    public (int X, int Y, int Width, int Height)? GetBounds(string gdiName)
    {
        var mode = DevMode.Create();
        return DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref mode)
            ? (mode.PositionX, mode.PositionY, mode.PelsWidth, mode.PelsHeight)
            : null;
    }

    public IReadOnlyList<DisplayMode> GetModes(string gdiName)
    {
        var modes = new HashSet<DisplayMode>();
        var mode = DevMode.Create();
        for (var i = 0; DisplayNative.EnumDisplaySettings(gdiName, i, ref mode); i++)
        {
            if (mode.BitsPerPel == 32 && mode.DisplayFrequency > 1)
                modes.Add(new DisplayMode(mode.PelsWidth, mode.PelsHeight, mode.DisplayFrequency));
        }
        return modes.ToList();
    }

    /// <summary>Applique résolution + fréquence. Renvoie false si Windows refuse.</summary>
    public bool SetMode(string gdiName, DisplayMode target)
    {
        var mode = DevMode.Create();
        if (!DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref mode))
            return false;

        mode.PelsWidth = target.Width;
        mode.PelsHeight = target.Height;
        mode.DisplayFrequency = target.RefreshRate;
        mode.Fields = DisplayNative.DmPelsWidth | DisplayNative.DmPelsHeight | DisplayNative.DmDisplayFrequency;

        return DisplayNative.ChangeDisplaySettingsEx(gdiName, ref mode, IntPtr.Zero, DisplayNative.CdsUpdateRegistry, IntPtr.Zero)
            == DisplayNative.DispChangeSuccessful;
    }
    // ---- Orientation (valeurs DMDO_* : 0 paysage, 1 portrait, 2 paysage retourné, 3 portrait retourné) ----

    public int GetOrientation(string gdiName)
    {
        var mode = DevMode.Create();
        return DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref mode) ? mode.DisplayOrientation : 0;
    }

    public bool SetOrientation(string gdiName, int orientation)
    {
        var mode = DevMode.Create();
        if (!DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref mode))
            return false;

        // Passer de paysage à portrait (ou l'inverse) échange largeur et hauteur.
        if ((mode.DisplayOrientation + orientation) % 2 == 1)
            (mode.PelsWidth, mode.PelsHeight) = (mode.PelsHeight, mode.PelsWidth);
        mode.DisplayOrientation = orientation;
        mode.Fields = DisplayNative.DmDisplayOrientation | DisplayNative.DmPelsWidth | DisplayNative.DmPelsHeight;

        return DisplayNative.ChangeDisplaySettingsEx(gdiName, ref mode, IntPtr.Zero, DisplayNative.CdsUpdateRegistry, IntPtr.Zero)
            == DisplayNative.DispChangeSuccessful;
    }

    // ---- Échelle (Paramètres › Affichage › Échelle) ----

    // Les crans de Windows ; « 0 » = l'échelle recommandée pour l'écran.
    private static readonly int[] ScaleSteps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    /// <summary>Échelles proposées par Windows pour cet écran, l'actuelle et la recommandée (en %).</summary>
    public (IReadOnlyList<int> Steps, int Current, int Recommended)? GetScale(DisplayInfo display)
    {
        var info = new DisplayConfigGetDpiScale
        {
            Header = Header<DisplayConfigGetDpiScale>(DisplayNative.GetDpiScale, display.SourceAdapterId, display.SourceId),
        };
        if (DisplayNative.DisplayConfigGetDeviceInfo(ref info) != 0)
            return null;

        var recommended = -info.MinScaleRel;
        var max = Math.Min(ScaleSteps.Length - 1, recommended + info.MaxScaleRel);
        if (recommended < 0 || recommended > max)
            return null;
        var current = Math.Clamp(recommended + info.CurScaleRel, 0, max);
        return (ScaleSteps[..(max + 1)], ScaleSteps[current], ScaleSteps[recommended]);
    }

    public bool SetScale(DisplayInfo display, int percent)
    {
        var step = Array.IndexOf(ScaleSteps, percent);
        if (step < 0 || GetScale(display) is not { } scale)
            return false;

        var set = new DisplayConfigSetDpiScale
        {
            Header = Header<DisplayConfigSetDpiScale>(DisplayNative.SetDpiScale, display.SourceAdapterId, display.SourceId),
            ScaleRel = step - Array.IndexOf(ScaleSteps, scale.Recommended),
        };
        return DisplayNative.DisplayConfigSetDeviceInfo(ref set) == 0;
    }

    // ---- Écran principal ----

    /// <summary>
    /// Fait de cet écran l'écran principal : il passe en (0, 0) et les autres se décalent d'autant,
    /// pour garder la disposition. Tout est appliqué d'un coup.
    /// </summary>
    public bool SetPrimary(string gdiName, IEnumerable<string> allGdiNames)
    {
        var target = DevMode.Create();
        if (!DisplayNative.EnumDisplaySettings(gdiName, DisplayNative.EnumCurrentSettings, ref target))
            return false;
        var (dx, dy) = (target.PositionX, target.PositionY);

        foreach (var name in allGdiNames)
        {
            var mode = DevMode.Create();
            if (!DisplayNative.EnumDisplaySettings(name, DisplayNative.EnumCurrentSettings, ref mode))
                return false;
            mode.PositionX -= dx;
            mode.PositionY -= dy;
            mode.Fields = DisplayNative.DmPosition;

            var flags = DisplayNative.CdsUpdateRegistry | DisplayNative.CdsNoReset;
            if (string.Equals(name, gdiName, StringComparison.OrdinalIgnoreCase))
                flags |= DisplayNative.CdsSetPrimary;
            if (DisplayNative.ChangeDisplaySettingsEx(name, ref mode, IntPtr.Zero, flags, IntPtr.Zero) != DisplayNative.DispChangeSuccessful)
                return false;
        }
        return DisplayNative.ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero) == DisplayNative.DispChangeSuccessful;
    }

    /// <summary>(possible, actif) ; (false, false) si l'écran ne gère pas le HDR.</summary>
    public (bool Supported, bool Enabled) GetHdr(DisplayInfo display)
    {
        var info = new DisplayConfigGetAdvancedColorInfo
        {
            Header = Header<DisplayConfigGetAdvancedColorInfo>(DisplayNative.GetAdvancedColorInfo, display.AdapterId, display.TargetId),
        };
        if (DisplayNative.DisplayConfigGetDeviceInfo(ref info) != 0)
            return (false, false);
        return ((info.Value & 0x1) != 0, (info.Value & 0x2) != 0);
    }

    public bool SetHdr(DisplayInfo display, bool enabled)
    {
        var state = new DisplayConfigSetAdvancedColorState
        {
            Header = Header<DisplayConfigSetAdvancedColorState>(DisplayNative.SetAdvancedColorState, display.AdapterId, display.TargetId),
            Value = enabled ? 1u : 0u,
        };
        return DisplayNative.DisplayConfigSetDeviceInfo(ref state) == 0;
    }

    /// <summary>Ouvre le canal DDC/CI de l'écran ; null si Windows ne trouve pas d'écran physique.</summary>
    public DdcMonitor? OpenDdc(DisplayInfo display)
    {
        if (display.MonitorHandle == IntPtr.Zero
            || !DisplayNative.GetNumberOfPhysicalMonitorsFromHMONITOR(display.MonitorHandle, out var count)
            || count == 0)
            return null;

        var physical = new PhysicalMonitor[count];
        if (!DisplayNative.GetPhysicalMonitorsFromHMONITOR(display.MonitorHandle, count, physical))
            return null;

        // Un HMONITOR peut regrouper plusieurs écrans clonés : on pilote le premier, on libère les autres.
        for (var i = 1; i < physical.Length; i++)
            DisplayNative.DestroyPhysicalMonitor(physical[i].Handle);
        return new DdcMonitor(physical[0].Handle);
    }

    private static DisplayConfigPathInfo[] QueryActivePaths()
    {
        // La configuration peut changer entre les deux appels : on réessaie si le tampon est trop petit.
        const int ErrorInsufficientBuffer = 122;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (DisplayNative.GetDisplayConfigBufferSizes(DisplayNative.QdcOnlyActivePaths, out var pathCount, out var modeCount) != 0)
                return [];

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            var status = DisplayNative.QueryDisplayConfig(DisplayNative.QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (status == 0)
                return paths[..(int)pathCount];
            if (status != ErrorInsufficientBuffer)
                return [];
        }
        return [];
    }

    private static Dictionary<string, (IntPtr Handle, bool IsPrimary)> GetMonitorHandles()
    {
        var result = new Dictionary<string, (IntPtr, bool)>(StringComparer.OrdinalIgnoreCase);
        DisplayNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
            if (DisplayNative.GetMonitorInfo(monitor, ref info))
                result[info.DeviceName] = (monitor, (info.Flags & DisplayNative.MonitorInfoPrimary) != 0);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static DisplayConfigDeviceInfoHeader Header<T>(uint type, Luid adapter, uint id) where T : struct => new()
    {
        Type = type,
        Size = (uint)Marshal.SizeOf<T>(),
        AdapterId = adapter,
        Id = id,
    };
}
