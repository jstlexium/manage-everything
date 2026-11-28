using System.Collections.ObjectModel;
using System.Globalization;
using AppBureau.Network;

namespace AppBureau.ViewModels;

/// <summary>État de la page Réseau : connexion actuelle, speedtest Ookla et réseaux Wi-Fi.</summary>
public sealed class NetworkViewModel : ObservableObject, IDisposable
{
    private static readonly SpeedtestServer AutoServer = new(0, Loc.T("Automatique"), "", "");

    // Le dernier résultat survit au changement de page.
    private static SpeedtestResult? s_lastResult;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
    private CancellationTokenSource? _testCts;
    private string? _exe = SpeedtestService.FindExecutable();

    public NetworkViewModel()
    {
        Servers.Add(AutoServer);
        _selectedServer = AutoServer;
        if (s_lastResult is { } last)
            ShowResult(last);

        RefreshConnection();
        _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) =>
        {
            RefreshConnection();
            TickWifi();
        };
        _timer.Start();
    }

    /// <summary>Fourni par la page : présente la licence Ookla et renvoie true si l'utilisateur l'accepte.</summary>
    public Func<Task<bool>>? ConfirmLicense { get; set; }

    public void Start()
    {
        if (_exe is not null && SpeedtestService.IsLicenseAccepted())
            _ = LoadServersAsync();
        LoadWifi();
    }

    // ================= Connexion actuelle =================

    private string _connectionTitle = Loc.T("Hors ligne");
    private string _connectionDetails = Loc.T("Aucune carte réseau n'a d'accès à Internet.");
    private string _connectionGlyph = "";

    public string ConnectionTitle { get => _connectionTitle; private set => SetProperty(ref _connectionTitle, value); }
    public string ConnectionDetails { get => _connectionDetails; private set => SetProperty(ref _connectionDetails, value); }
    public string ConnectionGlyph { get => _connectionGlyph; private set => SetProperty(ref _connectionGlyph, value); }

    private void RefreshConnection()
    {
        var c = WifiService.GetActiveConnection();
        if (c is null)
        {
            ConnectionTitle = Loc.T("Hors ligne");
            ConnectionDetails = Loc.T("Aucune carte réseau n'a d'accès à Internet.");
            SetAddresses(null, null);
            ConnectionGlyph = "";
            return;
        }

        ConnectionGlyph = c.IsWifi ? "" : "";
        ConnectionTitle = c.IsWifi
            ? (string.IsNullOrEmpty(c.Ssid) ? "Wi-Fi" : c.Ssid)
            : "Ethernet";

        ConnectionDetails = c.LinkSpeedBps > 0
            ? $"{c.AdapterName} · {Loc.F("Liaison {0}", FormatLink(c.LinkSpeedBps))}"
            : c.AdapterName;
        SetAddresses(c.Ipv4, c.Gateway);
    }

    // IP et passerelle masquées par défaut (captures, partage d'écran) ; un clic les montre ou les cache.
    private string? _ip, _gateway;
    private bool _areAddressesRevealed;
    private const string Mask = "•••.•••.•.••";

    public bool HasAddresses => _ip is not null || _gateway is not null;
    public string AddressesText
    {
        get
        {
            var parts = new List<string>();
            if (_ip is not null)
                parts.Add($"IP {(_areAddressesRevealed ? _ip : Mask)}");
            if (_gateway is not null)
                parts.Add(Loc.F("Passerelle {0}", _areAddressesRevealed ? _gateway : Mask));
            return string.Join(" · ", parts);
        }
    }
    public string AddressesGlyph => _areAddressesRevealed ? "" : "";
    public string AddressesTip => _areAddressesRevealed ? Loc.T("Masquer les adresses") : Loc.T("Afficher les adresses");

    public void ToggleAddresses()
    {
        _areAddressesRevealed = !_areAddressesRevealed;
        NotifyAddresses();
    }

    private void SetAddresses(string? ip, string? gateway)
    {
        if (ip == _ip && gateway == _gateway)
            return;
        _ip = ip;
        _gateway = gateway;
        NotifyAddresses();
    }

    private void NotifyAddresses()
    {
        OnPropertyChanged(nameof(HasAddresses));
        OnPropertyChanged(nameof(AddressesText));
        OnPropertyChanged(nameof(AddressesGlyph));
        OnPropertyChanged(nameof(AddressesTip));
    }

    private static string FormatLink(long bps) => bps >= 1_000_000_000
        ? $"{(bps / 1e9).ToString("0.#", French)} Gbit/s"
        : $"{bps / 1e6:0} Mbit/s";

    // ================= Speedtest =================

    private bool _isInstalling;
    private bool _isRunning;
    private string _status = Loc.T("Mesure le ping, le débit descendant et montant avec les serveurs Speedtest by Ookla.");
    private string _liveValue = "–";
    private string _liveUnit = "Mbit/s";
    private string _liveLabel = Loc.T("Prêt");
    private double _progress;
    private string _ping = "–", _jitter = "", _download = "–", _upload = "–";
    private SpeedtestPhase _phase = SpeedtestPhase.Done;
    private string _resultInfo = "";
    private string? _resultUrl;
    private SpeedtestServer? _selectedServer;

    public ObservableCollection<SpeedtestServer> Servers { get; } = [];

    public SpeedtestServer? SelectedServer
    {
        get => _selectedServer;
        set { if (value is not null) SetProperty(ref _selectedServer, value); }
    }

    public bool IsCliMissing => _exe is null;
    public bool IsCliReady => _exe is not null;

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (SetProperty(ref _isInstalling, value))
                OnPropertyChanged(nameof(CanInstall));
        }
    }
    public bool CanInstall => !_isInstalling;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(RunButtonText));
                OnPropertyChanged(nameof(RunButtonGlyph));
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }
    public bool IsIdle => !_isRunning;
    public string RunButtonText => _isRunning ? Loc.T("Arrêter") : Loc.T("Lancer le test");
    public string RunButtonGlyph => _isRunning ? "" : "";

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string LiveValue { get => _liveValue; private set => SetProperty(ref _liveValue, value); }
    public string LiveUnit { get => _liveUnit; private set => SetProperty(ref _liveUnit, value); }
    public string LiveLabel { get => _liveLabel; private set => SetProperty(ref _liveLabel, value); }
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public string Ping { get => _ping; private set => SetProperty(ref _ping, value); }
    public string Jitter { get => _jitter; private set => SetProperty(ref _jitter, value); }
    public string Download { get => _download; private set => SetProperty(ref _download, value); }
    public string Upload { get => _upload; private set => SetProperty(ref _upload, value); }

    // Tuile de la phase en cours : opacité pleine ; les autres un peu effacées pendant le test.
    public double PingOpacity => TileOpacity(SpeedtestPhase.Ping);
    public double DownloadOpacity => TileOpacity(SpeedtestPhase.Download);
    public double UploadOpacity => TileOpacity(SpeedtestPhase.Upload);
    private double TileOpacity(SpeedtestPhase tile) => !_isRunning || _phase == tile || _phase == SpeedtestPhase.Connecting ? 1 : 0.45;

    public string ResultInfo
    {
        get => _resultInfo;
        private set
        {
            if (SetProperty(ref _resultInfo, value))
                OnPropertyChanged(nameof(HasResultInfo));
        }
    }
    public bool HasResultInfo => _resultInfo.Length > 0;

    public Uri? ResultUri => _resultUrl is null ? null : new Uri(_resultUrl);
    public bool HasResultUrl => _resultUrl is not null && !_isRunning;

    public async void InstallCli()
    {
        IsInstalling = true;
        Status = Loc.T("Installation de Speedtest by Ookla avec winget…");
        var error = await SpeedtestService.InstallAsync();
        IsInstalling = false;

        _exe = SpeedtestService.FindExecutable();
        OnPropertyChanged(nameof(IsCliMissing));
        OnPropertyChanged(nameof(IsCliReady));
        Status = error ?? Loc.T("Speedtest by Ookla est installé. Lance le test.");
    }

    public async void RunOrStop()
    {
        if (_isRunning)
        {
            _testCts?.Cancel();
            return;
        }
        if (_exe is null)
            return;

        if (!SpeedtestService.IsLicenseAccepted())
        {
            if (ConfirmLicense is null || !await ConfirmLicense())
            {
                Status = Loc.T("Le test Ookla demande d'accepter sa licence.");
                return;
            }
            _ = LoadServersAsync();
        }

        _testCts = new CancellationTokenSource();
        IsRunning = true;
        SetResultUrl(null);
        ResultInfo = "";
        Ping = Download = Upload = "–";
        Jitter = "";
        Progress = 0;
        SetPhase(SpeedtestPhase.Connecting);
        LiveValue = "–";
        LiveLabel = Loc.T("Connexion au serveur…");
        Status = Loc.T("Test en cours. Évite les gros téléchargements pendant la mesure.");

        var progress = new Progress<SpeedtestProgress>(OnProgress);
        try
        {
            var serverId = _selectedServer is { Id: > 0 } s ? s.Id : (int?)null;
            var result = await SpeedtestService.RunTestAsync(_exe, serverId, progress, _testCts.Token);
            s_lastResult = result;
            ShowResult(result);
            Status = Loc.T("Test terminé.");
        }
        catch (OperationCanceledException)
        {
            LiveValue = "–";
            LiveLabel = Loc.T("Test arrêté");
            Status = Loc.T("Test arrêté.");
            Progress = 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LiveValue = "–";
            LiveLabel = Loc.T("Échec");
            Status = ex.Message;
            Progress = 0;
        }
        finally
        {
            IsRunning = false;
            SetPhase(SpeedtestPhase.Done);
            OnPropertyChanged(nameof(HasResultUrl));
            _testCts?.Dispose();
            _testCts = null;
        }
    }

    private void OnProgress(SpeedtestProgress p)
    {
        if (!_isRunning)
            return;
        SetPhase(p.Phase);

        switch (p.Phase)
        {
            case SpeedtestPhase.Ping:
                Ping = Format(p.Value, "0");
                Jitter = Loc.F("gigue {0} ms", Format(p.Jitter, "0.0"));
                LiveValue = Ping;
                LiveUnit = "ms";
                LiveLabel = "Ping";
                Progress = 10 * p.PhaseProgress;
                break;
            case SpeedtestPhase.Download:
                Download = Format(p.Value, "0.0");
                LiveValue = Download;
                LiveUnit = "Mbit/s";
                LiveLabel = Loc.T("Débit descendant");
                Progress = 10 + 45 * p.PhaseProgress;
                break;
            case SpeedtestPhase.Upload:
                Upload = Format(p.Value, "0.0");
                LiveValue = Upload;
                LiveUnit = "Mbit/s";
                LiveLabel = Loc.T("Débit montant");
                Progress = 55 + 45 * p.PhaseProgress;
                break;
        }
    }

    private void ShowResult(SpeedtestResult r)
    {
        Ping = Format(r.PingMs, "0");
        Jitter = Loc.F("gigue {0} ms", Format(r.JitterMs, "0.0"));
        Download = Format(r.DownloadMbps, "0.0");
        Upload = Format(r.UploadMbps, "0.0");
        LiveValue = Download;
        LiveUnit = "Mbit/s";
        LiveLabel = Loc.T("Débit descendant");
        Progress = 100;
        ResultInfo = Loc.F("{0} · serveur {1}", r.Isp, r.ServerLabel);
        SetResultUrl(r.ResultUrl);
    }

    private void SetPhase(SpeedtestPhase phase)
    {
        _phase = phase;
        OnPropertyChanged(nameof(PingOpacity));
        OnPropertyChanged(nameof(DownloadOpacity));
        OnPropertyChanged(nameof(UploadOpacity));
    }

    private void SetResultUrl(string? url)
    {
        _resultUrl = string.IsNullOrEmpty(url) ? null : url;
        OnPropertyChanged(nameof(ResultUri));
        OnPropertyChanged(nameof(HasResultUrl));
    }

    private async Task LoadServersAsync()
    {
        if (_exe is null || Servers.Count > 1)
            return;
        try
        {
            foreach (var server in await SpeedtestService.GetServersAsync(_exe, CancellationToken.None))
                Servers.Add(server);
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    // Interface en français : virgule décimale quelle que soit la langue de Windows.
    private static CultureInfo French => Loc.Culture;

    private static string Format(double value, string format) => value.ToString(format, French);

    // ================= Wi-Fi =================
    // Deux onglets : « Enregistrés » (réseaux connus, sans localisation) et « À proximité »
    // (recherche de réseaux : Windows exige la localisation pour ça).

    private IReadOnlyList<WifiAdapterInfo> _adapters = [];
    private WifiAdapterInfo? _selectedAdapter;
    private Windows.Devices.WiFi.WiFiAdapter? _scanner;
    private bool _isScanning;
    private bool _locationBlocked = !WifiService.IsLocationAllowed();
    private bool _showNearby;
    private string _wifiMessage = "";

    public ObservableCollection<SavedNetworkItem> SavedNetworks { get; } = [];
    public ObservableCollection<WifiNetworkItem> Networks { get; } = [];

    public IReadOnlyList<WifiAdapterInfo> Adapters { get => _adapters; private set => SetProperty(ref _adapters, value); }
    public bool HasSeveralAdapters => _adapters.Count > 1;

    public WifiAdapterInfo? SelectedAdapter
    {
        get => _selectedAdapter;
        set
        {
            if (value is null || !SetProperty(ref _selectedAdapter, value))
                return;
            _scanner = null;
            SavedNetworks.Clear();
            Networks.Clear();
            LoadSaved();
            if (_showNearby)
                _ = ScanAsync();
        }
    }

    /// <summary>Onglet « À proximité » ouvert (sinon « Enregistrés »).</summary>
    public bool ShowNearby
    {
        get => _showNearby;
        set
        {
            if (!SetProperty(ref _showNearby, value))
                return;
            OnPropertyChanged(nameof(ShowSaved));
            NotifyNearbyState();
            UpdateWifiMessage();
            if (value)
                _ = ScanAsync();
            else
                LoadSaved();
        }
    }
    public bool ShowSaved => !_showNearby;
    public bool ShowNearbyList => _showNearby && !_locationBlocked;
    public bool ShowLocationExplainer => _showNearby && _locationBlocked;

    private bool LocationBlocked
    {
        get => _locationBlocked;
        set
        {
            if (_locationBlocked == value)
                return;
            _locationBlocked = value;
            _scanner = null;
            NotifyNearbyState();
            UpdateWifiMessage();
        }
    }

    private void NotifyNearbyState()
    {
        OnPropertyChanged(nameof(ShowNearbyList));
        OnPropertyChanged(nameof(ShowLocationExplainer));
        OnPropertyChanged(nameof(CanRefresh));
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
                OnPropertyChanged(nameof(CanRefresh));
        }
    }
    public bool CanRefresh => !_isScanning && _selectedAdapter is not null && !ShowLocationExplainer;

    public string WifiMessage
    {
        get => _wifiMessage;
        private set
        {
            if (SetProperty(ref _wifiMessage, value))
                OnPropertyChanged(nameof(HasWifiMessage));
        }
    }
    public bool HasWifiMessage => _wifiMessage.Length > 0;

    private void UpdateWifiMessage() => WifiMessage =
        _adapters.Count == 0 ? Loc.T("Aucune carte Wi-Fi sur ce PC.")
        : !_showNearby && SavedNetworks.Count == 0 ? Loc.T("Aucun réseau enregistré sur cette carte. Va dans « À proximité » pour en ajouter un.")
        : ShowNearbyList && !_isScanning && Networks.Count == 0 ? Loc.T("Aucun réseau Wi-Fi à portée.")
        : "";

    private void LoadWifi()
    {
        Adapters = WifiService.GetAdapters();
        OnPropertyChanged(nameof(HasSeveralAdapters));

        // Par défaut : la carte connectée, sinon celle qui a des réseaux enregistrés.
        _selectedAdapter = _adapters.FirstOrDefault(a => a.IsConnected)
            ?? _adapters.FirstOrDefault(a => WlanNative.GetProfiles(a.Id).Count > 0)
            ?? _adapters.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedAdapter));
        OnPropertyChanged(nameof(CanRefresh));
        LoadSaved();
    }

    public void RefreshWifi()
    {
        RefreshConnection();
        if (_showNearby)
            _ = ScanAsync();
        else
            LoadSaved();
    }

    /// <summary>Appelé par l'horloge : suit la localisation et le réseau connecté.</summary>
    private void TickWifi()
    {
        var blocked = !WifiService.IsLocationAllowed();
        if (blocked != _locationBlocked)
        {
            LocationBlocked = blocked;
            if (!blocked && _showNearby)
                _ = ScanAsync(); // la localisation vient d'être activée : on affiche les réseaux tout de suite
        }
        UpdateConnectedFlags();
    }

    private void UpdateConnectedFlags()
    {
        if (_selectedAdapter is not { } adapter)
            return;
        var connected = WifiService.GetConnectedProfileName(adapter.Id);
        foreach (var item in SavedNetworks)
            item.IsConnected = item.Name == connected;
        foreach (var item in Networks)
            item.IsConnected = item.Ssid == connected;
    }

    private void LoadSaved()
    {
        if (_selectedAdapter is not { } adapter)
        {
            UpdateWifiMessage();
            return;
        }

        var connected = WifiService.GetConnectedProfileName(adapter.Id);
        var names = WlanNative.GetProfiles(adapter.Id)
            .OrderByDescending(n => n == connected) // le réseau connecté en tête, puis l'ordre de Windows
            .ToList();

        // Mise à jour en place : une connexion en cours garde son état.
        for (var i = SavedNetworks.Count - 1; i >= 0; i--)
            if (!names.Contains(SavedNetworks[i].Name))
                SavedNetworks.RemoveAt(i);

        for (var i = 0; i < names.Count; i++)
        {
            var item = SavedNetworks.FirstOrDefault(n => n.Name == names[i]);
            if (item is null)
            {
                SavedNetworks.Insert(Math.Min(i, SavedNetworks.Count), new SavedNetworkItem(names[i], names[i] == connected, this));
                continue;
            }
            item.IsConnected = names[i] == connected;
            var index = SavedNetworks.IndexOf(item);
            if (index != i)
                SavedNetworks.Move(index, i);
        }
        UpdateWifiMessage();
    }

    internal async Task ConnectSavedAsync(SavedNetworkItem item)
    {
        if (_selectedAdapter is not { } adapter || item.IsBusy)
            return;

        item.IsBusy = true;
        item.Message = Loc.T("Connexion…");
        var error = WlanNative.Connect(adapter.Id, item.Name);
        if (error is null)
        {
            // Windows traite la demande en arrière-plan : on attend qu'il annonce la connexion (15 s max).
            for (var i = 0; i < 30 && WifiService.GetConnectedProfileName(adapter.Id) != item.Name; i++)
                await Task.Delay(500);
            if (WifiService.GetConnectedProfileName(adapter.Id) != item.Name)
                error = Loc.T("Pas de réponse du réseau (hors de portée ?).");
        }
        item.Message = error ?? "";
        item.IsBusy = false;
        RefreshConnection();
        LoadSaved();
    }

    private async Task ScanAsync()
    {
        if (_selectedAdapter is not { } adapter || _isScanning || _locationBlocked)
            return;

        IsScanning = true;
        try
        {
            _scanner ??= await WifiService.GetScannerAsync(adapter.Id);
            if (_scanner is null)
            {
                LocationBlocked = true;
                return;
            }

            var found = await WifiService.ScanAsync(_scanner);
            if (!ReferenceEquals(adapter, _selectedAdapter))
                return; // carte changée pendant la recherche
            var connected = WifiService.GetConnectedProfileName(adapter.Id);

            // Mise à jour en place : la ligne ouverte (mot de passe en cours de saisie) reste ouverte.
            var bySsid = found.ToDictionary(n => n.Ssid);
            for (var i = Networks.Count - 1; i >= 0; i--)
                if (!bySsid.ContainsKey(Networks[i].Ssid))
                    Networks.RemoveAt(i);

            for (var i = 0; i < found.Count; i++)
            {
                var info = found[i];
                var item = Networks.FirstOrDefault(n => n.Ssid == info.Ssid);
                if (item is null)
                {
                    Networks.Insert(Math.Min(i, Networks.Count), new WifiNetworkItem(info, info.Ssid == connected, this));
                    continue;
                }
                item.Update(info);
                item.IsConnected = info.Ssid == connected;
            }

            if (Networks.FirstOrDefault(n => n.IsConnected) is { } current && Networks.IndexOf(current) > 0)
                Networks.Move(Networks.IndexOf(current), 0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            LocationBlocked = true;
        }
        finally
        {
            IsScanning = false;
            UpdateWifiMessage();
        }
    }

    internal async Task ConnectAsync(WifiNetworkItem item)
    {
        if (_scanner is null || item.IsBusy)
            return;

        item.IsBusy = true;
        item.Message = Loc.T("Connexion…");
        try
        {
            var error = await WifiService.ConnectAsync(_scanner, item.Info.Network, item.Password);
            if (error is null)
            {
                item.Password = "";
                item.Message = "";
                item.IsExpanded = false;
                RefreshConnection();
                await ScanAsync();
            }
            else
            {
                item.Message = error;
                item.IsExpanded = true; // montre le champ mot de passe si c'est ce qui manque
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            item.Message = Loc.T("Windows a refusé la connexion.");
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    internal async void Disconnect()
    {
        if (_selectedAdapter is not { } adapter)
            return;
        WlanNative.Disconnect(adapter.Id);
        await Task.Delay(800);
        RefreshConnection();
        UpdateConnectedFlags();
    }

    public void Dispose()
    {
        _timer.Stop();
        _testCts?.Cancel();
    }
}
