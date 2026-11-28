namespace AppBureau.Games;

/// <summary>
/// Une bannière de jeu gacha : vedettes du rang le plus haut (une seule, sauf les rediffusions de ZZZ),
/// vedettes du rang en dessous, dates, version.
/// </summary>
public sealed record GachaBanner(
    string Page, string Title, bool IsWeapon, string Version, DateTimeOffset Start, DateTimeOffset End, string? ImageUrl,
    IReadOnlyList<string> Featured, IReadOnlyList<string?> FeaturedIcons, IReadOnlyList<string> FourStars, IReadOnlyList<string?> FourStarIcons);

/// <summary>Une version du jeu (3.8 « Lilies in a Dying Dream »), et la suivante si elle est annoncée.</summary>
public sealed record GachaVersion(string Number, string Title, DateTimeOffset Start, DateTimeOffset End, string? Next, string? ImageUrl);

/// <summary>Bannières en cours et à venir, telles que lues sur le wiki.</summary>
public sealed record GachaSchedule(DateTimeOffset FetchedAt, GachaVersion? Version, IReadOnlyList<GachaBanner> Banners);

/// <summary>
/// Ce qui change d'un jeu gacha à l'autre : source des bannières, rangs, noms, recherche des vidéos.
/// Les textes sont des clés <see cref="Loc"/> (français).
/// </summary>
public sealed record GachaGame(
    string Name, string TopRank, string LowRank, string CharacterKind, string WeaponKind,
    Func<GachaSchedule?> LoadCached, Func<CancellationToken, Task<GachaSchedule>> FetchAsync, Func<string, string> Show,
    Func<string, bool, string> ShowcaseQuery, string Credits, string NotAnnounced, string Source)
{
    public static readonly GachaGame Wuwa = new(
        "Wuthering Waves", "5★", "4★", "Personnage", "Arme",
        WuwaBannerService.LoadCached, WuwaBannerService.FetchAsync, WuwaNames.Show,
        (n, weapon) => weapon ? $"Wuthering Waves {n} weapon showcase" : $"Wuthering Waves Resonator Showcase {n}",
        "Présentations : vidéos YouTube (celles de Kuro Games quand elles existent). Bannières : wiki Wuthering Waves (Fandom).",
        "Pas encore annoncées : les bannières suivantes apparaissent ici dès que Kuro Games les dévoile (souvent au livestream de la version).",
        "Bannières lues sur le wiki communautaire de Wuthering Waves (Fandom), relu toutes les heures ; heures du serveur Europe. Clique sur une bannière pour la présentation vidéo de ses vedettes.");

    // shortcut: noms ZZZ laissés en anglais (pas de table française comme WuwaNames.Fr.cs) ; en ajouter une si besoin.
    public static readonly GachaGame Zzz = new(
        "Zenless Zone Zero", "S", "A", "Agent", "W-Engine",
        ZzzBannerService.LoadCached, ZzzBannerService.FetchAsync, n => n,
        (n, weapon) => weapon ? $"Zenless Zone Zero {n} W-Engine showcase" : $"Zenless Zone Zero Agent Showcase {n}",
        "Présentations : vidéos YouTube (celles de HoYoverse quand elles existent). Bannières : wiki Zenless Zone Zero (Fandom).",
        "Pas encore annoncées : les bannières suivantes apparaissent ici dès que HoYoverse les dévoile (souvent au programme spécial de la version).",
        "Bannières lues sur le wiki communautaire de Zenless Zone Zero (Fandom), relu toutes les heures ; heures du serveur Europe. Clique sur une bannière pour la présentation vidéo de ses vedettes.");
}
