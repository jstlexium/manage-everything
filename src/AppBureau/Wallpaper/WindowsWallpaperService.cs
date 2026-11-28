using System.Runtime.InteropServices;
using System.Text.Json;

namespace AppBureau.Wallpaper;

/// <summary>Un fond fourni avec l'app (dossier Wallpapers, photos CC0 de Wikimedia Commons).</summary>
public sealed record BuiltinWallpaper(string Path, string Title, string Category, string Author, string License, string Source);

/// <summary>Un écran vu par Windows : son identifiant et sa position (pour les ranger de gauche à droite).</summary>
public sealed record WindowsMonitor(string Id, int Left, int Top);

/// <summary>
/// Fond d'écran Windows classique (image fixe), sans Wallpaper Engine : passe par IDesktopWallpaper,
/// l'interface de Windows qui sait mettre une image différente sur chaque écran.
/// </summary>
public static class WindowsWallpaperService
{
    public static string BuiltinFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "Wallpapers");

    public static List<BuiltinWallpaper> LoadBuiltin()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(BuiltinFolder, "manifest.json")));
            var list = new List<BuiltinWallpaper>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var path = Path.Combine(BuiltinFolder, e.GetProperty("file").GetString()!);
                if (File.Exists(path))
                    list.Add(new BuiltinWallpaper(path,
                        e.GetProperty("title").GetString() ?? "",
                        e.GetProperty("category").GetString() ?? "",
                        e.GetProperty("author").GetString() ?? "",
                        e.GetProperty("license").GetString() ?? "",
                        e.GetProperty("source").GetString() ?? ""));
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Écrans branchés, de gauche à droite quand Windows donne leur position (l'ordre « Écran 1, 2… » de la page).</summary>
    public static List<WindowsMonitor> GetMonitors()
    {
        var result = new List<WindowsMonitor>();
        try
        {
            Use(w =>
            {
                w.GetMonitorDevicePathCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    // Windows renvoie parfois des entrées vides en plus des vrais écrans : on les ignore.
                    if (w.GetMonitorDevicePathAt(i, out var id) != 0 || string.IsNullOrEmpty(id) || result.Any(m => m.Id == id))
                        continue;
                    // La position peut manquer (selon les pilotes) : l'écran reste utilisable, rangé dans l'ordre de Windows.
                    var known = w.GetMonitorRECT(id, out var r) == 0 && r.Right > r.Left;
                    result.Add(new WindowsMonitor(id, known ? r.Left : int.MaxValue, known ? r.Top : (int)i));
                }
            });
        }
        catch
        {
            // Interface indisponible : la page propose alors « tous les écrans » seulement.
        }
        return result.OrderBy(m => m.Left).ThenBy(m => m.Top).ToList();
    }

    /// <summary>Le fond « global » de Windows (celui de tous les écrans), pour quand les écrans ne sont pas identifiables.</summary>
    public static string? GetGlobalWallpaper()
    {
        var buffer = new char[520];
        return SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)buffer.Length, buffer, 0)
            ? new string(buffer).TrimEnd('\0') is { Length: > 0 } path ? path : null
            : null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, char[] buffer, uint winIni);

    /// <summary>Image affichée sur cet écran (chemin), ou null.</summary>
    public static string? GetWallpaper(string monitorId)
    {
        string? path = null;
        try
        {
            Use(w =>
            {
                if (w.GetWallpaper(monitorId, out var p) == 0 && !string.IsNullOrEmpty(p))
                    path = p;
            });
        }
        catch { }
        return path;
    }

    /// <summary>Met l'image sur un écran (ou tous si monitorId est null), en remplissant l'écran.</summary>
    public static void SetWallpaper(string? monitorId, string path)
    {
        Use(w =>
        {
            w.SetPosition(DesktopWallpaperPosition.Fill);
            Marshal.ThrowExceptionForHR(w.SetWallpaper(monitorId, path));
        });
    }

    private static void Use(Action<IDesktopWallpaper> action)
    {
        var w = (IDesktopWallpaper)new DesktopWallpaperClass();
        try
        {
            action(w);
        }
        finally
        {
            Marshal.ReleaseComObject(w);
        }
    }

    // ================= COM =================

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass;

    private enum DesktopWallpaperPosition { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect rect);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(DesktopWallpaperPosition position);
        [PreserveSig] int GetPosition(out DesktopWallpaperPosition position);
        [PreserveSig] int SetSlideshow(IntPtr items);
        [PreserveSig] int GetSlideshow(out IntPtr items);
        [PreserveSig] int SetSlideshowOptions(int options, uint slideshowTick);
        [PreserveSig] int GetSlideshowOptions(out int options, out uint slideshowTick);
        [PreserveSig] int AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, int direction);
        [PreserveSig] int GetStatus(out int state);
        [PreserveSig] int Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }
}
