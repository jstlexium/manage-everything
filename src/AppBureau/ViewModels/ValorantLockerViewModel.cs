using System.Collections.ObjectModel;
using AppBureau.Games;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AppBureau.ViewModels;

/// <summary>Un skin du catalogue (vignette du casier) : possédé ou non, favori ou non.</summary>
public sealed class ValorantOwnedSkinItem(ValorantOwnedSkin skin, bool favorite = false, bool tracked = false) : ObservableObject
{
    private bool _favorite = favorite;
    private bool _tracked = tracked;

    public bool IsOwned => Skin.LevelsOwned > 0;
    public double PictureOpacity => IsOwned ? 1 : 0.5;
    public bool IsNotOwned => !IsOwned;

    public bool IsFavorite
    {
        get => _favorite;
        set => SetProperty(ref _favorite, value);
    }

    /// <summary>Dans le skin tracker : signalé dans le Tracker Live quand un allié l'a équipé.</summary>
    public bool IsTracked
    {
        get => _tracked;
        set => SetProperty(ref _tracked, value);
    }

    private ImageSource? _image;
    private ImageSource? _tierIcon;

    public ValorantOwnedSkin Skin { get; } = skin;
    public string Name => Skin.Name;
    public override string ToString() => Name;
    public string WeaponName => Skin.WeaponName;
    public ImageSource? Image => _image ??= GameFormat.Image(Skin.ImageUrl, 360);
    public ImageSource? TierIcon => _tierIcon ??= GameFormat.Image(Skin.TierIcon, 24);
    public bool IsEquipped => Skin.IsEquipped;

    /// <summary>« Niv. 2/4 · 3/4 variantes » (vide pour un skin sans amélioration).</summary>
    public string Progress
    {
        get
        {
            var parts = new List<string>();
            if (!IsOwned)
                return Loc.T("Non possédé");
            if (Skin.LevelsTotal > 1)
                parts.Add(Loc.F("Niv. {0}/{1}", Skin.LevelsOwned, Skin.LevelsTotal));
            if (Skin.ChromasTotal > 1)
                parts.Add(Loc.F("{0}/{1} variantes", Skin.ChromasOwned, Skin.ChromasTotal));
            return string.Join(" · ", parts);
        }
    }

    public Brush Accent => new SolidColorBrush(GameFormat.Hex(Skin.TierColor) ?? Color.FromArgb(255, 0x8B, 0x7C, 0xF6));

    public Brush Glow
    {
        get
        {
            var c = GameFormat.Hex(Skin.TierColor) ?? Color.FromArgb(255, 0x8B, 0x7C, 0xF6);
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x40, c.R, c.G, c.B), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x08, c.R, c.G, c.B), Offset = 1 });
            return brush;
        }
    }
}

/// <summary>Une arme du casier et son skin équipé.</summary>
public sealed class ValorantLoadoutItem(ValorantLoadoutSlot slot, int owned)
{
    private ImageSource? _image;

    public ValorantLoadoutSlot Slot { get; } = slot;
    public string WeaponName => Slot.WeaponName;
    public string SkinName => Slot.IsStandard ? Loc.T("Standard") : Slot.SkinName;
    public override string ToString() => $"{WeaponName} : {SkinName}";
    public ImageSource? Image => _image ??= GameFormat.Image(Slot.ImageUrl, 240);

    /// <summary>Nombre de skins possédés pour cette arme (standard compris).</summary>
    public string OwnedText => Loc.Plural(owned, "{0} skin", "{0} skins");

    public Brush Accent => new SolidColorBrush(GameFormat.Hex(Slot.TierColor) is { } c
        ? Color.FromArgb(0xCC, c.R, c.G, c.B)
        : Color.FromArgb(0x33, 0x80, 0x80, 0x90));
}

/// <summary>Une catégorie du casier (« ARMES DE POING ») et ses armes.</summary>
public sealed record ValorantLoadoutGroup(string Title, IReadOnlyList<ValorantLoadoutItem> Items);

/// <summary>
/// Casier Valorant du compte affiché, comme dans le jeu : les armes par catégorie avec leur skin équipé ;
/// un clic sur une arme montre tous ses skins possédés.
/// Lu à travers le Riot Client (compte connecté), sinon le dernier casier lu de ce compte est affiché.
/// </summary>
public sealed class ValorantLockerViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private ValorantLocker? _locker;
    private List<ValorantOwnedSkinItem> _all = [];
    private string? _puuid;
    private readonly HashSet<string> _fetched = [];
    private bool _isLoading;
    private string _message = "";
    private ValorantWeaponCatalog? _catalog;
    private ValorantLoadoutItem? _weapon;
    private string _countText = "";
    private string _fetchedText = "";
    private ImageSource? _cardImage;
    // Catalogue ouvert : une arme (id) ou tous les skins (null) ; recherche et filtre Tous / Possédés / Favoris.
    private string? _browseTitle;
    private string? _browseWeapon;
    private string _search = "";
    private int _browseFilter;
    private ValorantCosmeticGroup? _cosmetic;
    private string? _cosmeticsPuuid;

    /// <summary>Les 4 colonnes du casier du jeu : armes de poing | PM et fusils à pompe | fusils et mêlée | précision et mitrailleuses.</summary>
    public ObservableCollection<ValorantLoadoutGroup> Column0 { get; } = [];
    public ObservableCollection<ValorantLoadoutGroup> Column1 { get; } = [];
    public ObservableCollection<ValorantLoadoutGroup> Column2 { get; } = [];
    public ObservableCollection<ValorantLoadoutGroup> Column3 { get; } = [];
    private ObservableCollection<ValorantLoadoutGroup>[] Columns => [Column0, Column1, Column2, Column3];

    /// <summary>Skins du catalogue ouvert (filtrés, 150 au plus).</summary>
    public ObservableCollection<ValorantOwnedSkinItem> Skins { get; } = [];

    /// <summary>Cartes, titres, tags, flex possédés (Riot Client connecté sur ce compte).</summary>
    public ObservableCollection<ValorantCosmeticGroup> Cosmetics { get; } = [];
    public ObservableCollection<ValorantCosmetic> CosmeticItems { get; } = [];
    public bool HasCosmetics => Cosmetics.Count > 0;
    public bool IsCosmeticOpen => _cosmetic is not null;
    public string CosmeticTitle => _cosmetic?.Title ?? "";
    public ValorantCosmeticGroup? OpenGroup => _cosmetic;

    public string SearchText
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? ""))
                ApplyBrowse();
        }
    }

    /// <summary>0 Tous, 1 Possédés, 2 Favoris, 3 Skin tracker.</summary>
    public int BrowseFilter
    {
        get => _browseFilter;
        set
        {
            if (value >= 0 && SetProperty(ref _browseFilter, value))
                ApplyBrowse();
        }
    }

    public string FavoritesText => Loc.F("Favoris ({0})", ValorantLoadoutService.Wishlist().Count);
    public string TrackedText => Loc.F("Skin tracker ({0})", ValorantLoadoutService.Tracked().Count);

    /// <summary>Arme dont on regarde les skins (null = vue du casier).</summary>
    public ValorantLoadoutItem? SelectedWeapon
    {
        get => _weapon;
        private set
        {
            if (SetProperty(ref _weapon, value))
            {
                OnPropertyChanged(nameof(IsWeaponOpen));
                OnPropertyChanged(nameof(IsWeaponClosed));
                OnPropertyChanged(nameof(WeaponTitle));
                OnPropertyChanged(nameof(WeaponCount));
            }
        }
    }

    public bool IsWeaponOpen => _browseTitle is not null;
    public bool IsWeaponClosed => _browseTitle is null && _cosmetic is null;
    public string WeaponTitle => _browseTitle ?? "";
    public string WeaponCount => Loc.Plural(Skins.Count, "{0} skin", "{0} skins");

    public bool HasLocker => _locker is not null;
    public bool HasNoLocker => _locker is null;
    public string LevelText => _locker is { AccountLevel: > 0 } l ? Loc.F("Niveau {0}", l.AccountLevel) : "";

    public ImageSource? CardImage
    {
        get => _cardImage;
        private set => SetProperty(ref _cardImage, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => _message.Length > 0;

    /// <summary>« 84 skins » : tous les skins possédés du compte.</summary>
    public string CountText
    {
        get => _countText;
        private set => SetProperty(ref _countText, value);
    }

    public string FetchedText
    {
        get => _fetchedText;
        private set => SetProperty(ref _fetchedText, value);
    }

    /// <summary>Le compte affiché a changé : montre son casier gardé, et le relit s'il est connecté.</summary>
    public void ShowAccount(string? puuid, bool isLive)
    {
        // Déjà affiché, et déjà relu depuis le lancement s'il est connecté.
        if (puuid == _puuid && _locker is not null && (!isLive || _fetched.Contains(puuid)))
            return;
        _cts?.Cancel();
        _puuid = puuid;
        Message = "";
        _ = ShowAsync(puuid is null ? null : ValorantLockerService.Load(puuid));
        // Compte connecté, ou aucun compte connu : on tente le Riot Client (il a peut-être été connecté depuis).
        if (isLive || puuid is null)
            Refresh();
        else if (puuid is not null && _locker is null)
            Message = Loc.T("Connecte ce compte dans le Riot Client pour lire son casier.");
    }

    public void Forget(string puuid)
    {
        ValorantLockerService.Forget(puuid);
        if (puuid == _puuid)
        {
            _puuid = null;
            _ = ShowAsync(null);
        }
    }

    public void Refresh() => _ = LoadAsync();

    public void ShowMessage(string text) => Message = text;

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var locker = await ValorantLockerService.FetchAsync(cts.Token);
            if (cts.IsCancellationRequested)
                return;
            if (_puuid is not null && locker.Puuid != _puuid)
            {
                // Le Riot Client est connecté sur un autre compte que celui affiché.
                Message = Loc.T("Le Riot Client est connecté sur un autre compte : choisis-le dans la liste pour voir son casier.");
                return;
            }
            _puuid = locker.Puuid;
            _fetched.Add(locker.Puuid);
            Message = "";
            await ShowAsync(locker);
            await LoadCosmeticsAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ValorantException ex)
        {
            Message = _locker is not null
                ? Loc.F("Casier enregistré affiché ({0})", ex.Message.TrimEnd('.'))
                : ex.Message;
        }
        catch (Exception ex)
        {
            Message = Loc.F("Casier indisponible : {0}", ex.Message);
        }
        finally
        {
            if (_cts == cts)
                IsLoading = false;
        }
    }

    private async Task ShowAsync(ValorantLocker? locker)
    {
        _locker = locker;
        _all = [];
        CardImage = null;
        var weaponId = _weapon?.Slot.WeaponId;
        var loadout = new List<ValorantLoadoutItem>();
        if (locker is not null)
        {
            var catalog = _catalog = await ValorantWeaponCatalog.GetAsync(Loc.IsEnglish ? "en-US" : "fr-FR", CancellationToken.None);
            if (_locker != locker)
                return;
            _all = ValorantLockerService.OwnedSkins(locker, catalog).Select(s => new ValorantOwnedSkinItem(s)).ToList();
            loadout = ValorantLockerService.Loadout(locker, catalog)
                .Select(slot => new ValorantLoadoutItem(slot, 1 + _all.Count(s => s.Skin.WeaponId == slot.WeaponId)))
                .ToList();
            FetchedText = Loc.F("Lu le {0}", locker.FetchedAt.ToLocalTime().ToString("g", Loc.Culture));
            CountText = Loc.Plural(_all.Count, "{0} skin", "{0} skins");
            if (await catalog.CardImageAsync(locker.PlayerCardId, CancellationToken.None) is { } card && _locker == locker)
                CardImage = GameFormat.Image(card, 900);
        }
        else
        {
            FetchedText = "";
            CountText = "";
        }

        foreach (var column in Columns)
            column.Clear();
        foreach (var group in loadout.GroupBy(w => w.Slot.Category))
            Columns[Column(group.Key)].Add(new ValorantLoadoutGroup(CategoryTitle(group.Key), group.ToList()));

        // Le catalogue ouvert reste ouvert (casier relu après « Équiper », changement de langue).
        if (_cosmetic is not null && locker is not null)
            RaiseViews();
        else if (_browseTitle is not null && locker is not null && (_browseWeapon is null || weaponId is not null))
        {
            if (loadout.FirstOrDefault(w => w.Slot.WeaponId == weaponId) is { } same)
                SelectedWeapon = same;
            ApplyBrowse();
            RaiseViews();
        }
        else
            CloseWeapon();
        // Cosmétiques d'un autre compte : effacés (relus quand ce compte est connecté).
        if (_cosmeticsPuuid != locker?.Puuid)
        {
            Cosmetics.Clear();
            _cosmetic = null;
            OnPropertyChanged(nameof(HasCosmetics));
        }
        foreach (var name in new[] { nameof(HasLocker), nameof(HasNoLocker), nameof(LevelText) })
            OnPropertyChanged(name);
    }

    /// <summary>Clic sur une arme : tous ses skins du jeu, possédés d'abord.</summary>
    public void OpenWeapon(ValorantLoadoutItem weapon)
    {
        SelectedWeapon = weapon;
        Browse(weapon.WeaponName, weapon.Slot.WeaponId, 0);
    }

    /// <summary>Tous les skins du jeu (recherche), filtrés : 0 tous, 2 favoris, 3 skin tracker.</summary>
    public void OpenAll(int filter)
    {
        SelectedWeapon = null;
        Browse(Loc.T("Tous les skins"), null, filter);
    }

    public void OpenAllSkins() => OpenAll(0);
    public void OpenFavorites() => OpenAll(2);
    public void OpenTracked() => OpenAll(3);

    private void Browse(string title, string? weaponId, int filter)
    {
        _cosmetic = null;
        _browseTitle = title;
        _browseWeapon = weaponId;
        _search = "";
        _browseFilter = filter;
        foreach (var name in new[] { nameof(SearchText), nameof(BrowseFilter), nameof(IsCosmeticOpen) })
            OnPropertyChanged(name);
        ApplyBrowse();
        RaiseViews();
    }

    private void ApplyBrowse()
    {
        Skins.Clear();
        if (_browseTitle is null || _catalog is null || _locker is null)
            return;
        var owned = _all.ToDictionary(s => s.Skin.SkinId, StringComparer.OrdinalIgnoreCase);
        var wish = ValorantLoadoutService.Wishlist();
        var tracked = ValorantLoadoutService.Tracked();
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<ValorantOwnedSkinItem>();
        foreach (var skin in _catalog.Skins)
        {
            if (_browseWeapon is not null && !string.Equals(skin.WeaponId, _browseWeapon, StringComparison.OrdinalIgnoreCase)
                || _catalog.IsRandom(skin.Id) || skin.Image is null
                || !words.All(w => skin.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                continue;
            ValorantOwnedSkinItem item;
            if (owned.TryGetValue(skin.Id, out var mine))
                item = new ValorantOwnedSkinItem(mine.Skin, wish.Contains(skin.Id), tracked.Contains(skin.Id));
            else if (string.Equals(_catalog.Weapon(skin.WeaponId).DefaultSkinId, skin.Id, StringComparison.OrdinalIgnoreCase)
                     && ValorantLockerService.StandardSkin(_locker, _catalog, skin.WeaponId) is { } standard)
                item = new ValorantOwnedSkinItem(standard, wish.Contains(skin.Id), tracked.Contains(skin.Id));
            else
            {
                var weapon = _catalog.Weapon(skin.WeaponId);
                var tier = _catalog.Tier(skin.TierId);
                item = new ValorantOwnedSkinItem(new ValorantOwnedSkin(skin.Id, skin.Name, skin.WeaponId, weapon.Name, weapon.Order, skin.Image,
                    tier.Icon, tier.Color, tier.Rank, 0, skin.Levels.Count, 0, Math.Max(1, skin.Chromas.Count), false,
                    skin.Levels.FirstOrDefault()), wish.Contains(skin.Id), tracked.Contains(skin.Id));
            }
            if (_browseFilter == 1 && !item.IsOwned || _browseFilter == 2 && !item.IsFavorite || _browseFilter == 3 && !item.IsTracked)
                continue;
            list.Add(item);
        }
        // 150 vignettes au plus : la recherche affine (tous les skins = plus de 2 000).
        foreach (var s in list.OrderByDescending(s => s.IsEquipped).ThenByDescending(s => s.IsOwned).ThenBy(s => s.Skin.WeaponOrder)
                     .ThenByDescending(s => s.Skin.TierRank).ThenBy(s => s.Name).Take(150))
            Skins.Add(s);
        OnPropertyChanged(nameof(WeaponCount));
    }

    public void CloseWeapon()
    {
        SelectedWeapon = null;
        _browseTitle = null;
        _cosmetic = null;
        Skins.Clear();
        CosmeticItems.Clear();
        RaiseViews();
    }

    private void RaiseViews()
    {
        foreach (var name in new[] { nameof(IsWeaponOpen), nameof(IsWeaponClosed), nameof(WeaponTitle), nameof(WeaponCount),
                     nameof(IsCosmeticOpen), nameof(CosmeticTitle), nameof(FavoritesText), nameof(TrackedText) })
            OnPropertyChanged(name);
    }

    /// <summary>Ajoute ou retire un skin des favoris (liste de souhaits).</summary>
    public void ToggleFavorite(ValorantOwnedSkinItem item)
    {
        item.IsFavorite = ValorantLoadoutService.ToggleWish(item.Skin.SkinId);
        OnPropertyChanged(nameof(FavoritesText));
        if (_browseFilter == 2)
            ApplyBrowse();
    }

    /// <summary>Ajoute ou retire un skin du skin tracker.</summary>
    public void ToggleTracked(ValorantOwnedSkinItem item)
    {
        item.IsTracked = ValorantLoadoutService.ToggleTracked(item.Skin.SkinId);
        OnPropertyChanged(nameof(TrackedText));
        if (_browseFilter == 3)
            ApplyBrowse();
    }

    /// <summary>Variantes possédées d'un skin possédé : (id, nom) ; la 1re est la version de base.</summary>
    public List<(string Id, string Name)> OwnedChromas(ValorantOwnedSkinItem item)
    {
        if (_catalog?.Skin(item.Skin.SkinId) is not { } skin || _locker is null || !item.IsOwned)
            return [];
        var chromas = _locker.OwnedChromas.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return skin.Chromas.Where((c, i) => i == 0 || chromas.Contains(c)).Select(c => (c, _catalog.ChromaName(c))).ToList();
    }

    /// <summary>Équipe un skin possédé (niveau le plus haut possédé, variante donnée) puis relit le casier.</summary>
    public async Task<string?> EquipAsync(ValorantOwnedSkinItem item, string chromaId)
    {
        if (_catalog?.Skin(item.Skin.SkinId) is not { } skin || _locker is null)
            return Loc.T("Skin inconnu");
        var levels = _locker.OwnedLevels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var level = skin.Levels.LastOrDefault(levels.Contains) ?? skin.Levels.FirstOrDefault() ?? "";
        try
        {
            await ValorantLoadoutService.EquipSkinAsync(skin.WeaponId, skin.Id, level, chromaId, CancellationToken.None);
            Refresh();
            return null;
        }
        catch (ValorantException ex)
        {
            return ex.Message;
        }
    }

    // ---- Cosmétiques : cartes, titres, tags, flex ----

    public void OpenCosmetic(ValorantCosmeticGroup group)
    {
        SelectedWeapon = null;
        _browseTitle = null;
        _cosmetic = group;
        CosmeticItems.Clear();
        foreach (var item in group.Items)
            CosmeticItems.Add(item);
        RaiseViews();
    }

    /// <summary>Équipe une carte, un titre, ou un tag / flex à l'emplacement donné ; puis relit les cosmétiques.</summary>
    public async Task<string?> EquipCosmeticAsync(ValorantCosmetic item, int slot)
    {
        if (_cosmetic is not { } group)
            return null;
        try
        {
            await ValorantLoadoutService.EquipCosmeticAsync(group, item.Id, slot, CancellationToken.None);
            Refresh();
            return null;
        }
        catch (ValorantException ex)
        {
            return ex.Message;
        }
    }

    private async Task LoadCosmeticsAsync(CancellationToken ct)
    {
        try
        {
            var (puuid, groups) = await ValorantLoadoutService.CosmeticsAsync(Loc.IsEnglish ? "en-US" : "fr-FR", ct);
            if (ct.IsCancellationRequested || puuid != _puuid)
                return;
            _cosmeticsPuuid = puuid;
            Cosmetics.Clear();
            foreach (var g in groups)
                Cosmetics.Add(g);
            // Liste ouverte : relue avec le nouvel objet équipé.
            if (_cosmetic is not null && groups.FirstOrDefault(g => g.Kind == _cosmetic.Kind) is { } same)
                OpenCosmetic(same);
            OnPropertyChanged(nameof(HasCosmetics));
        }
        catch (Exception ex) when (ex is ValorantException or System.Text.Json.JsonException or HttpRequestException)
        {
        }
    }

    // Colonne du casier du jeu pour chaque catégorie.
    private static int Column(string category) => category switch
    {
        "Sidearm" => 0,
        "SMG" or "Shotgun" => 1,
        "Rifle" or "Melee" => 2,
        _ => 3,
    };

    private static string CategoryTitle(string category) => category switch
    {
        "Sidearm" => Loc.T("ARMES DE POING"),
        "SMG" => Loc.T("PISTOLETS-MITRAILLEURS"),
        "Shotgun" => Loc.T("FUSILS À POMPE"),
        "Rifle" => Loc.T("FUSILS"),
        "Sniper" => Loc.T("FUSILS DE PRÉCISION"),
        "Heavy" => Loc.T("MITRAILLEUSES"),
        "Melee" => Loc.T("MÊLÉE"),
        _ => category.ToUpper(Loc.Culture),
    };

    public void Dispose() => _cts?.Cancel();
}
