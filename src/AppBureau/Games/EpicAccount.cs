using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppBureau.Games;

public sealed record EpicSession(string AccountId, string DisplayName, string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>Une ligne de stats par mode (Solo, Duo…), additionnée sur toutes les playlists et manettes.</summary>
public sealed record EpicModeStats(string Mode, int Matches, int Wins, int Top10, int Kills, int Minutes, DateTimeOffset? LastPlayed)
{
    public double Kd => Matches - Wins > 0 ? (double)Kills / (Matches - Wins) : Kills;
    public double WinRate => Matches > 0 ? 100.0 * Wins / Matches : 0;
}

/// <summary>Rang classé d'une file (Battle Royale, Zéro construction…).</summary>
public sealed record EpicRank(string RankingType, int Division, int HighestDivision, double Progress, int? Position);

/// <summary>
/// Compte Epic connecté (comme le fait le launcher ou le jeu) : l'utilisateur se connecte sur la page d'Epic,
/// dans un WebView2 ; l'app ne voit jamais le mot de passe. Elle reçoit un code d'autorisation, l'échange contre un
/// jeton, puis garde une « autorisation d'appareil » (deviceAuth) chiffrée par DPAPI pour rester connectée.
/// API non officielle d'Epic (celle du client Fortnite), en lecture seule : V-Bucks, stats, rang.
/// </summary>
public static class EpicAccountService
{
    // Identifiants publics du client Fortnite Android, ceux qu'utilisent les outils communautaires pour deviceAuth.
    private const string ClientId = "3f69e56c7649492c8cc29f1af08a8a12";
    private const string ClientSecret = "b51ee9cb12234f50a69efa67ef53812e";
    private const string AccountHost = "https://account-public-service-prod.ol.epicgames.com/account/api";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ManageEverything.EpicDeviceAuth");
    private static string DevicePath => GameHttp.CachePath("epic-device.bin");
    private static EpicSession? _session;

    /// <summary>Page de connexion d'Epic ; après connexion elle renvoie vers <see cref="RedirectUrl"/> (JSON avec le code).</summary>
    public static string LoginUrl => "https://www.epicgames.com/id/login?redirectUrl=" + Uri.EscapeDataString(RedirectUrl);

    public static string RedirectUrl => $"https://www.epicgames.com/id/api/redirect?clientId={ClientId}&responseType=code";

    public static bool IsConnected => File.Exists(DevicePath);

    /// <summary>Pseudo du compte connecté (gardé avec l'autorisation).</summary>
    public static string? SavedName => ReadDevice()?.Name;

    private sealed record Device(string AccountId, string DeviceId, string Secret, string Name);

    private static Device? ReadDevice()
    {
        try
        {
            if (!File.Exists(DevicePath))
                return null;
            var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(DevicePath), Entropy, DataProtectionScope.CurrentUser));
            return JsonSerializer.Deserialize<Device>(json);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteDevice(Device device)
    {
        Directory.CreateDirectory(GameHttp.CacheDir);
        File.WriteAllBytes(DevicePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(device), Entropy, DataProtectionScope.CurrentUser));
    }

    /// <summary>Lit le code d'autorisation dans le texte de la page de redirection d'Epic.</summary>
    public static string? CodeFromRedirect(string pageText)
    {
        try
        {
            using var doc = JsonDocument.Parse(pageText);
            return doc.RootElement.Str("authorizationCode") is { Length: > 0 } code ? code : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Termine la connexion : code → jeton → autorisation d'appareil gardée sur ce PC.</summary>
    public static async Task<EpicSession> ConnectAsync(string code, CancellationToken ct)
    {
        var session = await TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code }, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{AccountHost}/public/account/{session.AccountId}/deviceAuth");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await GameHttp.Client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(EpicError(text) ?? Loc.F("Epic a refusé la connexion ({0}).", (int)response.StatusCode));
        using var doc = JsonDocument.Parse(text);
        WriteDevice(new Device(session.AccountId, doc.RootElement.Str("deviceId") ?? "", doc.RootElement.Str("secret") ?? "", session.DisplayName));
        _session = session;
        return session;
    }

    /// <summary>Déconnecte : retire l'autorisation chez Epic (si possible) et l'efface de ce PC.</summary>
    public static async Task DisconnectAsync()
    {
        var device = ReadDevice();
        try
        {
            if (device is not null)
            {
                var session = await SessionAsync(CancellationToken.None);
                using var request = new HttpRequestMessage(HttpMethod.Delete, $"{AccountHost}/public/account/{device.AccountId}/deviceAuth/{device.DeviceId}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                using var _ = await GameHttp.Client.SendAsync(request);
            }
        }
        catch
        {
            // Hors ligne ou déjà retirée : on efface quand même la copie locale.
        }
        _session = null;
        try
        {
            File.Delete(DevicePath);
        }
        catch
        {
        }
    }

    /// <summary>Jeton valide (refait avec l'autorisation d'appareil quand il a expiré).</summary>
    public static async Task<EpicSession> SessionAsync(CancellationToken ct)
    {
        if (_session is { } s && s.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2))
            return s;
        var device = ReadDevice() ?? throw new InvalidOperationException(Loc.T("Connecte ton compte Epic Games."));
        try
        {
            _session = await TokenAsync(new()
            {
                ["grant_type"] = "device_auth",
                ["account_id"] = device.AccountId,
                ["device_id"] = device.DeviceId,
                ["secret"] = device.Secret,
            }, ct);
        }
        catch (EpicAuthException)
        {
            // Autorisation retirée (mot de passe changé, appareils déconnectés…) : il faut se reconnecter.
            try
            {
                File.Delete(DevicePath);
            }
            catch
            {
            }
            throw new InvalidOperationException(Loc.T("Epic a déconnecté l'app : reconnecte ton compte."));
        }
        if (_session.DisplayName != device.Name && _session.DisplayName.Length > 0)
            WriteDevice(device with { Name = _session.DisplayName });
        return _session;
    }

    private sealed class EpicAuthException(string message) : Exception(message);

    private static async Task<EpicSession> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{AccountHost}/oauth/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{ClientId}:{ClientSecret}")));
        request.Content = new FormUrlEncodedContent(form);
        using var response = await GameHttp.Client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
            throw new EpicAuthException(EpicError(text) ?? Loc.T("Connexion Epic refusée."));
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        return new EpicSession(root.Str("account_id") ?? "", root.Str("displayName") ?? "", root.Str("access_token") ?? "",
            DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, root.Int("expires_in"))));
    }

    private static string? EpicError(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Str("errorMessage");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonDocument> SendAsync(HttpMethod method, string url, CancellationToken ct, string? body = null)
    {
        var session = await SessionAsync(ct);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await GameHttp.Client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException(EpicError(text) ?? Loc.T("Ces infos sont privées."));
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException(EpicError(text) ?? Loc.T("Introuvable chez Epic."));
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(EpicError(text) ?? Loc.F("Epic a répondu {0}.", (int)response.StatusCode));
        return JsonDocument.Parse(text);
    }

    // ======================= V-Bucks =======================

    /// <summary>
    /// Solde de V-Bucks (profil common_core) : somme des « Currency:Mtx… » de la plateforme d'achat du compte
    /// (ou partagées), comme dans le jeu.
    /// </summary>
    public static async Task<int> GetVbucksAsync(CancellationToken ct)
    {
        var session = await SessionAsync(ct);
        using var doc = await SendAsync(HttpMethod.Post,
            $"https://fngw-mcp-gc-livefn.ol.epicgames.com/fortnite/api/game/v2/profile/{session.AccountId}/client/QueryProfile?profileId=common_core&rvn=-1",
            ct, "{}");
        var profile = doc.RootElement.Arr("profileChanges").FirstOrDefault().Obj("profile");
        var platform = profile.Obj("stats").Obj("attributes").Str("current_mtx_platform") ?? "EpicPC";
        var items = profile.Obj("items");
        if (items.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(Loc.T("Réponse inattendue d'Epic."));

        int matching = 0, all = 0;
        foreach (var item in items.EnumerateObject())
        {
            var value = item.Value;
            if (value.Str("templateId") is not { } template || !template.StartsWith("Currency:Mtx", StringComparison.OrdinalIgnoreCase))
                continue;
            var quantity = value.Int("quantity");
            all += quantity;
            var itemPlatform = value.Obj("attributes").Str("platform") ?? "Shared";
            if (itemPlatform == "Shared" || itemPlatform == platform)
                matching += quantity;
        }
        return matching > 0 ? matching : all;
    }

    // ======================= Tracker =======================

    /// <summary>Compte Epic par pseudo (null si absent).</summary>
    public static async Task<(string Id, string Name)> FindAccountAsync(string displayName, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, $"{AccountHost}/public/account/displayName/{Uri.EscapeDataString(displayName.Trim())}", ct);
        return (doc.RootElement.Str("id") ?? throw new InvalidOperationException(Loc.T("Aucun compte Epic avec ce pseudo.")),
            doc.RootElement.Str("displayName") ?? displayName.Trim());
    }

    /// <summary>
    /// Stats Battle Royale brutes d'Epic (statsproxy), regroupées par mode. Les clés ressemblent à
    /// br_kills_keyboardmouse_m0_playlist_defaultsolo : on additionne manettes et playlists d'un même mode.
    /// </summary>
    public static async Task<IReadOnlyList<EpicModeStats>> GetStatsAsync(string accountId, DateTimeOffset? since, CancellationToken ct)
    {
        var url = $"https://statsproxy-public-service-live.ol.epicgames.com/statsproxy/api/statsv2/account/{accountId}";
        if (since is { } s)
            url += "?startTime=" + s.ToUnixTimeSeconds();
        using var doc = await SendAsync(HttpMethod.Get, url, ct);
        var stats = doc.RootElement.Obj("stats");
        if (stats.ValueKind != JsonValueKind.Object)
            return [];

        var modes = new Dictionary<string, (int Matches, int Wins, int Top10, int Kills, int Minutes, long Last)>();
        foreach (var p in stats.EnumerateObject())
        {
            var parts = p.Name.Split('_');
            if (parts.Length < 6 || parts[0] != "br" || p.Value.ValueKind != JsonValueKind.Number)
                continue;
            var playlistAt = Array.IndexOf(parts, "playlist");
            if (playlistAt < 0)
                continue;
            var mode = ModeOf(string.Join('_', parts.Skip(playlistAt + 1)));
            var v = p.Value.GetInt64();
            var cur = modes.GetValueOrDefault(mode);
            switch (parts[1])
            {
                case "matchesplayed": cur.Matches += (int)v; break;
                case "placetop1": cur.Wins += (int)v; break;
                case "placetop10" or "placetop6" or "placetop5" or "placetop3": if (parts[1] == TopKey(mode)) cur.Top10 += (int)v; break;
                case "kills": cur.Kills += (int)v; break;
                case "minutesplayed": cur.Minutes += (int)v; break;
                case "lastmodified": cur.Last = Math.Max(cur.Last, v); break;
                default: continue;
            }
            modes[mode] = cur;
        }

        var list = modes
            .Where(m => m.Value.Matches > 0)
            .Select(m => new EpicModeStats(m.Key, m.Value.Matches, m.Value.Wins, m.Value.Top10, m.Value.Kills, m.Value.Minutes,
                m.Value.Last > 0 ? DateTimeOffset.FromUnixTimeSeconds(m.Value.Last) : null))
            .OrderBy(m => Array.IndexOf(ModeOrder, m.Mode) is var i && i < 0 ? 99 : i)
            .ToList();
        if (list.Count > 0)
            list.Insert(0, new EpicModeStats("Toutes", list.Sum(m => m.Matches), list.Sum(m => m.Wins), list.Sum(m => m.Top10),
                list.Sum(m => m.Kills), list.Sum(m => m.Minutes), list.Max(m => m.LastPlayed)));
        return list;
    }

    private static readonly string[] ModeOrder = ["Solo", "Duo", "Trio", "Section", "Modes temporaires"];

    // Top 10 en solo, top 5 en duo, top 3 en trio/section : ce que le jeu affiche pour chaque mode.
    private static string TopKey(string mode) => mode switch
    {
        "Solo" => "placetop10",
        "Duo" => "placetop5",
        _ => "placetop3",
    };

    private static string ModeOf(string playlist)
    {
        if (playlist.Contains("solo"))
            return "Solo";
        if (playlist.Contains("duo"))
            return "Duo";
        if (playlist.Contains("trio"))
            return "Trio";
        if (playlist.Contains("squad"))
            return "Section";
        return "Modes temporaires";
    }

    /// <summary>Rangs classés en cours (une ligne par file : BR, Zéro construction…).</summary>
    public static async Task<IReadOnlyList<EpicRank>> GetRanksAsync(string accountId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        using var doc = await SendAsync(HttpMethod.Get,
            $"https://fn-service-habanero-live-public.ogs.live.on.epicgames.com/api/v1/games/fortnite/trackprogress/{accountId}?endsAfter={Uri.EscapeDataString(now)}", ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        return doc.RootElement.EnumerateArray()
            .Select(t => new EpicRank(t.Str("rankingType") ?? "", t.Int("currentDivision"), t.Int("highestDivision"),
                t.TryGetProperty("promotionProgress", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0,
                t.TryGetProperty("currentPlayerRanking", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : null))
            // Une file jamais jouée revient en « Bronze 1, 0 % » : on ne la montre pas.
            .Where(r => r.RankingType.Length > 0 && (r.Division > 0 || r.HighestDivision > 0 || r.Progress > 0))
            .GroupBy(r => r.RankingType)
            .Select(g => g.First())
            .ToList();
    }
}
