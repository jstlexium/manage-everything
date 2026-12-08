using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Numerics;
using AppBureau.Apps;
using AppBureau.Games;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace AppBureau.Pages;

/// <summary>
/// Page Jeux : liste des jeux à gauche (comme le mélangeur), contenu du jeu choisi à droite.
/// Fortnite : boutique du jour (clic = fiche avec vidéo) et Sauver le monde. Valorant : boutique personnelle.
/// </summary>
public sealed partial class GamesPage : Page, INotifyPropertyChanged
{
    // Jeu affiché en dernier (retrouvé en revenant sur la page, ou après un changement de langue).
    private static string _lastGame = "fortnite";

    private readonly GameEntry _fortniteEntry = new("fortnite", "Fortnite", "");
    private readonly GameEntry _valorantEntry = new("valorant", "Valorant", "");
    private readonly GameEntry _wuwaEntry = new("wuwa", "Wuthering Waves", "");
    private readonly GameEntry _zzzEntry = new("zzz", "Zenless Zone Zero", "");
    private object? _detail;
    private CancellationTokenSource? _previewCts;
    private static readonly Microsoft.UI.Xaml.Media.Imaging.BitmapImage VpIcon =
        new(new Uri("https://media.valorant-api.com/currencies/85ad13f7-3d1b-5128-9eb2-7cd8ee0b5741/displayicon.png"));
    private string? _detailVideo;

    public GamesPage()
    {
        Fortnite = new FortniteViewModel();
        FortniteTracker = new FortniteTrackerViewModel();
        Valorant = new ValorantViewModel();
        Locker = new ValorantLockerViewModel();
        Wuwa = new GachaViewModel(GachaGame.Wuwa);
        Zzz = new GachaViewModel(GachaGame.Zzz);
        Games = [_fortniteEntry, _valorantEntry, _wuwaEntry, _zzzEntry];
        InitializeComponent();

        AccountPicker.ViewModel = Valorant;
        Fortnite.SectionsChanged += UpdateShopSource;
        Fortnite.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FortniteViewModel.Summary))
                _fortniteEntry.Subtitle = Fortnite.Summary;
        };
        foreach (var (gacha, entry) in new[] { (Wuwa, _wuwaEntry), (Zzz, _zzzEntry) })
            gacha.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GachaViewModel.Summary))
                    entry.Subtitle = gacha.Summary;
            };
        Valorant.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ValorantViewModel.Summary))
                _valorantEntry.Subtitle = Valorant.Summary;
            // Marché nocturne fermé (ou autre compte) pendant qu'on le regarde : retour à la boutique.
            else if (e.PropertyName == nameof(ValorantViewModel.HasNightMarket) && !Valorant.HasNightMarket && _valorantTab == "night")
                ValorantSections.SelectedItem = ValorantSections.Items[0];
            else if (e.PropertyName == nameof(ValorantViewModel.SelectedAccount) && _valorantTab == "locker")
                ShowLockerAccount();
            else if (e.PropertyName == nameof(ValorantViewModel.SelectedAccount) && _valorantTab == "career")
                CareerView.Career.ShowAccount(Valorant.SelectedAccount?.Puuid);

            // Liste des comptes relue (SelectedAccount est remis après) : « Oublier » efface aussi la carrière gardée.
            if (e.PropertyName == nameof(ValorantViewModel.SelectedAccount) && Valorant.Accounts.Count > 0)
                ValorantCareerService.Prune(Valorant.Accounts.Select(a => a.Puuid));
        };

        LiveView.Live.TrackRequested += ShowTracker;
        CareerView.TrackRequested += ShowTracker;
        TrackerView.TrackRequested += ShowTracker;

        Loaded += OnLoaded;
        Loaded += (_, _) => DiscordHint.Visibility = FortniteDiscordHint.Visibility = DiscordAlerts.IsLinked ? Visibility.Collapsed : Visibility.Visible;
        Unloaded += (_, _) =>
        {
            CloseItem();
            Fortnite.Dispose();
            FortniteTracker.Dispose();
            Valorant.Dispose();
            Locker.Dispose();
            Wuwa.Dispose();
            Zzz.Dispose();
            CareerView.Career.Cancel();
            TrackerView.Career.Cancel();
            LiveView.Live.SetActive(false);
            VideoView.Close();
        };
    }

    public FortniteViewModel Fortnite { get; }
    public ValorantViewModel Valorant { get; }

    public FortniteTrackerViewModel FortniteTracker { get; }
    public ValorantLockerViewModel Locker { get; }
    public GachaViewModel Wuwa { get; }
    public GachaViewModel Zzz { get; }

    /// <summary>Jeu gacha montré dans le panneau commun (Wuthering Waves ou ZZZ).</summary>
    public GachaViewModel Gacha => _lastGame == "zzz" ? Zzz : Wuwa;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<GameEntry> Games { get; }

    // Le menu latéral (Jeux) passe la clé du jeu ; null (changement de langue) garde le dernier.
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        if (e.Parameter is string game)
            _lastGame = game;
        base.OnNavigatedTo(e);
    }

    /// <summary>Affiche un autre jeu sans recharger la page (clic dans le menu latéral).</summary>
    public void ShowGame(string key) =>
        GameList.SelectedItem = Games.FirstOrDefault(g => g.Key == key) ?? Games[0];

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        GameList.SelectedItem = Games.FirstOrDefault(g => g.Key == _lastGame) ?? Games[0];

        // Tous les jeux se chargent : la liste montre l'état de chacun (rotation, Riot Client, bannière…).
        Fortnite.Start();
        Valorant.Start();
        Wuwa.Start();
        Zzz.Start();

        if (GameInstalls.FortniteExe() is { } fortnite)
            _fortniteEntry.Icon = await IconLoader.LoadAsync(fortnite);
        if (GameInstalls.ValorantExe() is { } valorant)
            _valorantEntry.Icon = await IconLoader.LoadAsync(valorant);
        if (GameInstalls.WuwaExe() is { } wuwa)
            _wuwaEntry.Icon = await IconLoader.LoadAsync(wuwa);
        if (GameInstalls.ZzzExe() is { } zzz)
            _zzzEntry.Icon = await IconLoader.LoadAsync(zzz);
    }

    // ======================= Jeux =======================

    private void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GameList.SelectedItem is not GameEntry game)
        {
            // Pas de « rien de sélectionné » : on revient au jeu affiché.
            if (e.RemovedItems.FirstOrDefault() is GameEntry previous)
                GameList.SelectedItem = previous;
            return;
        }

        _lastGame = game.Key;
        GameTitle.Text = game.Name;
        // Le tracker live ne suit la partie que tant que son onglet est affiché.
        LiveView.Live.SetActive(game == _valorantEntry && _valorantTab == "live");
        FortnitePanel.Visibility = game == _fortniteEntry ? Visibility.Visible : Visibility.Collapsed;
        ValorantPanel.Visibility = game == _valorantEntry ? Visibility.Visible : Visibility.Collapsed;
        GachaPanel.Visibility = game == _wuwaEntry || game == _zzzEntry ? Visibility.Visible : Visibility.Collapsed;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Gacha)));
        FortniteVbucks.Visibility = FortnitePanel.Visibility;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGame is "wuwa" or "zzz")
            Gacha.Refresh();
        else if (_lastGame == "valorant" && _valorantTab == "locker")
            Locker.Refresh();
        else if (_lastGame == "valorant" && _valorantTab == "career")
            CareerView.Career.Refresh();
        else if (_lastGame == "valorant" && _valorantTab == "live")
            LiveView.Live.Refresh();
        else if (_lastGame == "valorant" && _valorantTab == "tracker")
        {
            if (TrackerView.Visibility == Visibility.Visible)
                TrackerView.Career.Refresh();
        }
        else if (_lastGame == "valorant")
            Valorant.Refresh();
        else if (FortniteAccountPanel.Visibility == Visibility.Visible)
            FortniteTracker.Refresh();
        else
            Fortnite.Refresh();
    }

    // ======================= Onglets Valorant =======================

    // Onglet Valorant affiché (Tag du SelectorBarItem : store, locker…).
    private string _valorantTab = "store";

    private void ValorantSections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ShowValorantTab(sender.SelectedItem?.Tag as string ?? "store");

    private void ShowValorantTab(string tag)
    {
        _valorantTab = tag;
        StorePanel.Visibility = tag == "store" ? Visibility.Visible : Visibility.Collapsed;
        NightPanel.Visibility = tag == "night" ? Visibility.Visible : Visibility.Collapsed;
        LockerPanel.Visibility = tag == "locker" ? Visibility.Visible : Visibility.Collapsed;
        CareerView.Visibility = tag == "career" ? Visibility.Visible : Visibility.Collapsed;
        LiveView.Visibility = tag == "live" ? Visibility.Visible : Visibility.Collapsed;
        TrackerPanel.Visibility = tag == "tracker" ? Visibility.Visible : Visibility.Collapsed;
        LiveView.Live.SetActive(tag == "live");
        if (tag == "locker")
            ShowLockerAccount();
        else if (tag == "career")
        {
            CareerView.Career.ShowAccount(Valorant.SelectedAccount?.Puuid);
            CareerView.Career.Start(Valorant.SelectedAccount?.Puuid);
        }
    }

    /// <summary>Boutique → catalogue du casier (favoris, sinon tous les skins) pour choisir les skins à tracker.</summary>
    private void ValorantTrackSkin_Click(object sender, RoutedEventArgs e)
    {
        ValorantSections.SelectedItem = ValorantSections.Items.First(i => i.Tag as string == "locker");
        Locker.OpenFavorites();
    }

    private void DiscordHint_Click(object sender, RoutedEventArgs e) => MainWindow.Instance?.Select("Settings");

    // ---- Tracker : carrière d'un joueur cherché par son Riot ID ----

    private const string TrackerNote = "Joueurs de ta région seulement. Le casier d'un autre joueur n'est pas lisible : Riot le refuse (ses skins équipés se voient dans Tracker Live, en partie avec lui).";

    private void TrackerSearch_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            TrackerSearch_Click(sender, e);
    }

    private async void TrackerSearch_Click(object sender, RoutedEventArgs e)
    {
        TrackerStatus.Text = Loc.T("Recherche…");
        try
        {
            if (await ValorantCareerService.LookupAsync(TrackerSearch.Text, CancellationToken.None) is not { } found)
            {
                TrackerStatus.Text = Loc.T("Joueur introuvable. Écris son Riot ID complet : Pseudo#TAG.");
                return;
            }
            ShowTracker(found.Puuid, found.Player);
        }
        catch (ValorantException ex)
        {
            TrackerStatus.Text = ex.Message;
        }
    }

    /// <summary>Carrière d'un joueur dans l'onglet Tracker (recherche, ou clic sur un nom dans Tracker Live).</summary>
    private void ShowTracker(string puuid, string player)
    {
        if (_valorantTab != "tracker")
            ValorantSections.SelectedItem = ValorantSections.Items.First(i => i.Tag as string == "tracker");
        TrackerSearch.Text = player;
        TrackerStatus.Text = Loc.T(TrackerNote);
        TrackerView.Visibility = Visibility.Visible;
        TrackerView.Career.Track(puuid, player);
    }

    /// <summary>Le casier suit le compte choisi dans la liste (relu s'il est connecté).</summary>
    private void ShowLockerAccount() =>
        Locker.ShowAccount(Valorant.SelectedAccount?.Puuid, Valorant.SelectedAccount?.IsLive == true);

    // ======================= Fortnite =======================

    private void UpdateShopSource()
    {
        ShopSource.Source = Fortnite.Sections;
        ShopGrid.ItemsSource = ShopSource.View;
    }

    private void FortniteSections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = sender.Items.IndexOf(sender.SelectedItem);
        var shop = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        StwPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        FortniteAccountPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        ShopGrid.Visibility = shop;
        ShopSearch.Visibility = shop;
        ShopKind.Visibility = shop;
        ShopStatus.Visibility = shop;
        ShopCountdown.Visibility = shop;
        ShopEmpty.Opacity = index == 0 ? 1 : 0;
        if (index == 2)
            FortniteTracker.Start();
    }

    private void TrackerPlayer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            FortniteTracker.Search();
    }

    private async void ConnectEpic_Click(object sender, RoutedEventArgs e)
    {
        if (await Controls.EpicLogin.ShowAsync(XamlRoot) is { } code)
            await FortniteTracker.ConnectAsync(code);
    }
    private async void OpenFortniteDb_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("https://fortnitedb.com/"));

    // ======================= Fiche d'un objet =======================

    /// <summary>« Tracker un skin » : recherche dans tous les cosmétiques (vide = favoris actuels), étoile = favori.</summary>
    private async void FortniteTrackSkin_Click(object sender, RoutedEventArgs e)
    {
        var list = new StackPanel { Spacing = 4 };
        var status = new TextBlock { FontSize = 12, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AppTextTertiaryBrush"] };
        var search = new AutoSuggestBox { PlaceholderText = Loc.T("Rechercher un cosmétique (Entrée)"), QueryIcon = new SymbolIcon(Symbol.Find) };
        CancellationTokenSource? cts = null;

        void Show(IEnumerable<FortniteFavorite> items)
        {
            list.Children.Clear();
            foreach (var f in items)
            {
                var star = new FontIcon { FontSize = 16 };
                void Paint()
                {
                    var on = FortniteFavorites.Contains(f.Id);
                    star.Glyph = on ? "" : "";
                    star.Foreground = on ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xF5, 0xD2, 0x7A))
                        : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AppTextSecondaryBrush"];
                }
                Paint();
                var button = new Button { Content = star, Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(button, Loc.T("Favori"));
                button.Click += (_, _) => { FortniteFavorites.Toggle(f); Paint(); Fortnite.RefreshFavorites(); };

                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new Image { Source = GameFormat.Image(f.Icon, 48), Width = 44, Height = 44 });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = f.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = f.Type, FontSize = 12, Foreground = status.Foreground });
                Grid.SetColumn(text, 1);
                Grid.SetColumn(button, 2);
                row.Children.Add(text);
                row.Children.Add(button);
                list.Children.Add(row);
            }
        }

        void ShowFavorites()
        {
            var favorites = FortniteFavorites.All();
            status.Text = favorites.Count == 0
                ? Loc.T("Aucun favori : cherche un skin, puis touche l'étoile.")
                : Loc.T("Tes favoris (signalés quand ils reviennent dans la boutique) :");
            Show(favorites);
        }

        search.QuerySubmitted += async (_, args) =>
        {
            cts?.Cancel();
            var query = args.QueryText.Trim();
            if (query.Length == 0)
            {
                ShowFavorites();
                return;
            }
            var mine = cts = new CancellationTokenSource();
            status.Text = Loc.T("Recherche…");
            try
            {
                var found = await FortniteFavorites.SearchAsync(query, Loc.IsEnglish ? "en" : "fr", mine.Token);
                if (mine.IsCancellationRequested)
                    return;
                status.Text = found.Count == 0 ? Loc.T("Aucun cosmétique trouvé.") : Loc.Plural(found.Count, "{0} résultat", "{0} résultats");
                Show(found);
            }
            catch (Exception ex) when (!mine.IsCancellationRequested)
            {
                status.Text = Loc.F("Recherche impossible : {0}", ex.Message);
            }
            catch (OperationCanceledException)
            {
            }
        };
        search.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && search.Text.Length == 0)
                ShowFavorites();
        };
        ShowFavorites();

        var content = new StackPanel { Spacing = 10, Width = 440 };
        content.Children.Add(search);
        content.Children.Add(status);
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420 });
        await new ContentDialog
        {
            RequestedTheme = AppTheme.Current,
            XamlRoot = XamlRoot,
            Title = Loc.T("Tracker un skin"),
            Content = content,
            CloseButtonText = Loc.T("Fermer"),
        }.ShowAsync();
        cts?.Cancel();
        Fortnite.RefreshFavorites();
    }

    private void ShopGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ShopOfferItem item)
            OpenItem(item);
    }

    private void OpenItem(ShopOfferItem item)
    {
        _detail = item;
        var offer = item.Offer;

        DetailName.Text = offer.Name;
        DetailType.Text = string.Join(" · ", new[] { item.Type, offer.RarityText }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        DetailPrice.Text = item.PriceText;
        DetailVbuck.Source = item.VbuckIcon;
        DetailRegularPrice.Text = item.RegularPriceText;
        DetailRegularPrice.Visibility = item.HasDiscount ? Visibility.Visible : Visibility.Collapsed;
        SetText(DetailDescription, offer.Description);
        SetText(DetailSet, offer.SetText);
        SetText(DetailIntro, offer.IntroText);
        MediaArea.Background = item.Background;

        var contents = offer.Items.Count > 1 ? offer.Items.Select(i => new FortniteContentItem(i)).ToList() : [];
        ContentList.ItemsSource = contents;
        ContentList.Visibility = Visibility.Visible;
        VariantList.Visibility = Visibility.Collapsed;
        ContentTitle.Text = Loc.T("CONTENU");
        ContentPanel.Visibility = contents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ContentColumn.Width = new GridLength(contents.Count > 0 ? 260 : 0);

        SetLockerActions(item);
        ItemOverlay.Visibility = Visibility.Visible;
        LayoutItemCard();
        ShowMedia(offer.VideoId, item.Image);
    }

    private async void ShowMedia(string? videoId, Microsoft.UI.Xaml.Media.ImageSource? image)
    {
        _detailVideo = videoId;
        YouTubeLink.Visibility = videoId is null ? Visibility.Collapsed : Visibility.Visible;
        if (videoId is null)
        {
            ShowcasePlayer.Stop(VideoView);
            VideoView.Visibility = Visibility.Collapsed;
            ImageArea.Visibility = Visibility.Visible;
            DetailImage.Source = image;
            return;
        }

        ImageArea.Visibility = Visibility.Collapsed;
        VideoView.Visibility = Visibility.Visible;
        try
        {
            await ShowcasePlayer.PlayAsync(VideoView, videoId);
        }
        catch (Exception)
        {
            // WebView2 indisponible : l'image reste, le lien YouTube aussi.
            VideoView.Visibility = Visibility.Collapsed;
            ImageArea.Visibility = Visibility.Visible;
            DetailImage.Source = image;
        }
    }

    // ---- Fiche Valorant : skin (niveaux et variantes, avec leurs vidéos) ou pack (son contenu) ----

    private void SkinTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ValorantSkinItem item)
            OpenValorant(item, item.Name, Loc.T("Skin"), item.PriceText, item.HasDiscount ? item.BasePriceText : null, item.Image, item.Glow);
    }

    /// <summary>Retourne une carte du marché nocturne : la tuile du skin apparaît en pivotant.</summary>
    private void NightCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ValorantSkinItem item, Parent: Grid cell } back)
            return;
        var front = cell.Children[0];
        var center = new Vector3((float)back.ActualWidth / 2, (float)back.ActualHeight / 2, 0);
        Valorant.Reveal(item);
        var visual = ElementCompositionPreview.GetElementVisual(front);
        visual.CenterPoint = center;
        var flip = visual.Compositor.CreateVector3KeyFrameAnimation();
        flip.InsertKeyFrame(0, new Vector3(0, 1, 1));
        flip.InsertKeyFrame(1, Vector3.One);
        flip.Duration = TimeSpan.FromMilliseconds(380);
        visual.StartAnimation("Scale", flip);
    }

    /// <summary>Clic sur un skin du casier : même fiche que la boutique (niveaux, variantes, vidéos), sans prix.</summary>
    private void LockerSkin_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ValorantOwnedSkinItem item)
            OpenValorant(item, item.Name, string.Join(" · ", new[] { item.WeaponName, item.IsEquipped ? Loc.T("Équipé") : item.IsOwned ? Loc.T("Possédé") : Loc.T("Non possédé") }),
                "", null, item.Image, item.Glow);
    }

    // ---- Fiche Wuthering Waves ou ZZZ : présentation des vedettes (personnage ou arme), du plus haut rang au plus bas ----

    private void GachaBanner_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GachaBannerItem item)
            OpenGacha(item);
    }

    private async void OpenGacha(GachaBannerItem item)
    {
        _detail = item;
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        var banner = item.Banner;
        var game = item.Game;

        DetailName.Text = item.Featured;
        DetailType.Text = $"{item.KindText} {game.TopRank} · {item.Title}";
        DetailPrice.Text = "";
        DetailVbuck.Source = null;
        DetailRegularPrice.Visibility = Visibility.Collapsed;
        SetText(DetailDescription, Loc.F("Version {0} · {1}", banner.Version, item.DatesText));
        SetText(DetailSet, item.FourStarText);
        SetText(DetailIntro, Loc.T(game.Credits));
        MediaArea.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black);
        YouTubeLink.Visibility = Visibility.Collapsed;

        ContentList.Visibility = Visibility.Collapsed;
        VariantList.ItemsSource = null;
        VariantList.Visibility = Visibility.Visible;
        ContentPanel.Visibility = Visibility.Visible;
        ContentColumn.Width = new GridLength(280);
        ContentTitle.Text = Loc.T("EN VEDETTE");
        VariantLoading.IsActive = true;

        SetLockerActions(item);
        ItemOverlay.Visibility = Visibility.Visible;
        LayoutItemCard();
        ShowClip(null, item.Image);

        try
        {
            // Une recherche par vedette, en parallèle (gardées en mémoire : rouvrir la fiche est immédiat).
            var names = banner.Featured.Concat(banner.FourStars).ToList();
            var icons = banner.FeaturedIcons.Concat(banner.FourStarIcons).ToList();
            var videos = await Task.WhenAll(names.Select(n => YouTubeSearch.FirstVideoAsync(
                game.ShowcaseQuery(n, banner.IsWeapon), game.Name, cts.Token)));
            if (cts.IsCancellationRequested)
                return;
            // Recherche YouTube avec le nom anglais (celui des vidéos), affichage dans la langue de l'app.
            var rows = names.Select((n, i) => new ValorantVariantItem(game.Show(n),
                (i < banner.Featured.Count ? game.TopRank : game.LowRank) + (videos[i] is null ? "" : " · " + Loc.T("Vidéo YouTube")),
                icons.ElementAtOrDefault(i), null, null, null, videos[i])).ToList();
            VariantList.ItemsSource = rows;
            if (rows.FirstOrDefault(r => r.HasVideo) is { } first)
            {
                VariantList.SelectedItem = first;
                PlayRow(first, item.Image);
            }
            else
            {
                SetText(DetailIntro, Loc.T("Aucune vidéo de présentation trouvée sur YouTube."));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_previewCts == cts)
                VariantLoading.IsActive = false;
        }
    }

    // ---- Casier : équiper un skin, favoris, cosmétiques ----

    private void SetLockerActions(object item)
    {
        if (item is not ValorantOwnedSkinItem skin)
        {
            LockerActions.Visibility = Visibility.Collapsed;
            return;
        }
        LockerActions.Visibility = Visibility.Visible;
        EquipButton.Visibility = skin.IsOwned ? Visibility.Visible : Visibility.Collapsed;
        EquipButton.IsEnabled = !skin.IsEquipped;
        EquipText.Text = skin.IsEquipped ? Loc.T("Équipé") : Loc.T("Équiper");
        EquipButton.Flyout = null;
        EquipStatus.Text = "";
        SetFavorite(skin.IsFavorite);
        // Plusieurs variantes possédées : choix de la variante à équiper.
        var chromas = Locker.OwnedChromas(skin);
        if (chromas.Count > 1)
        {
            var menu = new MenuFlyout();
            foreach (var (id, name) in chromas)
            {
                var entry = new MenuFlyoutItem { Text = name };
                entry.Click += (_, _) => Equip(skin, id);
                menu.Items.Add(entry);
            }
            EquipButton.Flyout = menu;
        }
    }

    private void SetFavorite(bool on)
    {
        FavoriteIcon.Glyph = on ? "\uE735" : "\uE734";
        FavoriteText.Text = on ? Loc.T("Favori") : Loc.T("Ajouter aux favoris");
    }

    private void EquipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is ValorantOwnedSkinItem skin && EquipButton.Flyout is null && Locker.OwnedChromas(skin) is { Count: > 0 } chromas)
            Equip(skin, chromas[0].Id);
    }

    private async void Equip(ValorantOwnedSkinItem skin, string chromaId)
    {
        EquipButton.IsEnabled = false;
        EquipStatus.Text = Loc.T("Enregistrement…");
        var error = await Locker.EquipAsync(skin, chromaId);
        EquipStatus.Text = error ?? Loc.T("Équipé : visible en jeu à la prochaine partie.");
        EquipText.Text = error is null ? Loc.T("Équipé") : Loc.T("Équiper");
        EquipButton.IsEnabled = error is not null;
    }

    private void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is not ValorantOwnedSkinItem skin)
            return;
        Locker.ToggleFavorite(skin);
        SetFavorite(skin.IsFavorite);
    }

    private void LockerCosmetic_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ValorantCosmeticGroup group)
            Locker.OpenCosmetic(group);
    }

    /// <summary>Clic sur un cosmétique : carte ou titre équipé tout de suite ; tag ou flex : menu des emplacements de la roue.</summary>
    private async void CosmeticItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not ValorantCosmetic item || Locker.OpenGroup is not { } group)
            return;
        if (group.Slots.Count > 0)
        {
            var menu = new MenuFlyout();
            for (var i = 0; i < group.Slots.Count; i++)
            {
                var slot = i;
                var entry = new MenuFlyoutItem { Text = group.Slots[i] };
                entry.Click += async (_, _) => ShowCosmeticError(await Locker.EquipCosmeticAsync(item, slot));
                menu.Items.Add(entry);
            }
            menu.ShowAt(button);
            return;
        }
        if (group.Kind is "spray" or "flex")
        {
            ShowCosmeticError(Loc.T("Roue des expressions introuvable dans le casier renvoyé par Riot."));
            return;
        }
        if (!item.IsEquipped)
            ShowCosmeticError(await Locker.EquipCosmeticAsync(item, 0));
    }

    private void ShowCosmeticError(string? error)
    {
        if (error is not null)
            Locker.ShowMessage(error);
    }

    /// <summary>Clic sur une arme du casier : tous ses skins possédés.</summary>
    private void LockerWeapon_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ValorantLoadoutItem weapon)
            Locker.OpenWeapon(weapon);
    }

    private void BundleTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ValorantBundleItem item)
            OpenValorant(item, item.Name, Loc.T("Pack"), item.PriceText, item.HasDiscount ? item.BasePriceText : null, item.Image, null);
    }

    private async void OpenValorant(object item, string name, string type, string price, string? basePrice,
        Microsoft.UI.Xaml.Media.ImageSource? image, Microsoft.UI.Xaml.Media.Brush? background)
    {
        _detail = item;
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        SetLockerActions(item);

        DetailName.Text = name;
        DetailType.Text = type;
        DetailPrice.Text = price;
        DetailVbuck.Source = price.Length > 0 ? VpIcon : null;
        DetailRegularPrice.Text = basePrice ?? "";
        DetailRegularPrice.Visibility = basePrice is null ? Visibility.Collapsed : Visibility.Visible;
        SetText(DetailDescription, "");
        SetText(DetailSet, "");
        SetText(DetailIntro, Loc.T("Présentation complète : vidéo YouTube (créateurs, pas Riot). Niveaux et variantes : valorant-api.com. Clique sur une ligne pour la voir."));
        MediaArea.Background = background ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black);
        YouTubeLink.Visibility = Visibility.Collapsed;

        ContentList.Visibility = Visibility.Collapsed;
        VariantList.ItemsSource = null;
        VariantList.Visibility = Visibility.Visible;
        ContentPanel.Visibility = Visibility.Visible;
        ContentColumn.Width = new GridLength(280);
        ContentTitle.Text = item is ValorantBundleItem ? Loc.T("CONTENU") : Loc.T("NIVEAUX ET VARIANTES");
        VariantLoading.IsActive = true;

        ItemOverlay.Visibility = Visibility.Visible;
        LayoutItemCard();
        ShowClip(null, image);

        var language = Loc.IsEnglish ? "en-US" : "fr-FR";
        // Vidéo de présentation complète (YouTube), cherchée pendant qu'on lit les niveaux et variantes.
        var showcase = ValorantShowcaseAsync(item, name, cts.Token);
        try
        {
            List<ValorantVariantItem> rows;
            if (item is ValorantSkinItem skin)
            {
                rows = await SkinRowsAsync(skin.Skin.Id, language, cts.Token);
            }
            else if (item is ValorantOwnedSkinItem owned)
            {
                rows = owned.Skin.FirstLevelId is { } level ? await SkinRowsAsync(level, language, cts.Token) : [];
            }
            else
            {
                var bundle = ((ValorantBundleItem)item).Bundle;
                var entries = bundle.Items is { Count: > 0 } items
                    ? await ValorantPreviewService.BundleAsync(items, language, cts.Token)
                    : [];
                // Objets déjà possédés (compte affiché connecté dans le Riot Client) : grisés, « Possédé » à la place du prix.
                var ownedIds = Valorant.SelectedAccount is { } account && bundle.Items is { Count: > 0 }
                    ? await ValorantLockerService.OwnedAsync(account.Puuid, bundle.Items.Select(i => i.Type), cts.Token)
                    : null;
                rows = entries.Select(en =>
                {
                    var has = ownedIds?.Contains(en.Id) == true;
                    return new ValorantVariantItem(en.Name,
                        has ? $"{en.Kind} · {Loc.T("Possédé")}" : en.Price > 0 ? $"{en.Kind} · {GameFormat.Price(en.Price)} VP" : en.Kind,
                        en.Image, null, null, en.IsSkin ? en.Id : null, null, has);
                }).ToList();
                if (rows.Count == 0)
                    SetText(DetailIntro, Loc.T("Contenu du pack indisponible : actualise la boutique Valorant."));
            }
            var videoId = await showcase;
            if (cts.IsCancellationRequested)
                return;
            if (videoId is not null)
                rows.Insert(0, new ValorantVariantItem(Loc.T("Présentation complète"), Loc.T("Vidéo YouTube"),
                    ValorantImageUrl(item), null, null, null, videoId));
            VariantList.ItemsSource = rows;
            ContentPanel.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ContentColumn.Width = new GridLength(rows.Count > 0 ? 280 : 0);

            // La présentation YouTube d'abord ; sinon la vidéo Riot du niveau le plus haut (la dernière).
            if ((rows.FirstOrDefault(r => r.YouTubeId is not null) ?? rows.LastOrDefault(r => r.HasVideo)) is { } first)
            {
                VariantList.SelectedItem = first;
                PlayRow(first, image);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            SetText(DetailIntro, Loc.T("Aperçu indisponible (valorant-api.com injoignable)."));
        }
        finally
        {
            if (_previewCts == cts)
                VariantLoading.IsActive = false;
        }
    }

    private static async Task<List<ValorantVariantItem>> SkinRowsAsync(string levelId, string language, CancellationToken ct)
    {
        var preview = await ValorantPreviewService.SkinAsync(levelId, language, ct);
        if (preview is null)
            return [];
        var rows = preview.Levels.Select(l => new ValorantVariantItem(l.Name,
            l.Video is null ? Loc.T("Image") : Loc.T("Vidéo"), l.Image ?? preview.Image, null, l.Video)).ToList();
        rows.AddRange(preview.Chromas.Select(c => new ValorantVariantItem(c.Name,
            c.Video is null ? Loc.T("Variante de couleur") : Loc.T("Variante de couleur · vidéo"), c.Image, c.Swatch, c.Video)));
        return rows;
    }

    private async void VariantList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ValorantVariantItem row)
            return;
        if (row.HasVideo || row.SkinLevelId is null)
        {
            PlayRow(row, row.Image);
            return;
        }
        // Skin d'un pack : sa présentation YouTube, sinon sa meilleure vidéo Riot.
        ShowClip(null, row.Image);
        var ct = _previewCts?.Token ?? default;
        try
        {
            var english = (await ValorantPreviewService.SkinAsync(row.SkinLevelId, "en-US", ct))?.Name ?? row.Name;
            if (await YouTubeSearch.FirstVideoAsync($"{english} Valorant skin showcase", null, ct, english) is { } id)
            {
                if (VariantList.SelectedItem == row)
                    ShowMedia(id, row.Image);
                return;
            }
            var rows = await SkinRowsAsync(row.SkinLevelId, Loc.IsEnglish ? "en-US" : "fr-FR", ct);
            if (rows.LastOrDefault(r => r.HasVideo) is { } video && VariantList.SelectedItem == row)
                ShowClip(video.Video, row.Image);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Une ligne de la fiche : sa présentation YouTube, sa vidéo Riot, sinon son image.</summary>
    private void PlayRow(ValorantVariantItem row, Microsoft.UI.Xaml.Media.ImageSource? fallback)
    {
        if (row.YouTubeId is { } id)
            ShowMedia(id, row.Image ?? fallback);
        else
            ShowClip(row.Video, row.Image ?? fallback);
    }

    /// <summary>Vidéo YouTube de présentation du skin ou du pack (cherchée avec son nom anglais), null sinon.</summary>
    private static async Task<string?> ValorantShowcaseAsync(object item, string name, CancellationToken ct)
    {
        try
        {
            var english = item switch
            {
                ValorantSkinItem s => (await ValorantPreviewService.SkinAsync(s.Skin.Id, "en-US", ct))?.Name,
                ValorantOwnedSkinItem { Skin.FirstLevelId: { } level } => (await ValorantPreviewService.SkinAsync(level, "en-US", ct))?.Name,
                ValorantBundleItem b => await ValorantPreviewService.BundleNameAsync(b.Bundle.Id, "en-US", ct),
                _ => null,
            } ?? name;
            var query = item is ValorantBundleItem ? $"Valorant {english} bundle showcase" : $"{english} Valorant skin showcase";
            return await YouTubeSearch.FirstVideoAsync(query, null, ct, english);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string? ValorantImageUrl(object item) => item switch
    {
        ValorantSkinItem s => s.Skin.ImageUrl,
        ValorantOwnedSkinItem o => o.Skin.ImageUrl,
        ValorantBundleItem b => b.Bundle.ImageUrl,
        _ => null,
    };

    /// <summary>Vidéo mp4 (aperçu de skin) dans le lecteur, sinon l'image.</summary>
    private async void ShowClip(string? url, Microsoft.UI.Xaml.Media.ImageSource? image)
    {
        _detailVideo = null;
        YouTubeLink.Visibility = Visibility.Collapsed;
        if (url is null)
        {
            ShowcasePlayer.Stop(VideoView);
            VideoView.Visibility = Visibility.Collapsed;
            ImageArea.Visibility = Visibility.Visible;
            DetailImage.Source = image;
            return;
        }
        ImageArea.Visibility = Visibility.Collapsed;
        VideoView.Visibility = Visibility.Visible;
        try
        {
            await ShowcasePlayer.PlayClipAsync(VideoView, url);
        }
        catch (Exception)
        {
            VideoView.Visibility = Visibility.Collapsed;
            ImageArea.Visibility = Visibility.Visible;
            DetailImage.Source = image;
        }
    }

    private void ContentList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FortniteContentItem content)
            return;
        if (content.HasVideo)
            ShowMedia(content.Info.VideoId, null);
        else
            ShowMedia(null, GameFormat.Image(content.Info.Icon, 512));
    }

    private async void YouTubeLink_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVideo is { } id)
            await Windows.System.Launcher.LaunchUriAsync(ShowcasePlayer.YouTubeUri(id));
    }

    private void CloseItem_Click(object sender, RoutedEventArgs e) => CloseItem();

    private void ItemOverlay_Tapped(object sender, TappedRoutedEventArgs e) => CloseItem();

    // Un clic dans la fiche ne la ferme pas.
    private void ItemCard_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ItemOverlay.Visibility == Visibility.Visible)
        {
            CloseItem();
            args.Handled = true;
        }
    }

    private void CloseItem()
    {
        if (_detail is null)
            return;
        _detail = null;
        _previewCts?.Cancel();
        ShowcasePlayer.Stop(VideoView);
        ItemOverlay.Visibility = Visibility.Collapsed;
    }

    private void ItemOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ItemOverlay.Visibility == Visibility.Visible)
            LayoutItemCard();
    }

    /// <summary>Bandeau compte Valorant : sous 820 px, le porte-monnaie passe sous le compte au lieu d'être coupé à droite.</summary>
    private void ValorantHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 820;
        Grid.SetRow(WalletBar, narrow ? 1 : 0);
        Grid.SetColumn(WalletBar, narrow ? 1 : 4);
        Grid.SetColumnSpan(WalletBar, narrow ? 4 : 1);
        WalletBar.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        WalletBar.Margin = new Thickness(0, narrow ? 10 : 0, 0, 0);
    }

    /// <summary>Fiche aussi large que possible (880 max), vidéo en 16:9, et au moins 210 px pour le texte.</summary>
    private void LayoutItemCard()
    {
        var width = Math.Min(880, Math.Max(320, ItemOverlay.ActualWidth - 64));
        var height = Math.Max(360, ItemOverlay.ActualHeight - 48);
        var media = Math.Min(width * 9 / 16, Math.Max(180, height - 230));
        ItemCard.Width = width;
        ItemCard.MaxHeight = height;
        MediaArea.Height = media;
    }

    private static void SetText(TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }
}
