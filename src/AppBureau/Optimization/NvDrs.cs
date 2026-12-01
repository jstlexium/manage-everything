using System.Runtime.InteropServices;

namespace AppBureau.Optimization;

/// <summary>
/// Réglages globaux du pilote NVIDIA (profil de base du panneau « Gérer les paramètres 3D »),
/// via les fonctions DRS de nvapi64.dll. Absent sans carte NVIDIA.
/// </summary>
public static class NvDrs
{
    public const uint PreferredPState = 0x1057EB71; // Gestion de l'alimentation : 1 = performances maximales
    public const uint PrerenderLimit = 0x007BA09E;  // Images pré-rendues max : 1 = faible latence

    private const int SettingNotFound = -160;
    private const int SettingSize = 0x3020;            // NVDRS_SETTING_V1
    private const int IdOffset = 4 + 4096;             // version + settingName
    private const int LocationOffset = IdOffset + 8;   // settingId, settingType
    private const int CurrentValueOffset = 4120 + 4100; // 5 champs, union « predefined » (4100 o), puis « current »

    private delegate int InitFn();
    private delegate int SessionFn(nint session);
    private delegate int CreateSessionFn(out nint session);
    private delegate int BaseProfileFn(nint session, out nint profile);
    private delegate int GetSettingFn(nint session, nint profile, uint id, [In, Out] byte[] setting);
    private delegate int SetSettingFn(nint session, nint profile, [In] byte[] setting);
    private delegate int DeleteSettingFn(nint session, nint profile, uint id);

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint QueryInterface(uint id);

    public static bool IsAvailable { get; } = NativeLibrary.TryLoad("nvapi64.dll", out _) && Fn<InitFn>(0x0150E828)() == 0;

    private static T Fn<T>(uint id) where T : Delegate =>
        QueryInterface(id) is var p and not 0
            ? Marshal.GetDelegateForFunctionPointer<T>(p)
            : throw new InvalidOperationException($"NVAPI 0x{id:X8} absente");

    /// <summary>Valeur posée sur le profil de base, ou null si le pilote garde sa valeur par défaut.</summary>
    public static uint? Get(uint settingId) => WithBaseProfile(false, (session, profile) =>
    {
        var buffer = NewSetting();
        var status = Fn<GetSettingFn>(0x73BF8338)(session, profile, settingId, buffer);
        if (status == SettingNotFound)
            return null;
        Check(status);
        // Valeur héritée d'ailleurs (location ≠ profil courant) = rien de posé ici.
        return BitConverter.ToUInt32(buffer, LocationOffset) == 0 ? BitConverter.ToUInt32(buffer, CurrentValueOffset) : null;
    });

    /// <summary>Pose la valeur (null = retour à la valeur par défaut du pilote).</summary>
    public static void Set(uint settingId, uint? value) => WithBaseProfile(true, (session, profile) =>
    {
        if (value is null)
        {
            var status = Fn<DeleteSettingFn>(0xE4A26362)(session, profile, settingId);
            if (status != SettingNotFound)
                Check(status);
            return null;
        }
        var buffer = NewSetting();
        BitConverter.GetBytes(settingId).CopyTo(buffer, IdOffset);
        BitConverter.GetBytes(value.Value).CopyTo(buffer, CurrentValueOffset); // settingType 0 = DWORD
        Check(Fn<SetSettingFn>(0x577DD202)(session, profile, buffer));
        return null;
    });

    private static uint? WithBaseProfile(bool save, Func<nint, nint, uint?> action)
    {
        Check(Fn<CreateSessionFn>(0x0694D52E)(out var session));
        try
        {
            Check(Fn<SessionFn>(0x375DBD6B)(session));                 // LoadSettings
            Check(Fn<BaseProfileFn>(0xDA8466A0)(session, out var profile));
            var result = action(session, profile);
            if (save)
                Check(Fn<SessionFn>(0xFCBC7E14)(session));             // SaveSettings
            return result;
        }
        finally
        {
            Fn<SessionFn>(0xDAD9CFF8)(session);                         // DestroySession
        }
    }

    private static byte[] NewSetting()
    {
        var buffer = new byte[SettingSize];
        BitConverter.GetBytes((uint)SettingSize | (1u << 16)).CopyTo(buffer, 0);
        return buffer;
    }

    private static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"NVAPI : erreur {status}");
    }
}
