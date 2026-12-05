using System.Text;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>Un ami Riot. Pid = adresse de chat (sert d'identifiant de conversation).</summary>
public sealed record RiotFriend(string Puuid, string Pid, string Name, string Tag, bool IsOnline, string Status, string State);

/// <summary>Un message d'une conversation privée.</summary>
public sealed record RiotMessage(string Author, string Body, DateTimeOffset Time, bool IsMine);

/// <summary>
/// Amis Riot et chat privé, à travers le chat du Riot Client de ce PC (API locale : amis, présences, messages).
/// Il faut le Riot Client ouvert et connecté ; rien n'est gardé sur disque.
/// </summary>
public static class RiotFriendsService
{
    /// <summary>Amis, en ligne d'abord (statut tiré de leur présence Valorant : menus, sélection, en partie).</summary>
    public static async Task<IReadOnlyList<RiotFriend>> FriendsAsync(CancellationToken ct)
    {
        using var friends = await ValorantStoreService.LocalAsync(HttpMethod.Get, "/chat/v4/friends", null, ct);
        using var presences = await ValorantStoreService.LocalAsync(HttpMethod.Get, "/chat/v4/presences", null, ct);
        var online = new Dictionary<string, JsonElement>();
        foreach (var p in presences.RootElement.Arr("presences"))
            if (p.Str("puuid") is { } id && p.Str("state") is { } state && state != "offline")
                online[id] = p.Clone();

        var list = new List<RiotFriend>();
        foreach (var f in friends.RootElement.Arr("friends"))
        {
            if (f.Str("puuid") is not { } puuid || f.Str("pid") is not { } pid)
                continue;
            var isOnline = online.TryGetValue(puuid, out var presence);
            var state = isOnline ? presence.Str("state") ?? "" : "offline";
            list.Add(new RiotFriend(puuid, pid, f.Str("game_name") ?? "?", f.Str("game_tag") ?? "", isOnline,
                isOnline ? Status(presence) : Loc.T("Hors ligne"), state));
        }
        return list.OrderByDescending(f => f.IsOnline).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>« Valorant · en partie » etc. ; la présence Valorant est un JSON en base64 (champ private).</summary>
    private static string Status(JsonElement presence)
    {
        var away = presence.Str("state") is "away" or "dnd" ? " · " + Loc.T("absent") : "";
        if (presence.Str("product") != "valorant")
            return (presence.Str("product") is { Length: > 0 } product ? Loc.F("En ligne ({0})", product) : Loc.T("En ligne")) + away;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(presence.Str("private") ?? "")));
            var loop = doc.RootElement.Str("sessionLoopState")
                       ?? doc.RootElement.Obj("matchPresenceData").Str("sessionLoopState") ?? "";
            return "Valorant · " + loop switch
            {
                "INGAME" => Loc.T("en partie"),
                "PREGAME" => Loc.T("sélection des agents"),
                _ => Loc.T("dans les menus"),
            } + away;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return "Valorant" + away;
        }
    }

    /// <summary>Messages de la conversation privée avec <paramref name="pid"/>, du plus ancien au plus récent.</summary>
    public static async Task<IReadOnlyList<RiotMessage>> MessagesAsync(string pid, string myPuuid, CancellationToken ct)
    {
        using var doc = await ValorantStoreService.LocalAsync(HttpMethod.Get, $"/chat/v6/messages?cid={Uri.EscapeDataString(pid)}", null, ct);
        return doc.RootElement.Arr("messages")
            .Where(m => m.Str("cid") is null || string.Equals(m.Str("cid"), pid, StringComparison.OrdinalIgnoreCase))
            .Select(m => new RiotMessage(m.Str("game_name") ?? "", m.Str("body") ?? "",
                long.TryParse(m.Str("time"), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.MinValue,
                m.Str("puuid") == myPuuid))
            .OrderBy(m => m.Time).TakeLast(60).ToList();
    }

    /// <summary>Envoie un message privé (comme le chat du jeu).</summary>
    public static async Task SendAsync(string pid, string text, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { cid = pid, message = text, type = "chat" });
        using var _ = await ValorantStoreService.LocalAsync(HttpMethod.Post, "/chat/v6/messages", body, ct);
    }

    /// <summary>Puuid du compte connecté dans le Riot Client (pour reconnaître ses propres messages).</summary>
    public static async Task<string?> MyPuuidAsync(CancellationToken ct)
    {
        try
        {
            using var session = await ValorantStoreService.LocalAsync(HttpMethod.Get, "/chat/v1/session", null, ct);
            return session.RootElement.Str("puuid");
        }
        catch (ValorantException)
        {
            return null;
        }
    }
}
