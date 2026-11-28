using System.Runtime.InteropServices;

namespace AppBureau.Network;

public sealed record WlanInterface(Guid Id, string Name, bool IsConnected);

/// <summary>
/// API Native Wifi (wlanapi.dll) pour les réseaux déjà enregistrés sur le PC.
/// Contrairement à la recherche de réseaux à proximité, lire les profils enregistrés et s'y connecter
/// ne demande pas la localisation : rien ici ne révèle ce qui entoure le PC.
/// </summary>
public static class WlanNative
{
    private const int InterfaceInfoSize = 16 + 512 + 4; // GUID + WCHAR[256] + état
    private const int ProfileInfoSize = 512 + 4;        // WCHAR[256] + flags
    private const int StateConnected = 1;

    public static IReadOnlyList<WlanInterface> GetInterfaces()
    {
        using var client = WlanClient.Open();
        if (client is null || WlanEnumInterfaces(client.Handle, IntPtr.Zero, out var list) != 0)
            return [];
        try
        {
            var count = Marshal.ReadInt32(list);
            var result = new List<WlanInterface>(count);
            for (var i = 0; i < count; i++)
            {
                var item = list + 8 + i * InterfaceInfoSize;
                var id = Marshal.PtrToStructure<Guid>(item);
                var name = Marshal.PtrToStringUni(item + 16) ?? Loc.T("Carte Wi-Fi");
                var state = Marshal.ReadInt32(item + 16 + 512);
                result.Add(new WlanInterface(id, name, state == StateConnected));
            }
            return result;
        }
        finally
        {
            WlanFreeMemory(list);
        }
    }

    /// <summary>Noms des réseaux enregistrés sur cette carte, dans l'ordre de préférence de Windows.</summary>
    public static IReadOnlyList<string> GetProfiles(Guid interfaceId)
    {
        using var client = WlanClient.Open();
        if (client is null || WlanGetProfileList(client.Handle, ref interfaceId, IntPtr.Zero, out var list) != 0)
            return [];
        try
        {
            var count = Marshal.ReadInt32(list);
            var result = new List<string>(count);
            for (var i = 0; i < count; i++)
                if (Marshal.PtrToStringUni(list + 8 + i * ProfileInfoSize) is { Length: > 0 } name)
                    result.Add(name);
            return result;
        }
        finally
        {
            WlanFreeMemory(list);
        }
    }

    /// <summary>Demande la connexion à un réseau enregistré. Renvoie null si Windows l'accepte, sinon un message.</summary>
    public static string? Connect(Guid interfaceId, string profile)
    {
        using var client = WlanClient.Open();
        if (client is null)
            return Loc.T("Le service Wi-Fi de Windows ne répond pas.");

        var parameters = new ConnectionParameters
        {
            Mode = 0,       // wlan_connection_mode_profile
            Profile = profile,
            BssType = 3,    // dot11_BSS_type_any
        };
        return WlanConnect(client.Handle, ref interfaceId, ref parameters, IntPtr.Zero) switch
        {
            0 => null,
            5 => Loc.T("Windows a refusé la connexion."),
            1168 => Loc.T("Ce réseau n'est plus enregistré."),
            var code => Loc.F("La connexion a échoué (code {0}).", code),
        };
    }

    public static void Disconnect(Guid interfaceId)
    {
        using var client = WlanClient.Open();
        if (client is not null)
            WlanDisconnect(client.Handle, ref interfaceId, IntPtr.Zero);
    }

    private sealed class WlanClient : IDisposable
    {
        private WlanClient(IntPtr handle) => Handle = handle;
        public IntPtr Handle { get; }

        public static WlanClient? Open() =>
            WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) == 0 ? new WlanClient(handle) : null;

        public void Dispose() => WlanCloseHandle(Handle, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ConnectionParameters
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid;
        public IntPtr DesiredBssids;
        public int BssType;
        public uint Flags;
    }

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetProfileList(IntPtr handle, ref Guid interfaceId, IntPtr reserved, out IntPtr profileList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanConnect(IntPtr handle, ref Guid interfaceId, ref ConnectionParameters parameters, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanDisconnect(IntPtr handle, ref Guid interfaceId, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);
}
