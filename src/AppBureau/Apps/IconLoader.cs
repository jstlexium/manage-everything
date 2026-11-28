using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace AppBureau.Apps;

/// <summary>Icône d'un fichier (exe, raccourci, logo de paquet), gardée en cache pour la session.</summary>
public static class IconLoader
{
    // Windows répond E_PENDING (« pas encore prêt ») quand on lui demande beaucoup de vignettes
    // d'un coup la première fois : on en charge 4 à la fois et on réessaie.
    private const int EPending = unchecked((int)0x8000000A);
    private static readonly SemaphoreSlim Gate = new(4);
    private static readonly Dictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>À appeler sur le thread de l'interface.</summary>
    public static async Task<ImageSource?> LoadAsync(string path)
    {
        if (!Cache.TryGetValue(path, out var task))
            Cache[path] = task = LoadCoreAsync(path);
        var image = await task;
        // Un échec n'est pas gardé : la prochaine ligne qui demande ce fichier retentera.
        if (image is null && Cache.TryGetValue(path, out var cached) && cached == task)
            Cache.Remove(path);
        return image;
    }

    private static async Task<ImageSource?> LoadCoreAsync(string path)
    {
        await Gate.WaitAsync();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await LoadOnceAsync(path);
                }
                catch (Exception ex) when (ex.HResult == EPending && attempt < 4)
                {
                    await Task.Delay(250 * (attempt + 1));
                }
            }
        }
        catch (Exception)
        {
            // Fichier protégé ou disparu : l'icône générique reste affichée.
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<ImageSource?> LoadOnceAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var image = new BitmapImage();
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var stream = await file.OpenReadAsync();
            await image.SetSourceAsync(stream);
            return image;
        }

        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 64, ThumbnailOptions.UseCurrentScale);
        if (thumbnail is null)
            return null;
        await image.SetSourceAsync(thumbnail);
        return image;
    }
}
