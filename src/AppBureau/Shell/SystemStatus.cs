using System.Runtime.InteropServices;
using AppBureau.Audio;
using AppBureau.Display;
using AppBureau.Network;
using AppBureau.ViewModels;
using AppBureau.Wallpaper;
using Microsoft.UI.Dispatching;

namespace AppBureau.Shell;

/// <summary>
/// État résumé du PC pour la coque de l'app (menu latéral, barre d'état) :
/// sortie audio et volume, connexion, écrans, Wallpaper Engine.
/// Relu toutes les 2 s sur le thread UI, seulement quand la fenêtre est visible.
/// </summary>
public sealed class SystemStatus : ObservableObject, IDisposable
{
    private readonly DispatcherQueueTimer _timer;
    private readonly AudioService _audio = new();
    private readonly DisplayService _display = new();
    private OutputEndpoint? _endpoint;
    private string? _endpointId;
    private int _tick;

    public SystemStatus()
    {
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => Refresh();
        Refresh();
    }

    // ---- Son ----
    private string _outputName = Loc.T("Aucune sortie");
    private string _volumeText = "–";
    private string _volumeGlyph = "";

    public string OutputName { get => _outputName; private set => SetProperty(ref _outputName, value); }
    public string VolumeText { get => _volumeText; private set => SetProperty(ref _volumeText, value); }
    public string VolumeGlyph { get => _volumeGlyph; private set => SetProperty(ref _volumeGlyph, value); }

    // ---- Réseau ----
    private string _networkText = Loc.T("Hors ligne");
    private string _networkBadge = Loc.T("Hors ligne");
    private string _networkGlyph = "";
    private bool _isOnline;

    public string NetworkText { get => _networkText; private set => SetProperty(ref _networkText, value); }
    public string NetworkBadge { get => _networkBadge; private set => SetProperty(ref _networkBadge, value); }
    public string NetworkGlyph { get => _networkGlyph; private set => SetProperty(ref _networkGlyph, value); }
    public bool IsOnline { get => _isOnline; private set => SetProperty(ref _isOnline, value); }

    // IP masquée par défaut (captures, partage d'écran) ; un clic la montre ou la cache.
    private string? _ip;
    private bool _isIpRevealed;

    public bool HasNetworkIp => _ip is not null;
    public string NetworkIpText => _isIpRevealed ? _ip ?? "" : "•••.•••.•.••";
    public string NetworkIpGlyph => _isIpRevealed ? "" : "";
    public string NetworkIpTip => _isIpRevealed ? Loc.T("Masquer l'adresse IP") : Loc.T("Afficher l'adresse IP");

    public void ToggleIp()
    {
        _isIpRevealed = !_isIpRevealed;
        NotifyIp();
    }

    private void NotifyIp()
    {
        OnPropertyChanged(nameof(HasNetworkIp));
        OnPropertyChanged(nameof(NetworkIpText));
        OnPropertyChanged(nameof(NetworkIpGlyph));
        OnPropertyChanged(nameof(NetworkIpTip));
    }

    // ---- Écrans ----
    private string _displayText = "";
    private string _displayBadge = "";

    public string DisplayText { get => _displayText; private set => SetProperty(ref _displayText, value); }
    public string DisplayBadge { get => _displayBadge; private set => SetProperty(ref _displayBadge, value); }

    // ---- Wallpaper Engine ----
    private string _wallpaperText = "";
    private string _wallpaperBadge = "";

    public string WallpaperText { get => _wallpaperText; private set => SetProperty(ref _wallpaperText, value); }
    public string WallpaperBadge { get => _wallpaperBadge; private set => SetProperty(ref _wallpaperBadge, value); }

    public void Start()
    {
        Refresh();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    /// <summary>Tout relire tout de suite (après un changement de langue, par exemple).</summary>
    public void RefreshNow()
    {
        _endpoint?.Dispose();
        _endpoint = null;
        _endpointId = "\0"; // force la relecture du nom de la sortie
        _tick = 0;
        Refresh();
    }

    private void Refresh()
    {
        RefreshAudio();
        // Le reste bouge rarement : une fois sur deux suffit.
        if (_tick++ % 2 == 0)
        {
            RefreshNetwork();
            RefreshDisplays();
            RefreshWallpaper();
        }
    }

    private void RefreshAudio()
    {
        try
        {
            var id = _audio.GetDefaultOutputId();
            if (id != _endpointId)
            {
                _endpoint?.Dispose();
                _endpoint = id is null ? null : _audio.OpenDefaultOutput();
                _endpointId = id;
                OutputName = id is null
                    ? Loc.T("Aucune sortie")
                    : _audio.GetOutputs().FirstOrDefault(o => o.Id == id)?.Name ?? Loc.T("Sortie audio");
            }

            if (_endpoint is null)
            {
                VolumeText = "–";
                VolumeGlyph = "";
                return;
            }

            var volume = (int)Math.Round(_endpoint.Volume * 100);
            var muted = _endpoint.IsMuted;
            VolumeText = muted ? Loc.T("Muet") : Loc.F("{0} %", volume);
            VolumeGlyph = muted || volume == 0 ? ""
                : volume < 34 ? ""
                : volume < 67 ? ""
                : "";
        }
        catch (COMException)
        {
            // Service audio occupé : on réessaie au prochain passage.
        }
        catch (InvalidComObjectException)
        {
            _endpoint = null;
            _endpointId = null;
        }
    }

    private void RefreshNetwork()
    {
        var c = WifiService.GetActiveConnection();
        IsOnline = c is not null;
        _ip = c?.Ipv4;
        NotifyIp();
        if (c is null)
        {
            NetworkText = Loc.T("Hors ligne");
            NetworkBadge = Loc.T("Hors ligne");
            NetworkGlyph = "";
            return;
        }

        var name = c.IsWifi ? (string.IsNullOrEmpty(c.Ssid) ? "Wi-Fi" : c.Ssid) : "Ethernet";
        NetworkGlyph = c.IsWifi ? "" : "";
        NetworkBadge = c.IsWifi ? "Wi-Fi" : "Ethernet";
        NetworkText = name;
    }

    private void RefreshDisplays()
    {
        try
        {
            var displays = _display.GetDisplays();
            var primary = displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();
            var mode = primary is null ? null : _display.GetCurrentMode(primary.GdiName);
            DisplayBadge = displays.Count.ToString();
            var count = displays.Count == 0 ? Loc.T("Aucun écran") : Loc.Plural(displays.Count, "{0} écran", "{0} écrans");
            DisplayText = mode is { } m ? $"{count} · {m.Width} × {m.Height} · {m.RefreshRate} Hz" : count;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
        }
    }

    private void RefreshWallpaper()
    {
        var exe = WallpaperEngineService.FindExecutable();
        if (exe is null)
        {
            WallpaperText = Loc.T("Wallpaper Engine absent");
            WallpaperBadge = "";
            return;
        }
        var running = WallpaperEngineService.IsRunning();
        WallpaperText = running ? Loc.T("Wallpaper Engine actif") : Loc.T("Wallpaper Engine arrêté");
        WallpaperBadge = running ? Loc.T("Actif") : Loc.T("Arrêté");
    }

    public void Dispose()
    {
        _timer.Stop();
        _endpoint?.Dispose();
        _audio.Dispose();
    }
}
