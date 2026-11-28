using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace AppBureau.Network;

/// <summary>Une carte Wi-Fi. La liste vient de Native Wifi : elle ne demande pas la localisation.</summary>
public sealed record WifiAdapterInfo(Guid Id, string Name, bool IsConnected);

/// <summary>Un réseau visible (le point d'accès le plus fort quand un même nom en a plusieurs).</summary>
public sealed record WifiNetworkInfo(WiFiAvailableNetwork Network, string Ssid, int Bars, int Rssi, bool IsSecured, string Band);

/// <summary>La connexion qui porte Internet en ce moment (Wi-Fi ou Ethernet).</summary>
public sealed record ConnectionInfo(string AdapterName, bool IsWifi, string? Ssid, long LinkSpeedBps, string? Ipv4, string? Gateway);

/// <summary>
/// Wi-Fi via l'API Windows.Devices.WiFi. Depuis Windows 11, lister les réseaux (et lire le nom du réseau
/// connecté) exige que la localisation soit activée pour les applications de bureau.
/// </summary>
public sealed class WifiService
{
    private const string LocationKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";

    /// <summary>Faux quand la localisation Windows (ou son accès par les applis de bureau) est coupée.</summary>
    public static bool IsLocationAllowed()
    {
        static bool Denied(RegistryKey root, string path)
        {
            using var key = root.OpenSubKey(path);
            return string.Equals(key?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase);
        }

        return !Denied(Registry.LocalMachine, LocationKey)
            && !Denied(Registry.CurrentUser, LocationKey)
            && !Denied(Registry.CurrentUser, LocationKey + @"\NonPackaged");
    }

    public static IReadOnlyList<WifiAdapterInfo> GetAdapters() =>
        WlanNative.GetInterfaces().Select(i => new WifiAdapterInfo(i.Id, i.Name, i.IsConnected)).ToList();

    /// <summary>La carte vue par l'API de recherche de réseaux (null si Windows la refuse : localisation coupée).</summary>
    public static async Task<WiFiAdapter?> GetScannerAsync(Guid id)
    {
        if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed)
            return null;
        var adapters = await WiFiAdapter.FindAllAdaptersAsync();
        return adapters.FirstOrDefault(a => a.NetworkAdapter.NetworkAdapterId == id);
    }

    /// <summary>
    /// Nom du réseau connecté sur cette carte, lu dans les profils de connexion de Windows
    /// (pas besoin de la localisation, contrairement au SSID).
    /// </summary>
    public static string? GetConnectedProfileName(Guid id) =>
        NetworkInformation.GetConnectionProfiles()
            .FirstOrDefault(p => p.NetworkAdapter?.NetworkAdapterId == id
                && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
            ?.ProfileName;

    public static async Task<IReadOnlyList<WifiNetworkInfo>> ScanAsync(WiFiAdapter adapter)
    {
        await adapter.ScanAsync();
        return adapter.NetworkReport.AvailableNetworks
            .Where(n => !string.IsNullOrEmpty(n.Ssid)) // réseaux masqués : pas de nom à afficher
            .GroupBy(n => n.Ssid)
            .Select(g => g.MaxBy(n => n.NetworkRssiInDecibelMilliwatts)!)
            .OrderByDescending(n => n.NetworkRssiInDecibelMilliwatts)
            .Select(n => new WifiNetworkInfo(n, n.Ssid, n.SignalBars, (int)n.NetworkRssiInDecibelMilliwatts,
                n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None),
                Band(n.ChannelCenterFrequencyInKilohertz)))
            .ToList();
    }

    /// <summary>
    /// Connexion. Sans mot de passe, Windows utilise le profil enregistré s'il existe.
    /// Renvoie null si c'est bon, sinon un message.
    /// </summary>
    public static async Task<string?> ConnectAsync(WiFiAdapter adapter, WiFiAvailableNetwork network, string? password)
    {
        var result = string.IsNullOrEmpty(password)
            ? await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic)
            : await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });

        return result.ConnectionStatus switch
        {
            WiFiConnectionStatus.Success => null,
            WiFiConnectionStatus.InvalidCredential => Loc.T("Mot de passe incorrect ou manquant."),
            WiFiConnectionStatus.NetworkNotAvailable => Loc.T("Ce réseau n'est plus à portée."),
            WiFiConnectionStatus.Timeout => Loc.T("Le réseau n'a pas répondu à temps."),
            WiFiConnectionStatus.UnsupportedAuthenticationProtocol => Loc.T("Type de sécurité non pris en charge (réseau d'entreprise ?)."),
            WiFiConnectionStatus.AccessRevoked => Loc.T("Accès refusé par Windows (localisation coupée ?)."),
            _ => Loc.T("La connexion a échoué."),
        };
    }

    /// <summary>La carte réseau qui porte Internet : celle qui a une passerelle, Wi-Fi ou Ethernet.</summary>
    public static ConnectionInfo? GetActiveConnection()
    {
        var active = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Nic: n, Props: n.GetIPProperties()))
            .Where(x => x.Props.GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)
                && !g.Address.Equals(System.Net.IPAddress.IPv6Any)))
            .OrderBy(x => x.Props.GetIPv4Properties()?.Index ?? int.MaxValue)
            .FirstOrDefault();

        if (active.Nic is null)
            return null;

        var ipv4 = active.Props.UnicastAddresses
            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        var gateway = active.Props.GatewayAddresses
            .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();

        // Nom du réseau : le profil Windows de la connexion Internet (le nom du Wi-Fi, en général).
        string? ssid = null;
        var isWifi = active.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is not null)
            {
                ssid = profile.IsWlanConnectionProfile ? profile.WlanConnectionProfileDetails.GetConnectedSsid() : null;
                if (string.IsNullOrEmpty(ssid))
                    ssid = profile.ProfileName;
            }
        }
        catch (UnauthorizedAccessException) { }

        return new ConnectionInfo(active.Nic.Description, isWifi, ssid, active.Nic.Speed, ipv4, gateway);
    }

    private static string Band(int kHz) => kHz switch
    {
        < 3_000_000 => "2,4 GHz",
        < 5_925_000 => "5 GHz",
        _ => "6 GHz",
    };
}
