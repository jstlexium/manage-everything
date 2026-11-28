using System.ComponentModel;
using System.Diagnostics;

namespace AppBureau.Apps;

/// <summary>Lance une commande Windows en administrateur : l'invite UAC s'affiche, l'utilisateur décide.</summary>
public static class Elevation
{
    /// <returns>true si la commande a tourné et réussi ; false si l'invite a été refusée ou la commande a échoué.</returns>
    public static async Task<bool> RunAsync(string exe, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null)
                return false;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false; // 1223 : l'utilisateur a cliqué « Non » dans l'invite UAC
        }
    }
}
