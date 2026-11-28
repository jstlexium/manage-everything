using System.Diagnostics;
using System.Text.RegularExpressions;
using AppBureau.Shell;

namespace AppBureau.Profiles;

public sealed record PowerPlan(string Guid, string Name)
{
    public string Label => PowerPlans.LocalizedName(Guid, Name);
    public override string ToString() => Label;
}

/// <summary>Modes de gestion de l'alimentation de Windows, lus et choisis par powercfg (sans droits admin).</summary>
public static partial class PowerPlans
{
    public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string PowerSaver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    /// <summary>Nom traduit des modes fournis par Windows ; sinon le nom donné par powercfg.</summary>
    public static string LocalizedName(string? guid, string? fallback) => guid?.ToLowerInvariant() switch
    {
        Balanced => Loc.T("Utilisation normale"),
        HighPerformance => Loc.T("Performances élevées"),
        PowerSaver => Loc.T("Économie d'énergie"),
        Ultimate => Loc.T("Performances optimales"),
        _ => fallback ?? guid ?? "",
    };

    /// <summary>Modes installés et GUID du mode actif.</summary>
    public static async Task<(List<PowerPlan> Plans, string? Active)> ListAsync()
    {
        var output = await RunAsync("/list");
        var plans = new List<PowerPlan>();
        string? active = null;
        foreach (Match m in PlanLine().Matches(output))
        {
            var guid = m.Groups[1].Value.ToLowerInvariant();
            if (plans.Any(p => p.Guid == guid))
                continue; // powercfg liste parfois un mode deux fois.
            plans.Add(new PowerPlan(guid, m.Groups[2].Value.Trim()));
            if (m.Groups[3].Success)
                active = guid;
        }
        return (plans, active);
    }

    public static async Task<bool> SetActiveAsync(string guid)
    {
        var psi = Start("/setactive " + guid);
        using var p = Process.Start(psi);
        if (p is null)
            return false;
        await p.WaitForExitAsync();
        return p.ExitCode == 0;
    }

    private static async Task<string> RunAsync(string args)
    {
        try
        {
            using var p = Process.Start(Start(args));
            if (p is null)
                return "";
            var text = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return text;
        }
        catch
        {
            return "";
        }
    }

    private static ProcessStartInfo Start(string args) => new("powercfg.exe", args)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
    };

    // « GUID du mode de gestion de l'alimentation : 381b…  (Utilisation normale) * » (toutes langues).
    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)(\s*\*)?\s*$", RegexOptions.Multiline)]
    private static partial Regex PlanLine();
}
