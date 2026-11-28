using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AppBureau.Network;

public sealed record SpeedtestServer(int Id, string Name, string Location, string Country)
{
    public string Label => Location.Length == 0 ? Name : $"{Name} — {Location}";
}

public enum SpeedtestPhase { Connecting, Ping, Download, Upload, Done }

/// <summary>Un point d'avancement du test. Débits en Mbit/s, latences en ms, progression 0–1 sur la phase.</summary>
public sealed record SpeedtestProgress(SpeedtestPhase Phase, double Value, double PhaseProgress, double Jitter = 0);

public sealed record SpeedtestResult(
    double PingMs, double JitterMs, double DownloadMbps, double UploadMbps,
    string Isp, string ServerLabel, string? ResultUrl);

/// <summary>
/// Pilote Speedtest CLI d'Ookla (speedtest.net n'a pas d'API publique : le CLI est la voie officielle).
/// Le CLI sort une ligne JSON par étape (--format=jsonl), ce qui donne les valeurs en direct.
/// </summary>
public sealed class SpeedtestService
{
    private const string WingetId = "Ookla.Speedtest.CLI";

    public static readonly string LicenseIniPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ookla", "Speedtest CLI", "speedtest-cli.ini");

    /// <summary>Chemin de speedtest.exe, ou null s'il n'est pas installé.</summary>
    public static string? FindExecutable()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "speedtest.exe") };

        // Le PATH de l'app date de son lancement : on regarde aussi directement là où winget installe.
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "speedtest.exe"));
        candidates.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "speedtest.exe"));

        var packages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(packages))
            foreach (var dir in Directory.EnumerateDirectories(packages, WingetId + "_*"))
                candidates.Add(Path.Combine(dir, "speedtest.exe"));

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>La licence Ookla a été acceptée sur ce PC (le CLI l'enregistre dans son .ini).</summary>
    public static bool IsLicenseAccepted()
    {
        try
        {
            return File.Exists(LicenseIniPath)
                && File.ReadAllText(LicenseIniPath).Contains("LicenseAccepted=", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Installe le CLI avec winget. Renvoie un message d'erreur, ou null si c'est bon.</summary>
    public static async Task<string?> InstallAsync()
    {
        var psi = new ProcessStartInfo("winget",
            $"install --id {WingetId} -e --accept-source-agreements --accept-package-agreements --disable-interactivity")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        try
        {
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (FindExecutable() is not null)
                return null;
            return Loc.T("L'installation n'a pas abouti.") + " " + LastLine(await output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Loc.T("winget est introuvable sur ce PC. Installe « Speedtest CLI » depuis speedtest.net/apps/cli.");
        }
    }

    public static async Task<IReadOnlyList<SpeedtestServer>> GetServersAsync(string exe, CancellationToken token)
    {
        var servers = new List<SpeedtestServer>();
        await RunAsync(exe, "--servers --format=json", line =>
        {
            using var doc = JsonDocument.Parse(line);
            if (Str(doc.RootElement, "type") != "serverList")
                return;
            foreach (var s in doc.RootElement.GetProperty("servers").EnumerateArray())
                servers.Add(new SpeedtestServer(s.GetProperty("id").GetInt32(), Str(s, "name"), Str(s, "location"), Str(s, "country")));
        }, token);
        return servers;
    }

    /// <summary>Lance un test complet. serverId null = serveur choisi par Ookla.</summary>
    public static async Task<SpeedtestResult> RunTestAsync(
        string exe, int? serverId, IProgress<SpeedtestProgress> progress, CancellationToken token)
    {
        SpeedtestResult? result = null;
        string? error = null;

        var args = "--format=jsonl --progress=yes --progress-update-interval=150";
        if (serverId is { } id)
            args += $" --server-id={id}";

        await RunAsync(exe, args, line =>
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            switch (Str(root, "type"))
            {
                case "testStart":
                    progress.Report(new SpeedtestProgress(SpeedtestPhase.Connecting, 0, 0));
                    break;
                case "ping":
                    var ping = root.GetProperty("ping");
                    progress.Report(new SpeedtestProgress(SpeedtestPhase.Ping,
                        Num(ping, "latency"), Num(ping, "progress"), Num(ping, "jitter")));
                    break;
                case "download":
                case "upload":
                    var kind = Str(root, "type");
                    var data = root.GetProperty(kind);
                    progress.Report(new SpeedtestProgress(kind == "download" ? SpeedtestPhase.Download : SpeedtestPhase.Upload,
                        ToMbps(Num(data, "bandwidth")), Num(data, "progress")));
                    break;
                case "result":
                    var server = root.GetProperty("server");
                    result = new SpeedtestResult(
                        Num(root.GetProperty("ping"), "latency"),
                        Num(root.GetProperty("ping"), "jitter"),
                        ToMbps(Num(root.GetProperty("download"), "bandwidth")),
                        ToMbps(Num(root.GetProperty("upload"), "bandwidth")),
                        Str(root, "isp"),
                        $"{Str(server, "name")} — {Str(server, "location")}",
                        root.TryGetProperty("result", out var r) ? Str(r, "url") : null);
                    progress.Report(new SpeedtestProgress(SpeedtestPhase.Done, 0, 1));
                    break;
                case "log" when Str(root, "level") == "error":
                    error = Str(root, "message");
                    break;
            }
        }, token);

        return result ?? throw new InvalidOperationException(Friendly(error));
    }

    private static async Task RunAsync(string exe, string args, Action<string> onLine, CancellationToken token)
    {
        // Licence déjà acceptée par l'utilisateur dans l'app (ou dans le CLI) : ces options évitent juste l'invite.
        var psi = new ProcessStartInfo(exe, "--accept-license --accept-gdpr " + args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var context = SynchronizationContext.Current;

        void Handle(string? line)
        {
            // Le CLI mêle du texte (avis de licence) au JSON : on ne garde que les lignes JSON.
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
                return;
            void Parse()
            {
                try { onLine(line); }
                catch (JsonException) { }
                catch (KeyNotFoundException) { }
                catch (InvalidOperationException) { }
            }
            if (context is null) Parse(); else context.Post(_ => Parse(), null);
        }

        process.OutputDataReceived += (_, e) => Handle(e.Data);
        process.ErrorDataReceived += (_, e) => Handle(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(token);
            process.WaitForExit(); // vide les dernières lignes lues en arrière-plan
            await Task.Yield();    // laisse passer les Post en attente avant de rendre la main
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    private static string Friendly(string? error) => error switch
    {
        null or "" => Loc.T("Le test n'a pas abouti."),
        _ when error.Contains("NoServers", StringComparison.OrdinalIgnoreCase) => Loc.T("Serveur introuvable. Choisis « Automatique »."),
        _ when error.Contains("Cannot read", StringComparison.OrdinalIgnoreCase)
            || error.Contains("resolve", StringComparison.OrdinalIgnoreCase) => Loc.T("Pas de connexion à Internet."),
        _ => Loc.T("Le test a échoué : ") + error,
    };

    private static double ToMbps(double bytesPerSecond) => bytesPerSecond * 8 / 1_000_000;

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
}
