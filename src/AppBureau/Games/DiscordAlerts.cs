using System.Net.Http.Json;
using System.Text.Json;

namespace AppBureau.Games;

/// <summary>
/// MP Discord du bot Track Anything quand un favori arrive en boutique, via le relais Cloudflare
/// (dossier discord-relay du dépôt) : le token du bot reste sur le relais, jamais dans l'app.
/// Liaison : le bot envoie un code en MP, l'app l'échange contre un jeton qui ne sert qu'à écrire à ce compte.
/// </summary>
public static class DiscordAlerts
{
    // shortcut: URL fixe du Worker, à changer ici si le relais est redéployé ailleurs.
    private const string Relay = "https://manage-everything-discord.manageeverything.workers.dev";

    /// <summary>Invitation au serveur Discord Track Anything (le bot n'écrit qu'à ses membres).</summary>
    public const string Invite = "https://discord.gg/u7thkYxHq4";

    public static bool IsLinked => AppSettings.Current.DiscordToken is { Length: > 0 };

    /// <summary>Demande au bot d'envoyer un code en MP à cet ID Discord.</summary>
    public static Task SendCodeAsync(string discordId) => PostAsync("/link", new { discordId });

    /// <summary>Vérifie le code reçu en MP et garde la liaison.</summary>
    public static async Task VerifyAsync(string discordId, string code)
    {
        var reply = await PostAsync("/verify", new { discordId, code = code.Trim() });
        AppSettings.Current.DiscordId = discordId;
        AppSettings.Current.DiscordToken = reply.GetProperty("token").GetString();
        AppSettings.Current.Save();
    }

    public static void Unlink()
    {
        AppSettings.Current.DiscordId = null;
        AppSettings.Current.DiscordToken = null;
        AppSettings.Current.Save();
    }

    /// <summary>MP « favori en boutique » (sans effet si Discord n'est pas lié ; échec ignoré, la bulle Windows suffit).</summary>
    public static Task NotifyAsync(ValorantStorefront store, List<ValorantSkin> hits) => SendAsync(new
    {
        discordId = AppSettings.Current.DiscordId,
        token = AppSettings.Current.DiscordToken,
        player = store.Player,
        levelIds = hits.Select(s => s.Id).ToList(),
    });

    /// <summary>MP « favori Fortnite en boutique » : ids des cosmétiques trackés présents dans les offres (noms lus par le relais).</summary>
    public static Task NotifyFortniteAsync(List<FortniteOffer> hits)
    {
        var favorites = FortniteFavorites.All().Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SendAsync(new
        {
            discordId = AppSettings.Current.DiscordId,
            token = AppSettings.Current.DiscordToken,
            game = "fortnite",
            cosmeticIds = hits.SelectMany(o => o.Items).Select(i => i.Id).Where(favorites.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        });
    }

    private static async Task SendAsync(object body)
    {
        if (!IsLinked)
            return;
        try
        {
            await PostAsync("/notify", body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
        }
    }

    private static async Task<JsonElement> PostAsync(string path, object body)
    {
        using var response = await GameHttp.Client.PostAsJsonAsync(Relay + path, body);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(json.Str("error") ?? Loc.F("Relais Discord : erreur {0}", (int)response.StatusCode));
        return json;
    }
}
