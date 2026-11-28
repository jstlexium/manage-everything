using System.Diagnostics;
using AppBureau.Audio;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace AppBureau.ViewModels;

/// <summary>
/// Une application dans le mélangeur. Regroupe toutes ses sessions
/// (plusieurs processus, plusieurs sorties) sous un seul curseur.
/// </summary>
public sealed class AppChannel : VolumeChannel
{
    private IReadOnlyList<AudioSession> _sessions;
    private ImageSource? _icon;

    public AppChannel(string key, string name, string? exePath, IReadOnlyList<AudioSession> sessions)
    {
        Key = key;
        Name = name;
        _sessions = sessions;
        Sync();
        if (exePath is not null)
            _ = LoadIconAsync(exePath);
    }

    public string Key { get; }
    public string Name { get; }

    public ImageSource? Icon
    {
        get => _icon;
        private set
        {
            if (!SetProperty(ref _icon, value))
                return;
            OnPropertyChanged(nameof(HasIcon));
            OnPropertyChanged(nameof(HasNoIcon));
        }
    }

    public bool HasIcon => _icon is not null;
    public bool HasNoIcon => _icon is null;

    public string FallbackGlyph => Key == "system" ? "" : "";

    public void UpdateSessions(IReadOnlyList<AudioSession> sessions) => _sessions = sessions;

    // Lecture : la première session fait foi. Écriture : toutes les sessions suivent.
    protected override float ReadVolume() => _sessions[0].Volume;
    protected override bool ReadMute() => _sessions[0].IsMuted;
    protected override float ReadPeak() => _sessions.Max(s => s.Peak);

    protected override void WriteVolume(float value)
    {
        foreach (var session in _sessions)
            session.Volume = value;
    }

    protected override void WriteMute(bool value)
    {
        foreach (var session in _sessions)
            session.IsMuted = value;
    }

    /// <summary>Clé de regroupement : un exécutable = une ligne.</summary>
    public static string GroupKey(AudioSession session, string? exePath) =>
        session.IsSystemSounds ? "system"
        : exePath is not null ? exePath.ToLowerInvariant()
        : $"pid:{session.ProcessId}";

    public static string ResolveName(AudioSession session, string? exePath)
    {
        if (session.IsSystemSounds)
            return Loc.T("Sons système");

        // Un nom "@dll,-123" est une référence de ressource, pas un nom lisible.
        if (!string.IsNullOrWhiteSpace(session.DisplayName) && !session.DisplayName.StartsWith('@'))
            return session.DisplayName;

        if (exePath is not null)
        {
            try
            {
                var description = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description))
                    return description;
            }
            catch (FileNotFoundException) { }

            return Path.GetFileNameWithoutExtension(exePath);
        }

        return Loc.F("Processus {0}", session.ProcessId);
    }

    private async Task LoadIconAsync(string exePath)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(exePath);
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 64, ThumbnailOptions.UseCurrentScale);
            if (thumbnail is null)
                return;

            var image = new BitmapImage();
            await image.SetSourceAsync(thumbnail);
            Icon = image;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            // Exécutable protégé (ex. WindowsApps) : l'icône générique reste affichée.
        }
    }
}
