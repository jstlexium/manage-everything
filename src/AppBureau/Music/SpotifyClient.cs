using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppBureau.Music;

public sealed record SpotifyDevice(string Id, string Name, string Type, bool IsActive, int? Volume, bool SupportsVolume)
{
    public string Glyph => Type switch
    {
        "Computer" => "",
        "Smartphone" => "",
        "Speaker" => "",
        "TV" => "",
        _ => "",
    };
}

public sealed record SpotifyPlaylist(string Id, string Uri, string Name, string Owner, string? CoverUrl, int TrackCount);

public sealed record SpotifyPlayback(
    bool IsPlaying, MusicTrack? Track, int ProgressMs, int DurationMs, SpotifyDevice? Device,
    bool Shuffle, string Repeat, string? ContextUri, DateTime FetchedAt);

/// <summary>Erreur de l'API Spotify, avec un message lisible.</summary>
public sealed class SpotifyException(string message, int status = 0, string? reason = null) : Exception(message)
{
    public int Status { get; } = status;
    public string? Reason { get; } = reason;
    public bool PremiumRequired => Reason == "PREMIUM_REQUIRED" || (Status == 403 && Message.Contains("Premium", StringComparison.OrdinalIgnoreCase));
    public bool NoActiveDevice => Reason == "NO_ACTIVE_DEVICE" || Status == 404;
}

/// <summary>
/// API Web de Spotify : connexion du compte (OAuth « PKCE », sans secret : seul le Client ID de l'app
/// créée par l'utilisateur sur developer.spotify.com est nécessaire), télécommande de la lecture
/// (Spotify Connect : l'app Spotify du PC, le téléphone, une enceinte…), recherche, playlists, titres likés,
/// et métadonnées en complément du lecteur intégré.
/// Spotify ne laisse pas une app tierce jouer le son elle-même (le SDK de lecture web exige un vrai
/// navigateur avec DRM Widevine, absent de WebView2) : le son sort de l'app Spotify, l'app la pilote.
/// Depuis février 2026, une app Spotify en mode développement exige un compte Premium (5 utilisateurs max).
/// </summary>
public static class SpotifyClient
{
    public const int RedirectPort = 43821;
    public static readonly string RedirectUri = $"http://127.0.0.1:{RedirectPort}/callback";

    private const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing "
        + "playlist-read-private playlist-read-collaborative user-library-read user-library-modify user-read-private";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ManageEverything.SpotifyToken");
    private static readonly string TokenPath = Path.Combine(MusicSettings.Dir, "spotify-token.bin");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);

    /// <summary>Le Client ID voyage avec le jeton : un music.json réécrit ailleurs ne déconnecte plus.</summary>
    private sealed record Token(string Access, string Refresh, DateTime ExpiresUtc, string? ClientId = null);

    private static Token? _token = ReadToken();

    /// <summary>Prévenu à la connexion et à la déconnexion.</summary>
    public static event Action? ConnectionChanged;

    public static string ClientId =>
        MusicSettings.Current.SpotifyClientId.Trim() is { Length: > 0 } id ? id : _token?.ClientId ?? "";

    public static bool HasClientId => ClientId.Length > 0;

    public static bool IsConnected => _token is not null && HasClientId;

    public static string? UserName { get; private set; }

    // ===================================================================== connexion

    /// <summary>Ouvre la page de connexion Spotify dans le navigateur et attend le retour sur 127.0.0.1.</summary>
    public static async Task LoginAsync(CancellationToken ct)
    {
        if (!HasClientId)
            throw new SpotifyException(Loc.T("Colle d'abord le Client ID de ton app Spotify."));

        var verifier = RandomString(64);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = RandomString(16);

        var listener = new TcpListener(IPAddress.Loopback, RedirectPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new SpotifyException(Loc.F("Le port {0} est déjà pris sur ce PC : ferme l'autre connexion en cours.", RedirectPort));
        }

        try
        {
            var url = "https://accounts.spotify.com/authorize?" + Query(new()
            {
                ["client_id"] = ClientId,
                ["response_type"] = "code",
                ["redirect_uri"] = RedirectUri,
                ["code_challenge_method"] = "S256",
                ["code_challenge"] = challenge,
                ["scope"] = Scopes,
                ["state"] = state,
            });
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var parameters = await WaitForCallbackAsync(listener, timeout.Token);

            if (parameters.TryGetValue("error", out var error))
                throw new SpotifyException(error == "access_denied" ? Loc.T("Connexion refusée dans Spotify.") : Loc.T("Spotify a refusé la connexion : ") + error);
            if (!parameters.TryGetValue("state", out var gotState) || gotState != state || !parameters.TryGetValue("code", out var code))
                throw new SpotifyException(Loc.T("Réponse de Spotify invalide."));

            var token = await RequestTokenAsync(new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = verifier,
            }, null, ct);
            SaveToken(token);
            try
            {
                await LoadProfileAsync(ct);
            }
            catch
            {
                // Jeton obtenu mais l'API refuse le compte (Premium, liste des utilisateurs…) :
                // on n'en garde rien, pour ne pas afficher une connexion qui ne marche pas.
                Logout();
                throw;
            }
            ConnectionChanged?.Invoke();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SpotifyException(Loc.T("Connexion abandonnée (pas de réponse de Spotify)."));
        }
        finally
        {
            listener.Stop();
        }
    }

    public static void Logout()
    {
        _token = null;
        UserName = null;
        try { File.Delete(TokenPath); } catch { }
        ConnectionChanged?.Invoke();
    }

    /// <summary>Attend « GET /callback?code=…&amp;state=… » du navigateur et lui répond une petite page.</summary>
    private static async Task<Dictionary<string, string>> WaitForCallbackAsync(TcpListener listener, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            await using var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer, ct);
            var request = Encoding.ASCII.GetString(buffer, 0, read);
            var firstLine = request.Split("\r\n")[0];
            var parts = firstLine.Split(' ');
            if (parts.Length < 2 || !parts[1].StartsWith("/callback", StringComparison.Ordinal))
            {
                await RespondAsync(stream, 404, "");
                continue; // favicon & co
            }

            var query = parts[1].Contains('?') ? parts[1][(parts[1].IndexOf('?') + 1)..] : "";
            var result = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");

            var ok = result.ContainsKey("code");
            var title = ok ? Loc.T("Spotify est connecté") : Loc.T("Connexion annulée");
            var body = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Manage Everything</title></head>"
                + "<body style=\"font-family:Segoe UI,sans-serif;background:#111116;color:#f2f2f5;display:grid;place-items:center;height:100vh;margin:0\">"
                + $"<div style=\"text-align:center\"><h2 style=\"color:{(ok ? "#1ed760" : "#f0606b")}\">{WebUtility.HtmlEncode(title)}</h2>"
                + $"<p>{WebUtility.HtmlEncode(Loc.T("Tu peux fermer cet onglet et revenir dans Manage Everything."))}</p></div></body></html>";
            await RespondAsync(stream, 200, body);
            return result;
        }
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        var header = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
        await stream.WriteAsync(bytes);
    }

    private static async Task<Token> RequestTokenAsync(Dictionary<string, string> form, string? previousRefresh, CancellationToken ct)
    {
        using var response = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(text.Length > 0 ? text : "{}");
        var root = doc.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            var err = Str(root, "error_description") is { Length: > 0 } d ? d : Str(root, "error");
            if (err.Contains("redirect", StringComparison.OrdinalIgnoreCase))
                err = Loc.F("Adresse de redirection refusée : ajoute exactement {0} dans les réglages de ton app Spotify.", RedirectUri);
            else if (Str(root, "error") == "invalid_client")
                err = Loc.T("Client ID inconnu de Spotify : vérifie-le sur developer.spotify.com.");
            throw new SpotifyException(err, (int)response.StatusCode, Str(root, "error"));
        }
        return new Token(
            Str(root, "access_token"),
            Str(root, "refresh_token") is { Length: > 0 } r ? r : previousRefresh ?? "",
            DateTime.UtcNow.AddSeconds((root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600) - 60),
            form["client_id"]);
    }

    private static async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        var token = _token ?? throw new SpotifyException(Loc.T("Spotify n'est pas connecté."), 401);
        if (token.ExpiresUtc > DateTime.UtcNow)
            return token.Access;

        await RefreshLock.WaitAsync(ct);
        try
        {
            token = _token ?? throw new SpotifyException(Loc.T("Spotify n'est pas connecté."), 401);
            if (token.ExpiresUtc > DateTime.UtcNow)
                return token.Access;
            try
            {
                var fresh = await RequestTokenAsync(new()
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = token.Refresh,
                    ["client_id"] = ClientId,
                }, token.Refresh, ct);
                SaveToken(fresh);
                return fresh.Access;
            }
            catch (SpotifyException ex) when (ex.Status == 400)
            {
                // Jeton révoqué (mot de passe changé, accès retiré…) : il faut se reconnecter.
                Logout();
                throw new SpotifyException(Loc.T("La connexion Spotify a expiré : reconnecte-toi."), 401);
            }
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private static void SaveToken(Token token)
    {
        _token = token;
        try
        {
            Directory.CreateDirectory(MusicSettings.Dir);
            var json = JsonSerializer.SerializeToUtf8Bytes(token);
            File.WriteAllBytes(TokenPath, ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser));
        }
        catch
        {
        }
    }

    private static Token? ReadToken()
    {
        try
        {
            return File.Exists(TokenPath)
                ? JsonSerializer.Deserialize<Token>(ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), Entropy, DataProtectionScope.CurrentUser))
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task LoadProfileAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me", null, ct);
        UserName = doc is null ? null : Str(doc.RootElement, "display_name") is { Length: > 0 } n ? n : Str(doc.RootElement, "id");
    }

    // ===================================================================== lecture (Spotify Connect)

    /// <summary>État de la lecture, ou null si rien ne joue nulle part.</summary>
    public static async Task<SpotifyPlayback?> GetPlaybackAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player?additional_types=track,episode", null, ct);
        if (doc is null)
            return null;
        var root = doc.RootElement;
        var item = root.TryGetProperty("item", out var i) && i.ValueKind == JsonValueKind.Object ? ParseTrack(i) : null;
        return new SpotifyPlayback(
            root.TryGetProperty("is_playing", out var p) && p.GetBoolean(),
            item,
            Int(root, "progress_ms"),
            item?.DurationSeconds * 1000 ?? 0,
            root.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object ? ParseDevice(d) : null,
            root.TryGetProperty("shuffle_state", out var s) && s.ValueKind == JsonValueKind.True,
            Str(root, "repeat_state") is { Length: > 0 } r ? r : "off",
            root.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Object ? Str(c, "uri") : null,
            DateTime.UtcNow);
    }

    public static async Task<IReadOnlyList<SpotifyDevice>> GetDevicesAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player/devices", null, ct);
        return doc is null || !doc.RootElement.TryGetProperty("devices", out var list)
            ? []
            : list.EnumerateArray().Select(ParseDevice).ToList();
    }

    public static Task PlayAsync(CancellationToken ct) => CommandAsync(HttpMethod.Put, "me/player/play", null, ct);
    public static Task PauseAsync(CancellationToken ct) => CommandAsync(HttpMethod.Put, "me/player/pause", null, ct);
    public static Task NextAsync(CancellationToken ct) => CommandAsync(HttpMethod.Post, "me/player/next", null, ct);
    public static Task PreviousAsync(CancellationToken ct) => CommandAsync(HttpMethod.Post, "me/player/previous", null, ct);
    public static Task SeekAsync(int positionMs, CancellationToken ct) => CommandAsync(HttpMethod.Put, $"me/player/seek?position_ms={positionMs}", null, ct);
    public static Task VolumeAsync(int percent, CancellationToken ct) => CommandAsync(HttpMethod.Put, $"me/player/volume?volume_percent={Math.Clamp(percent, 0, 100)}", null, ct);
    public static Task ShuffleAsync(bool on, CancellationToken ct) => CommandAsync(HttpMethod.Put, $"me/player/shuffle?state={(on ? "true" : "false")}", null, ct);
    public static Task RepeatAsync(string state, CancellationToken ct) => CommandAsync(HttpMethod.Put, $"me/player/repeat?state={state}", null, ct);
    public static Task AddToQueueAsync(string uri, CancellationToken ct) => CommandAsync(HttpMethod.Post, "me/player/queue?uri=" + Uri.EscapeDataString(uri), null, ct);

    public static Task TransferAsync(string deviceId, bool play, CancellationToken ct) =>
        CommandAsync(HttpMethod.Put, "me/player", new { device_ids = new[] { deviceId }, play }, ct);

    /// <summary>Joue un titre (dans son album / sa playlist si on la connaît), ou une playlist entière.</summary>
    public static async Task PlayTrackAsync(MusicTrack track, CancellationToken ct)
    {
        object body = track.SpotifyContext is { } context
            ? new { context_uri = context, offset = new { uri = track.Id } }
            : new { uris = new[] { track.Id } };
        await PlayBodyAsync(body, ct);
    }

    public static Task PlayContextAsync(string contextUri, CancellationToken ct) => PlayBodyAsync(new { context_uri = contextUri }, ct);

    /// <summary>Joue une liste de titres (titres likés, résultats de recherche) à partir de l'un d'eux.</summary>
    public static Task PlayUrisAsync(IReadOnlyList<string> uris, int start, CancellationToken ct) =>
        PlayBodyAsync(new { uris = uris.Take(100).ToArray(), offset = new { position = Math.Clamp(start, 0, Math.Min(uris.Count, 100) - 1) } }, ct);

    /// <summary>
    /// Lance la lecture. Sans appareil actif, on ouvre l'app Spotify du PC (spotify:) et on attend
    /// qu'elle apparaisse dans Spotify Connect pour lui transférer la lecture.
    /// </summary>
    private static async Task PlayBodyAsync(object body, CancellationToken ct)
    {
        try
        {
            await CommandAsync(HttpMethod.Put, "me/player/play", body, ct);
        }
        catch (SpotifyException ex) when (ex.NoActiveDevice)
        {
            var device = await WakeDeviceAsync(ct) ?? throw new SpotifyException(
                Loc.T("Aucun appareil Spotify disponible : ouvre Spotify sur ce PC ou ton téléphone."), 404, "NO_ACTIVE_DEVICE");
            await CommandAsync(HttpMethod.Put, "me/player/play?device_id=" + Uri.EscapeDataString(device.Id), body, ct);
        }
    }

    private static async Task<SpotifyDevice?> WakeDeviceAsync(CancellationToken ct)
    {
        var devices = await GetDevicesAsync(ct);
        if ((devices.FirstOrDefault(d => d.Type == "Computer") ?? devices.FirstOrDefault()) is { } existing)
            return existing;

        try
        {
            Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // app Spotify absente
        }

        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(1000, ct);
            devices = await GetDevicesAsync(ct);
            if ((devices.FirstOrDefault(d => d.Type == "Computer") ?? devices.FirstOrDefault()) is { } found)
                return found;
        }
        return null;
    }

    public static async Task<IReadOnlyList<MusicTrack>> GetQueueAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/player/queue", null, ct);
        return doc is null || !doc.RootElement.TryGetProperty("queue", out var q)
            ? []
            : q.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object).Select(t => ParseTrack(t)).ToList();
    }

    // ===================================================================== catalogue

    /// <summary>Recherche de titres (10 résultats au plus depuis février 2026 en mode développement).</summary>
    public static async Task<IReadOnlyList<MusicTrack>> SearchAsync(string query, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "search?type=track&limit=10&q=" + Uri.EscapeDataString(query), null, ct);
        return doc is null || !doc.RootElement.TryGetProperty("tracks", out var tracks)
            ? []
            : tracks.GetProperty("items").EnumerateArray().Select(t => ParseTrack(t)).ToList();
    }

    public static async Task<IReadOnlyList<SpotifyPlaylist>> GetPlaylistsAsync(CancellationToken ct)
    {
        var result = new List<SpotifyPlaylist>();
        for (var offset = 0; offset < 200; offset += 50)
        {
            using var doc = await SendAsync(HttpMethod.Get, $"me/playlists?limit=50&offset={offset}", null, ct);
            if (doc is null || !doc.RootElement.TryGetProperty("items", out var items))
                break;
            foreach (var p in items.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
            {
                var count = p.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Object ? Int(it, "total")
                    : p.TryGetProperty("tracks", out var tr) && tr.ValueKind == JsonValueKind.Object ? Int(tr, "total") : 0;
                result.Add(new SpotifyPlaylist(Str(p, "id"), Str(p, "uri"), Str(p, "name"),
                    p.TryGetProperty("owner", out var o) ? Str(o, "display_name") : "", FirstImage(p), count));
            }
            if (Str(doc.RootElement, "next").Length == 0)
                break;
        }
        return result;
    }

    /// <summary>Identifiant d'une playlist dans un lien (open.spotify.com/…/playlist/ID?si=… ou spotify:playlist:ID), sinon null.</summary>
    public static string? ParsePlaylistLink(string text) =>
        System.Text.RegularExpressions.Regex.Match(text, @"playlist[/:]([A-Za-z0-9]{22})") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Playlist d'un lien (nom, auteur, pochette) ; un nom générique si Spotify refuse ses infos.</summary>
    public static async Task<SpotifyPlaylist> GetPlaylistAsync(string id, CancellationToken ct)
    {
        try
        {
            using var doc = await SendAsync(HttpMethod.Get, $"playlists/{id}?fields=name,owner(display_name),images", null, ct);
            if (doc is not null)
            {
                var p = doc.RootElement;
                return new SpotifyPlaylist(id, "spotify:playlist:" + id, Str(p, "name"),
                    p.TryGetProperty("owner", out var o) ? Str(o, "display_name") : "", FirstImage(p), 0);
            }
        }
        catch (SpotifyException ex) when (ex.Status is 403 or 404)
        {
        }
        return new SpotifyPlaylist(id, "spotify:playlist:" + id, Loc.T("Playlist importée"), "", null, 0);
    }

    /// <summary>Titres d'une playlist (Spotify ne les donne que pour les playlists de l'utilisateur ou partagées avec lui).</summary>
    public static async Task<IReadOnlyList<MusicTrack>> GetPlaylistTracksAsync(SpotifyPlaylist playlist, CancellationToken ct)
    {
        var result = new List<MusicTrack>();
        for (var offset = 0; offset < 500; offset += 50)
        {
            using var doc = await SendAsync(HttpMethod.Get, $"playlists/{playlist.Id}/items?limit=50&offset={offset}", null, ct);
            if (doc is null || !doc.RootElement.TryGetProperty("items", out var items))
                break;
            foreach (var entry in items.EnumerateArray())
            {
                var t = entry.TryGetProperty("item", out var a) && a.ValueKind == JsonValueKind.Object ? a
                    : entry.TryGetProperty("track", out var b) && b.ValueKind == JsonValueKind.Object ? b : default;
                if (t.ValueKind == JsonValueKind.Object && Str(t, "type") == "track")
                    result.Add(ParseTrack(t, playlist.Uri));
            }
            if (Str(doc.RootElement, "next").Length == 0)
                break;
        }
        return result;
    }

    public static async Task<IReadOnlyList<MusicTrack>> GetLikedAsync(CancellationToken ct)
    {
        var result = new List<MusicTrack>();
        for (var offset = 0; offset < 200; offset += 50)
        {
            using var doc = await SendAsync(HttpMethod.Get, $"me/tracks?limit=50&offset={offset}", null, ct);
            if (doc is null || !doc.RootElement.TryGetProperty("items", out var items))
                break;
            foreach (var entry in items.EnumerateArray())
                if (entry.TryGetProperty("track", out var t) && t.ValueKind == JsonValueKind.Object)
                    result.Add(ParseTrack(t, "spotify:collection"));
            if (Str(doc.RootElement, "next").Length == 0)
                break;
        }
        // « Titres likés » n'est pas un contexte jouable par l'API : on enchaîne la liste à la place.
        return result.Select(t => new MusicTrack
        {
            Source = t.Source, Id = t.Id, Title = t.Title, Artist = t.Artist, Album = t.Album, Year = t.Year,
            DurationSeconds = t.DurationSeconds, CoverUrl = t.CoverUrl,
        }).ToList();
    }

    public static async Task<bool> IsLikedAsync(string uri, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "me/library/contains?uris=" + Uri.EscapeDataString(uri), null, ct);
        return doc is not null && doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
            && doc.RootElement[0].ValueKind == JsonValueKind.True;
    }

    public static Task SetLikedAsync(string uri, bool liked, CancellationToken ct) =>
        CommandAsync(liked ? HttpMethod.Put : HttpMethod.Delete, "me/library?uris=" + Uri.EscapeDataString(uri), null, ct);

    /// <summary>
    /// Métadonnées Spotify d'un titre trouvé ailleurs (YouTube Music) : pochette HD, album, année.
    /// Null si rien ne correspond vraiment.
    /// </summary>
    public static async Task<MusicTrack?> MatchAsync(MusicTrack track, CancellationToken ct)
    {
        var artist = track.Artist.Split(',', '&')[0].Trim();
        var title = CleanTitle(track.Title);
        var q = artist.Length > 0 ? $"track:{title} artist:{artist}" : title;
        using var doc = await SendAsync(HttpMethod.Get, "search?type=track&limit=5&q=" + Uri.EscapeDataString(q), null, ct);
        if (doc is null || !doc.RootElement.TryGetProperty("tracks", out var tracks))
            return null;

        foreach (var t in tracks.GetProperty("items").EnumerateArray())
        {
            var candidate = ParseTrack(t);
            var sameArtist = artist.Length == 0 || candidate.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase);
            var sameLength = track.DurationSeconds == 0 || Math.Abs(candidate.DurationSeconds - track.DurationSeconds) <= 8;
            if (sameArtist && sameLength)
                return candidate;
        }
        return null;
    }

    private static string CleanTitle(string title)
    {
        var cut = title.IndexOfAny(['(', '[']);
        return (cut > 2 ? title[..cut] : title).Trim();
    }

    // ===================================================================== HTTP

    private static async Task CommandAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var _ = await SendAsync(method, path, body, ct);
    }

    /// <summary>Appel de l'API (jeton rafraîchi au besoin, une seconde tentative sur 401 et 429). Null = pas de contenu.</summary>
    private static async Task<JsonDocument?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, "https://api.spotify.com/v1/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            else if (method == HttpMethod.Put || method == HttpMethod.Post)
                request.Content = new StringContent("", Encoding.UTF8, "application/json");

            using var response = await Http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && _token is { } t)
            {
                _token = t with { ExpiresUtc = DateTime.MinValue }; // force le rafraîchissement
                continue;
            }
            if ((int)response.StatusCode == 429 && attempt == 0)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2);
                await Task.Delay(wait > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : wait, ct);
                continue;
            }

            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return text.Trim().Length == 0 || response.StatusCode == HttpStatusCode.NoContent ? null : TryParse(text);

            throw Error((int)response.StatusCode, text);
        }
    }

    private static JsonDocument? TryParse(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null; // certaines commandes renvoient un identifiant en texte brut
        }
    }

    private static SpotifyException Error(int status, string text)
    {
        string message = "", reason = "";
        if (TryParse(text) is { } doc)
        {
            using (doc)
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                {
                    message = Str(e, "message");
                    reason = Str(e, "reason");
                }
            }
        }
        else
        {
            // Certains refus arrivent en texte brut (« Check settings on developer.spotify.com/dashboard,
            // the user may not be registered. »).
            message = text.Trim();
        }

        var friendly = (status, reason) switch
        {
            (_, "PREMIUM_REQUIRED") => Loc.T("Spotify Premium est nécessaire pour piloter la lecture."),
            (_, "NO_ACTIVE_DEVICE") or (404, _) => Loc.T("Aucun appareil Spotify actif : lance la lecture dans Spotify une fois, ou ouvre l'app."),
            (403, _) when message.Contains("premium", StringComparison.OrdinalIgnoreCase) =>
                Loc.T("Spotify refuse l'accès : le propriétaire de l'app Spotify doit avoir un abonnement Premium actif (règle de février 2026).") + $" ({message})",
            (403, _) when message.Contains("may not be registered", StringComparison.OrdinalIgnoreCase)
                       || message.Contains("not registered", StringComparison.OrdinalIgnoreCase) =>
                Loc.T("Ton compte n'est pas autorisé sur cette app Spotify : ajoute ton adresse dans « User Management » sur developer.spotify.com."),
            (403, _) when message.Length == 0 =>
                Loc.T("Spotify refuse ton compte (403) : sur developer.spotify.com, vérifie que le propriétaire de l'app a Premium et que ton adresse est dans « User Management ». Après un passage à Premium, compte quelques heures."),
            (403, _) => Loc.T("Spotify refuse cette action : ") + message,
            (429, _) => Loc.T("Trop de requêtes vers Spotify : patiente quelques secondes."),
            _ => message.Length > 0 ? message : Loc.F("Erreur Spotify ({0}).", status),
        };
        return new SpotifyException(friendly, status, reason.Length > 0 ? reason : null);
    }

    // ===================================================================== JSON

    private static MusicTrack ParseTrack(JsonElement t, string? context = null)
    {
        var album = t.TryGetProperty("album", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        var artists = t.TryGetProperty("artists", out var ar) && ar.ValueKind == JsonValueKind.Array
            ? string.Join(", ", ar.EnumerateArray().Select(x => Str(x, "name")))
            : t.TryGetProperty("show", out var show) ? Str(show, "name") : "";
        var release = album.ValueKind == JsonValueKind.Object ? Str(album, "release_date") : "";
        return new MusicTrack
        {
            Source = TrackSource.Spotify,
            Id = Str(t, "uri"),
            Title = Str(t, "name"),
            Artist = artists,
            Album = album.ValueKind == JsonValueKind.Object ? Str(album, "name") : "",
            Year = release.Length >= 4 ? release[..4] : "",
            DurationSeconds = Int(t, "duration_ms") / 1000,
            CoverUrl = album.ValueKind == JsonValueKind.Object ? FirstImage(album) : FirstImage(t),
            SpotifyContext = context ?? (album.ValueKind == JsonValueKind.Object ? Str(album, "uri") : null),
        };
    }

    private static SpotifyDevice ParseDevice(JsonElement d) => new(
        Str(d, "id"), Str(d, "name"), Str(d, "type"),
        d.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.True,
        d.TryGetProperty("volume_percent", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null,
        !d.TryGetProperty("supports_volume", out var s) || s.ValueKind != JsonValueKind.False);

    /// <summary>Première image (la plus grande chez Spotify).</summary>
    private static string? FirstImage(JsonElement e) =>
        e.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > 0
            ? Str(images[0], "url")
            : null;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static string Query(Dictionary<string, string> values) =>
        string.Join("&", values.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));

    private static string RandomString(int length)
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        return string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        });
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
