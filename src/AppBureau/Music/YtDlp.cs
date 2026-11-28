using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AppBureau.Music;

/// <summary>
/// Pilote yt-dlp : adresse du flux audio d'un titre YouTube Music (lecture en direct), copie en cache
/// des titres suivants (préchargement) et téléchargement définitif dans le dossier Musique.
/// Depuis fin 2025, yt-dlp a besoin d'un moteur JavaScript (Deno) pour YouTube : on l'installe avec.
/// </summary>
public static partial class YtDlp
{
    private const string YtDlpWingetId = "yt-dlp.yt-dlp";
    private const string DenoWingetId = "DenoLand.Deno";

    /// <summary>Format audio lisible par le lecteur de Windows sans conversion (AAC dans du m4a).</summary>
    private const string AudioFormat = "bestaudio[ext=m4a]/bestaudio";

    public static string CacheDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManageEverything", "music-cache");

    public static string? FindExecutable() => Find("yt-dlp.exe", YtDlpWingetId);

    public static string? FindDeno() => Find("deno.exe", DenoWingetId);

    public static string? FindFfmpeg() => Find("ffmpeg.exe", "Gyan.FFmpeg", "yt-dlp.FFmpeg");

    public static bool IsReady => FindExecutable() is not null;

    /// <summary>
    /// Cherche un exe dans le PATH, puis là où winget installe (le PATH de l'app date de son lancement :
    /// un outil installé depuis l'app n'y est pas encore).
    /// </summary>
    private static string? Find(string exe, params string[] wingetIds)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, exe) };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), exe));
        candidates.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links", exe));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".deno", "bin", exe));

        var packages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(packages))
        {
            foreach (var id in wingetIds)
            foreach (var dir in Directory.EnumerateDirectories(packages, id + "_*"))
            {
                try
                {
                    candidates.AddRange(Directory.EnumerateFiles(dir, exe, SearchOption.AllDirectories));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        try
        {
            return candidates.FirstOrDefault(File.Exists);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Installe yt-dlp et Deno avec winget. Renvoie un message d'erreur, ou null si c'est bon.</summary>
    public static async Task<string?> InstallAsync()
    {
        try
        {
            if (FindExecutable() is null)
                await WingetAsync(YtDlpWingetId);
            if (FindDeno() is null)
                await WingetAsync(DenoWingetId);
            if (FindFfmpeg() is null)
                await WingetAsync("Gyan.FFmpeg");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Loc.T("winget est introuvable sur ce PC. Installe yt-dlp depuis github.com/yt-dlp/yt-dlp.");
        }
        return FindExecutable() is null ? Loc.T("L'installation de yt-dlp n'a pas abouti.") : null;
    }

    private static async Task WingetAsync(string id)
    {
        var psi = new ProcessStartInfo("winget",
            $"install --id {id} -e --accept-source-agreements --accept-package-agreements --disable-interactivity")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output;
    }

    /// <summary>Met yt-dlp à jour (YouTube change souvent : une vieille version finit par ne plus rien lire).</summary>
    public static async Task<string> UpdateAsync()
    {
        var exe = FindExecutable() ?? throw new InvalidOperationException(Loc.T("yt-dlp n'est pas installé."));
        var (code, output, error) = await RunAsync(exe, ["-U"], null, CancellationToken.None);
        var last = LastLine(output.Length > 0 ? output : error);
        // Installé par winget : la mise à jour passe par winget.
        if (code != 0 || last.Contains("winget", StringComparison.OrdinalIgnoreCase))
        {
            var psi = new ProcessStartInfo("winget", $"upgrade --id {YtDlpWingetId} -e --accept-source-agreements --accept-package-agreements --disable-interactivity")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            using var p = Process.Start(psi)!;
            last = LastLine(await p.StandardOutput.ReadToEndAsync());
            await p.WaitForExitAsync();
        }
        return last;
    }

    public static string WatchUrl(string videoId) => "https://music.youtube.com/watch?v=" + videoId;

    /// <summary>Adresse directe du flux audio (valable quelques heures, liée à l'adresse IP).</summary>
    // Pourquoi pas le flux direct (-g) dans le lecteur de Windows : depuis 2025, l'adresse googlevideo donnée
    // par yt-dlp est liée à sa session (client « TV », cookies) et répond 403 à tout autre lecteur (vérifié
    // le 2026-11-28). On laisse donc yt-dlp télécharger le titre (≈ 4 Mo, quelques secondes) et on lit le fichier.

    /// <summary>Un téléchargement vers le cache en cours, partagé entre le lecteur et le préchargement.</summary>
    private sealed class Fetch
    {
        public required Task<string?> Task { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public int Waiters;
        public double Progress;
        public string Error = "";
    }

    private static readonly Dictionary<string, Fetch> Fetches = [];

    /// <summary>Avancement (0–1) du téléchargement en cache du titre, s'il est en cours.</summary>
    public static double? FetchProgress(string videoId)
    {
        lock (Fetches)
            return Fetches.TryGetValue(videoId, out var f) ? f.Progress : null;
    }

    /// <summary>
    /// Fichier du titre dans le cache, téléchargé au besoin (sans conversion : aucun besoin de ffmpeg).
    /// Plusieurs appels pour le même titre partagent un seul téléchargement ; il n'est arrêté que si
    /// plus personne ne l'attend.
    /// </summary>
    public static async Task<string> FetchAsync(string videoId, CancellationToken ct)
    {
        if (CachedFile(videoId) is { } existing)
        {
            try { File.SetLastAccessTimeUtc(existing, DateTime.UtcNow); } catch (IOException) { }
            return existing;
        }

        Fetch fetch;
        lock (Fetches)
        {
            if (!Fetches.TryGetValue(videoId, out fetch!))
            {
                var cts = new CancellationTokenSource();
                Fetch? created = null;
                created = fetch = new Fetch { Cts = cts, Task = RunFetchAsync(videoId, () => created!, cts.Token) };
                Fetches[videoId] = fetch;
            }
            fetch.Waiters++;
        }

        try
        {
            return await fetch.Task.WaitAsync(ct) ?? throw new InvalidOperationException(Friendly(fetch.Error));
        }
        finally
        {
            lock (Fetches)
            {
                if (--fetch.Waiters == 0 && !fetch.Task.IsCompleted)
                    fetch.Cts.Cancel();
            }
        }
    }

    private static async Task<string?> RunFetchAsync(string videoId, Func<Fetch> self, CancellationToken ct)
    {
        await System.Threading.Tasks.Task.Yield(); // l'entrée est enregistrée avant le premier accès à self()
        try
        {
            var exe = FindExecutable() ?? throw new InvalidOperationException(Loc.T("yt-dlp n'est pas installé."));
            Directory.CreateDirectory(CacheDir);
            // Nom provisoire « id.dl.ext », renommé en « id.ext » seulement une fois tout fini (correction
            // du m4a par ffmpeg comprise) : un préchargement interrompu ne laisse jamais un fichier illisible.
            string? done = null;
            var (code, _, error) = await RunAsync(exe,
            [
                .. CommonArgs(), "-f", AudioFormat,
                "--newline", "--progress", "--progress-template", "download:ME-PROGRESS %(progress._percent_str)s",
                "--no-simulate", "--print", "after_move:ME-FILE %(filepath)s",
                "-o", Path.Combine(CacheDir, "%(id)s.dl.%(ext)s"), WatchUrl(videoId),
            ], line =>
            {
                if (line.StartsWith("ME-PROGRESS", StringComparison.Ordinal)
                    && double.TryParse(line[11..].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                    self().Progress = Math.Clamp(pct / 100, 0, 1);
                else if (line.StartsWith("ME-FILE ", StringComparison.Ordinal))
                    done = line[8..].Trim();
            }, ct);
            self().Error = error;
            if (code != 0 || done is null || !File.Exists(done))
                return null;
            var final = Path.Combine(CacheDir, videoId + Path.GetExtension(done));
            File.Move(done, final, overwrite: true);
            return final;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            lock (Fetches)
                Fetches.Remove(videoId);
        }
    }

    /// <summary>Supprime le fichier en cache du titre (abîmé ou illisible).</summary>
    public static void ForgetCached(string videoId)
    {
        try
        {
            if (CachedFile(videoId) is { } f)
                File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Fichier en cache du titre s'il a déjà été préchargé.</summary>
    public static string? CachedFile(string videoId)
    {
        try
        {
            if (!Directory.Exists(CacheDir))
                return null;
            // Seuls les fichiers finis s'appellent « id.ext » : les morceaux en cours ont un nom à plusieurs points
            // (id.dl.m4a, id.dl.temp.m4a, id.dl.m4a.part).
            return Directory.EnumerateFiles(CacheDir, videoId + ".*")
                .FirstOrDefault(f => Path.GetFileName(f).Count(c => c == '.') == 1);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Garde le cache sous <paramref name="maxBytes"/> en supprimant les titres les moins récemment écoutés.</summary>
    public static void TrimCache(long maxBytes, IReadOnlyCollection<string> keepIds)
    {
        try
        {
            if (!Directory.Exists(CacheDir))
                return;
            var files = new DirectoryInfo(CacheDir).GetFiles().OrderByDescending(f => f.LastAccessTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
            {
                var id = f.Name.Split('.')[0];
                // Morceau abandonné (préchargement interrompu) : supprimé au bout de 10 minutes.
                if (f.Name.Count(c => c == '.') > 1 && f.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-10))
                {
                    f.Delete();
                    continue;
                }
                total += f.Length;
                if (total > maxBytes && !keepIds.Contains(id))
                    f.Delete();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static long CacheSize()
    {
        try
        {
            return Directory.Exists(CacheDir) ? new DirectoryInfo(CacheDir).GetFiles().Sum(f => f.Length) : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    public static void ClearCache()
    {
        try
        {
            if (Directory.Exists(CacheDir))
                foreach (var f in Directory.EnumerateFiles(CacheDir))
                    File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Téléchargement définitif (m4a, titre / artiste / album / pochette intégrés quand ffmpeg est là).
    /// Renvoie le chemin du fichier créé. <paramref name="progress"/> reçoit 0–1.
    /// </summary>
    public static async Task<string> DownloadAsync(MusicTrack track, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        var exe = FindExecutable() ?? throw new InvalidOperationException(Loc.T("yt-dlp n'est pas installé."));
        Directory.CreateDirectory(folder);

        var args = new List<string>(CommonArgs())
        {
            "-f", AudioFormat,
            "--newline", "--progress",
            "--progress-template", "download:ME-PROGRESS %(progress._percent_str)s",
            "--no-simulate",
            "--print", "after_move:ME-FILE %(filepath)s",
            "-o", Path.Combine(folder, "%(artist,uploader)s - %(track,title)s.%(ext)s"),
            "--windows-filenames",
        };
        if (FindFfmpeg() is { } ffmpeg)
        {
            _ = ffmpeg; // emplacement déjà passé par CommonArgs
            args.AddRange(["--embed-metadata", "--embed-thumbnail", "--convert-thumbnails", "jpg"]);
        }
        args.Add(WatchUrl(track.Id));

        string? file = null;
        var (code, _, error) = await RunAsync(exe, args, line =>
        {
            if (line.StartsWith("ME-PROGRESS", StringComparison.Ordinal)
                && double.TryParse(line[11..].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                progress?.Report(Math.Clamp(pct / 100, 0, 1));
            else if (line.StartsWith("ME-FILE ", StringComparison.Ordinal))
                file = line[8..].Trim();
        }, ct);

        if (code != 0 || file is null || !File.Exists(file))
            throw new InvalidOperationException(Friendly(error));
        progress?.Report(1);
        return file;
    }

    private static IEnumerable<string> CommonArgs()
    {
        yield return "--no-playlist";
        yield return "--no-warnings";
        yield return "--quiet";
        yield return "--no-mtime";
        // Le client par défaut (tv_samsung) fait attendre la durée d'une pub (5 à 16 s) avant chaque titre ;
        // visionos n'en a pas. tv_samsung reste en repli si visionos ne renvoie plus de formats.
        yield return "--extractor-args";
        yield return "youtube:player_client=visionos,tv_samsung";
        // ffmpeg corrige les m4a « DASH » de YouTube (sinon le lecteur de Windows saute à la fin du titre).
        if (FindFfmpeg() is { } ffmpeg)
        {
            yield return "--ffmpeg-location";
            yield return Path.GetDirectoryName(ffmpeg)!;
        }
        if (FindDeno() is { } deno)
        {
            yield return "--js-runtimes";
            yield return "deno:" + deno;
        }
    }

    private static async Task<(int Code, string Output, string Error)> RunAsync(
        string exe, IEnumerable<string> args, Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var process = new Process { StartInfo = psi };
        var output = new StringBuilder();
        var error = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (output) output.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (error) error.AppendLine(e.Data);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct);
            process.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return (process.ExitCode, output.ToString(), error.ToString());
    }

    private static string Friendly(string error)
    {
        var line = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) ?? LastLine(error);
        line = ErrorPrefix().Replace(line, "");
        return line switch
        {
            "" => Loc.T("yt-dlp n'a pas pu lire ce titre."),
            _ when line.Contains("Sign in to confirm", StringComparison.OrdinalIgnoreCase) =>
                Loc.T("YouTube demande une vérification (trop de requêtes) : réessaie dans quelques minutes."),
            _ when line.Contains("unavailable", StringComparison.OrdinalIgnoreCase) => Loc.T("Ce titre n'est pas disponible."),
            _ when line.Contains("Requested format is not available", StringComparison.OrdinalIgnoreCase) =>
                Loc.T("Aucun flux audio lisible : mets yt-dlp à jour (bouton Réglages)."),
            _ => line,
        };
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    [GeneratedRegex(@"^ERROR:\s*(\[[^\]]+\]\s*)?(\S+:\s*)?")]
    private static partial Regex ErrorPrefix();
}
