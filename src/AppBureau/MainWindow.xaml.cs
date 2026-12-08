using AppBureau.Pages;
using AppBureau.Profiles;
using AppBureau.Shell;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;

namespace AppBureau;

public sealed partial class MainWindow : Window
{
    // Ordre des pages = ordre du menu. Sert à choisir le sens du glissement.
    private static readonly Dictionary<string, (Type Page, int Index)> Routes = new()
    {
        // Réglages du PC (groupe repliable au-dessus des jeux).
        ["Profiles"] = (typeof(ProfilesPage), 2),
        ["Sound"] = (typeof(SoundPage), 3),
        ["Display"] = (typeof(DisplayPage), 4),
        ["Network"] = (typeof(NetworkPage), 5),
        ["Wallpaper"] = (typeof(WallpaperPage), 6),
        ["Apps"] = (typeof(AppsPage), 7),
        ["Optimization"] = (typeof(OptimizationPage), 8),
        // Jeux (menu Jeux) : même page, la clé en minuscules choisit le jeu.
        ["Fortnite"] = (typeof(GamesPage), 9),
        ["Valorant"] = (typeof(GamesPage), 10),
        ["Wuwa"] = (typeof(GamesPage), 11),
        ["Zzz"] = (typeof(GamesPage), 12),
        ["Settings"] = (typeof(SettingsPage), 13),
    };

    private static readonly string IconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon2.ico");

    private readonly TrayIcon _tray;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private int _currentIndex = -1;
    private bool _quitting;

    /// <summary>Fenêtre de l'app : la page Paramètres y change le thème et la langue.</summary>
    internal static MainWindow? Instance { get; private set; }

    public MainWindow(string? startPage = null)
    {
        Instance = this;
        Status = new SystemStatus();
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(IconPath);
        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.PreferredMinimumWidth = 980;
            overlapped.PreferredMinimumHeight = 620;
        }

        ResizeAndCenter(1240, 800);

        // La recherche est dans la barre de titre : elle doit recevoir les clics au lieu de déplacer la fenêtre.
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        SearchBox.SizeChanged += (_, _) => UpdateTitleBarRegions();
        DiscordButton.SizeChanged += (_, _) => UpdateTitleBarRegions();

        Root.RequestedTheme = AppTheme.Current;
        AppTheme.ApplyCaptionButtons(AppWindow.TitleBar);

        // Fermer la fenêtre la range dans la zone de notification : l'app (et le voile
        // de luminosité) continue de tourner. « Quitter » dans le menu de l'icône l'arrête.
        _tray = new TrayIcon(IconPath, "Track Anything");
        _tray.OpenRequested += ShowFromTray;
        _tray.QuitRequested += Quit;
        _tray.ProfilesProvider = () => ProfileStore.Current.Profiles
            .Select(p => (p.Id, p.DisplayName, p.IsActive)).ToList();
        _tray.ProfileRequested += ApplyProfileFromTray;
        AppWindow.Closing += OnClosing;

        // Favori du casier arrivé dans la boutique Valorant d'un compte.
        Games.ValorantStoreService.FavoritesInShop += (store, hits) =>
        {
            _tray.Notify(Loc.F("Favori en boutique : {0}", store.Player.Split('#')[0]),
                string.Join("\n", hits.Select(s => $"{s.Name} · {ViewModels.GameFormat.Price(s.Price)} VP")));
            _ = Games.DiscordAlerts.NotifyAsync(store, hits);
        };
        // Cosmétique tracké revenu dans la boutique Fortnite.
        Games.FortniteFavorites.FavoritesInShop += hits =>
        {
            _tray.Notify(Loc.T("Favori Fortnite en boutique"),
                string.Join("\n", hits.Select(o => $"{o.Name} · {ViewModels.GameFormat.Price(o.FinalPrice)} V-Bucks")));
            _ = Games.DiscordAlerts.NotifyFortniteAsync(hits);
        };

        // Menu : nom du profil actif à côté de « Profils ».
        ProfileStore.ActiveChanged += UpdateProfileBadge;        Loc.Changed += UpdateProfileBadge;
        UpdateProfileBadge();

        _clock.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clock.Start();
        Status.Start();

        // Premier lancement : menu Jeux = jeux installés (les autres se cochent dans les Paramètres).
        if (!AppSettings.Current.GamesScanned)
        {
            AppSettings.Current.ShownGames = Games.GameInstalls.InstalledRoutes();
            AppSettings.Current.GamesScanned = true;
            AppSettings.Current.Save();
        }
        ApplyShownGames();
        GamesPanel.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(GamesPanel_PointerPressed), true);
        GamesPanel.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(GamesPanel_PointerMoved), true);
        GamesPanel.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(GamesPanel_PointerReleased), true);
        GamesPanel.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(GamesPanel_PointerCaptureLost), true);
        // « --page Network » au lancement ouvre directement cette page.
        // Sinon : premier jeu affiché (l'app est un tracker), Profils s'il n'y en a aucun.
        Select(startPage is not null && !AppSettings.Current.IsHiddenGame(startPage) ? startPage
            : AppSettings.Current.GameOrder.Concat(AppSettings.GameRoutes).FirstOrDefault(AppSettings.Current.ShownGames.Contains) ?? "Profiles");

        _ = CheckForUpdateAsync();
        _ = LoadGameIconsAsync();
        Root.Loaded += (_, _) => _ = ShowChangelogAsync();

        // Au lancement, le focus va au menu plutôt qu'à la recherche (sinon le curseur y clignote).
        Root.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            new[] { ProfilesNav, SoundNav, DisplayNav, NetworkNav, WallpaperNav, AppsNav, OptimizationNav, FortniteNav, ValorantNav, WuwaNav, ZzzNav, SettingsNav }
                .FirstOrDefault(n => n.IsChecked == true)?.Focus(FocusState.Programmatic));
    }

    /// <summary>État résumé du PC, affiché dans le menu et la barre d'état.</summary>
    public SystemStatus Status { get; }

    // ======================= Navigation =======================

    private void Nav_Checked(object sender, RoutedEventArgs e) => NavigateToSelection();

    private void NavigateToSelection()
    {
        _ = CheckForUpdateAsync(); // la barre est reproposée sur chaque page, pas seulement dans les Paramètres
        var key = ProfilesNav.IsChecked == true ? "Profiles"
            : FortniteNav.IsChecked == true ? "Fortnite"
            : ValorantNav.IsChecked == true ? "Valorant"
            : WuwaNav.IsChecked == true ? "Wuwa"
            : ZzzNav.IsChecked == true ? "Zzz"
            : SettingsNav.IsChecked == true ? "Settings"
            : OptimizationNav.IsChecked == true ? "Optimization"
            : AppsNav.IsChecked == true ? "Apps"
            : WallpaperNav.IsChecked == true ? "Wallpaper"
            : NetworkNav.IsChecked == true ? "Network"
            : DisplayNav.IsChecked == true ? "Display"
            : "Sound";
        var route = Routes[key];

        if (route.Index == _currentIndex)
            return;

        var game = route.Page == typeof(GamesPage) ? key.ToLowerInvariant() : null;
        // D'un jeu à l'autre : la page reste, seul le jeu change (pas de rechargement des boutiques).
        if (game is not null && ContentFrame.Content is GamesPage games)
        {
            _currentIndex = route.Index;
            games.ShowGame(game);
            return;
        }

        // Premier affichage : fondu montant. Ensuite : glissement dans le sens de la navigation.
        NavigationTransitionInfo transition = _currentIndex < 0
            ? new EntranceNavigationTransitionInfo()
            : new SlideNavigationTransitionInfo
            {
                Effect = route.Index > _currentIndex
                    ? SlideNavigationTransitionEffect.FromRight
                    : SlideNavigationTransitionEffect.FromLeft,
            };

        _currentIndex = route.Index;
        ContentFrame.Navigate(route.Page, game, transition);
    }

    /// <summary>Menu Jeux : seulement les jeux cochés dans les Paramètres, puis « + Ajouter un jeu » s'il en reste de cachés.</summary>
    internal void ApplyShownGames()
    {
        var navs = new[] { FortniteNav, ValorantNav, WuwaNav, ZzzNav };
        for (var i = 0; i < navs.Length; i++)
            navs[i].Visibility = AppSettings.Current.ShownGames.Contains(AppSettings.GameRoutes[i]) ? Visibility.Visible : Visibility.Collapsed;
        AddGameButton.Visibility = navs.Any(n => n.Visibility == Visibility.Collapsed) ? Visibility.Visible : Visibility.Collapsed;
        // Ordre choisi par glisser ; un jeu absent de GameOrder (ajouté plus tard) va à la fin.
        var order = AppSettings.Current.GameOrder;
        var sorted = navs.OrderBy(n =>
        {
            var i = order.IndexOf(AppSettings.GameRoutes[Array.IndexOf(navs, n)]);
            return i < 0 ? int.MaxValue : i;
        }).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var at = GamesPanel.Children.IndexOf(sorted[i]);
            if (at != i)
                GamesPanel.Children.Move((uint)at, (uint)i);
        }
    }

    private void GamesToggle_Click(object sender, RoutedEventArgs e) =>
        SetGamesOpen(GamesPanel.Visibility != Visibility.Visible);

    private void SetGamesOpen(bool open)
    {
        GamesPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        GamesChevron.Glyph = open ? "" : ""; // chevron haut / bas
    }

    // ---- Menu Jeux : clic maintenu + glisser une entrée pour la déplacer ; ordre gardé dans les paramètres ----
    private UIElement? _dragNav;
    private double _dragStartY;
    private bool _dragging;

    /// <summary>Entrée visible du menu Jeux sous la hauteur <paramref name="y"/> (coordonnées de GamesPanel).</summary>
    private UIElement? GameNavAt(double y) => GamesPanel.Children.FirstOrDefault(c =>
    {
        if (c.Visibility != Visibility.Visible)
            return false;
        var top = c.TransformToVisual(GamesPanel).TransformPoint(default).Y;
        return y >= top && y < top + c.ActualSize.Y;
    });

    private void GamesPanel_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(GamesPanel);
        if (!p.Properties.IsLeftButtonPressed)
            return;
        _dragNav = GameNavAt(p.Position.Y);
        _dragStartY = p.Position.Y;
        _dragging = false;
    }

    private void GamesPanel_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragNav is null)
            return;
        var y = e.GetCurrentPoint(GamesPanel).Position.Y;
        if (!_dragging)
        {
            if (Math.Abs(y - _dragStartY) < 8)
                return;
            _dragging = true;
            _dragNav.Opacity = 0.6;
            GamesPanel.CapturePointer(e.Pointer); // le RadioButton perd la capture : pas de clic au relâchement
        }
        if (GameNavAt(y) is { } target && target != _dragNav)
            GamesPanel.Children.Move((uint)GamesPanel.Children.IndexOf(_dragNav), (uint)GamesPanel.Children.IndexOf(target));
    }

    private void GamesPanel_PointerReleased(object sender, PointerRoutedEventArgs e) => EndGameDrag();

    private void GamesPanel_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, GamesPanel)) // la perte de capture du RadioButton, elle, démarre le glisser
            EndGameDrag();
    }

    private void EndGameDrag()
    {
        var nav = _dragNav;
        var dragged = _dragging;
        _dragNav = null;
        _dragging = false;
        if (nav is null || !dragged)
            return;
        nav.Opacity = 1;
        GamesPanel.ReleasePointerCaptures();
        var navs = new UIElement[] { FortniteNav, ValorantNav, WuwaNav, ZzzNav };
        AppSettings.Current.GameOrder = GamesPanel.Children.Select(c => AppSettings.GameRoutes[Array.IndexOf(navs, c)]).ToList();
        AppSettings.Current.Save();
    }

    private void AddGame_Click(object sender, RoutedEventArgs e) => Select("Settings");

    /// <summary>Menu Jeux : icône de chaque jeu installé à la place du glyphe manette.</summary>
    private async Task LoadGameIconsAsync()
    {
        foreach (var (nav, icon, exe) in new[]
        {
            (FortniteNav, FortniteIcon, Games.GameInstalls.FortniteExe()),
            (ValorantNav, ValorantIcon, Games.GameInstalls.ValorantExe()),
            (WuwaNav, WuwaIcon, Games.GameInstalls.WuwaExe()),
            (ZzzNav, ZzzIcon, Games.GameInstalls.ZzzExe()),
        })
        {
            if (exe is null || await Apps.IconLoader.LoadAsync(exe) is not { } source)
                continue; // jeu pas installé : le glyphe reste
            icon.Source = source;
            icon.Visibility = Visibility.Visible;
            nav.Tag = null;
        }
    }

    private void UpdateProfileBadge() => ProfileBadge.Text = ProfileStore.Current.Active?.DisplayName ?? "";

    private bool _applyingFromTray;

    private async void ApplyProfileFromTray(string id)
    {
        if (_applyingFromTray || ProfileStore.Current.Profiles.FirstOrDefault(p => p.Id == id) is not { } profile)
            return;
        _applyingFromTray = true;
        try
        {
            await ProfileApplier.ApplyAsync(profile);
            ProfileStore.Current.MarkActive(profile);
        }
        finally
        {
            _applyingFromTray = false;
        }
    }

    internal void Select(string route)
    {
        var nav = route switch
        {
            "Profiles" => ProfilesNav,
            "Display" => DisplayNav,
            "Network" => NetworkNav,
            "Wallpaper" => WallpaperNav,
            "Apps" => AppsNav,
            "Optimization" => OptimizationNav,
            "Games" or "Fortnite" => FortniteNav,
            "Valorant" => ValorantNav,
            "Wuwa" => WuwaNav,
            "Zzz" => ZzzNav,
            "Settings" => SettingsNav,
            _ => SoundNav,
        };
        if (PcSettingsPanel.Children.Contains(nav))
            SetPcSettingsOpen(true); // page ouverte par la recherche ou la barre d'état : on montre où elle est
        if (GamesPanel.Children.Contains(nav))
            SetGamesOpen(true);
        nav.IsChecked = true;
    }

    private void PcSettingsToggle_Click(object sender, RoutedEventArgs e) =>
        SetPcSettingsOpen(PcSettingsPanel.Visibility != Visibility.Visible);

    private void SetPcSettingsOpen(bool open)
    {
        PcSettingsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PcSettingsChevron.Glyph = open ? "" : ""; // chevron haut / bas
    }

    private void StatusItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string route)
            Select(route);
    }

    private void UpdateClock() =>
        ClockText.Text = DateTime.Now.ToString(Loc.IsEnglish ? "dddd, MMMM d · h:mm tt" : "dddd d MMMM · HH:mm", Loc.Culture);

    // ======================= Recherche =======================

    private void FocusSearch_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        // Focus donné par Windows à l'ouverture de la fenêtre : on n'ouvre pas la liste.
        if (SearchBox.FocusState != FocusState.Programmatic)
            ShowSuggestions(SearchBox.Text);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            ShowSuggestions(sender.Text);
    }

    private void ShowSuggestions(string text)
    {
        var query = text.Trim();
        var results = query.Length == 0
            ? SearchEntry.All.Where(e => e.Route is not null && e.Category == Loc.T("Page")).ToList()
            : SearchEntry.All.Where(e => e.Matches(query) && !AppSettings.Current.IsHiddenGame(e.Route)).ToList();
        SearchBox.ItemsSource = results.Count > 0
            ? results
            : [new SearchEntry(Loc.T("Aucun résultat"), Loc.F("Rien ne correspond à « {0} »", query), "", "")];
        SearchBox.IsSuggestionListOpen = true;
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        // Le clic ou Entrée passe par QuerySubmitted : rien à faire ici (les flèches ne doivent pas naviguer).
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var entry = args.ChosenSuggestion as SearchEntry
            ?? SearchEntry.All.FirstOrDefault(e => args.QueryText.Trim().Length > 0 && e.Matches(args.QueryText.Trim()) && !AppSettings.Current.IsHiddenGame(e.Route));
        if (entry is null || (entry.Route is null && entry.SettingsUri is null))
            return;

        sender.Text = "";
        sender.IsSuggestionListOpen = false;
        ContentFrame.Focus(FocusState.Programmatic);

        if (entry.Route is not null)
            Select(entry.Route);
        else if (entry.SettingsUri is not null)
            await Windows.System.Launcher.LaunchUriAsync(new Uri(entry.SettingsUri));
    }

    /// <summary>Zone cliquable de la barre de titre (recherche), en pixels physiques.</summary>
    private void UpdateTitleBarRegions()
    {
        if (Content.XamlRoot is null || SearchBox.ActualWidth == 0)
            return;

        var scale = Content.XamlRoot.RasterizationScale;
        CaptionColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / scale);

        RectInt32 Region(FrameworkElement element)
        {
            var bounds = element.TransformToVisual(null).TransformBounds(
                new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return new RectInt32(
                (int)Math.Round(bounds.X * scale),
                (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale),
                (int)Math.Round(bounds.Height * scale));
        }

        InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(NonClientRegionKind.Passthrough, [Region(SearchBox), Region(DiscordButton)]);
    }

    private async void DiscordJoin_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri(Games.DiscordAlerts.Invite));

    // ======================= Apparence et langue =======================

    /// <summary>Thème choisi dans la page Paramètres.</summary>
    public void ApplyPalette(AppPalettes.Palette palette)
    {
        if (palette == AppPalettes.Current)
            return;
        var wasLight = AppTheme.IsLight;
        AppPalettes.Select(palette);
        // Les {ThemeResource} ne se relisent qu'à un changement d'apparence : même apparence qu'avant
        // → on passe par l'autre, puis on revient au tour suivant.
        if (AppTheme.IsLight == wasLight)
        {
            Root.RequestedTheme = wasLight ? ElementTheme.Dark : ElementTheme.Light;
            DispatcherQueue.TryEnqueue(() => Root.RequestedTheme = AppTheme.Current);
        }
        else
            Root.RequestedTheme = AppTheme.Current;
        AppTheme.ApplyCaptionButtons(AppWindow.TitleBar);
    }

    /// <summary>Langue choisie dans la page Paramètres (« fr » ou « en »).</summary>
    public void SetLanguage(string language)
    {
        if (language == Loc.Language)
            return;
        // Les textes XAML marqués l:Tr.* se retraduisent seuls ; ceux calculés en code
        // (pages, barre d'état, recherche) sont relus : on recharge la page affichée.
        Loc.Language = language;
        UpdateClock();
        Status.RefreshNow();
        SearchBox.ItemsSource = null;

        if (ContentFrame.Content is not null && _currentIndex >= 0)
        {
            var page = Routes.Values.First(r => r.Index == _currentIndex).Page;
            ContentFrame.Navigate(page, null, new SuppressNavigationTransitionInfo());
            ContentFrame.BackStack.Clear();
        }
    }

    // ======================= Fenêtre et zone de notification =======================

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_quitting)
            return;

        args.Cancel = true;
        AppWindow.Hide();
        Status.Stop();
        _clock.Stop();

        // Fenêtre cachée : on décharge la page, ce qui coupe ses horloges et libère l'audio.
        ContentFrame.Content = null;
        ContentFrame.BackStack.Clear();
        _currentIndex = -1;
    }

    private void ShowFromTray()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();

        AppWindow.Show();
        Activate();
        Status.Start();
        UpdateClock();
        _clock.Start();

        if (ContentFrame.Content is null)
            NavigateToSelection();

        // La croix ne fait que cacher l'app : sans ça, une release publiée depuis le lancement ne serait jamais proposée.
        _ = CheckForUpdateAsync();
    }

    // ======================= Mise à jour =======================

    private string? _updateUrl;
    private (Version Version, string Url)? _knownUpdate;
    private DateTime _lastUpdateCheck;

    private async Task CheckForUpdateAsync()
    {
        if (UpdateBar.IsOpen) // déjà proposée, ou téléchargement en cours
            return;
        // GitHub sans compte : 60 requêtes/h. Une vérification toutes les 15 min au plus ; entre-temps on repropose la dernière trouvée.
        if (_knownUpdate is null && DateTime.UtcNow - _lastUpdateCheck > TimeSpan.FromMinutes(15))
        {
            _lastUpdateCheck = DateTime.UtcNow;
            _knownUpdate = await Updater.CheckAsync();
        }
        if (_knownUpdate is { } update)
            OfferUpdate(update.Version, update.Url);
    }

    /// <summary>Ouvre la barre « Mise à jour disponible » (lancement, retour du tray, bouton des Paramètres).</summary>
    internal void OfferUpdate(Version version, string url)
    {
        _knownUpdate = (version, url);
        if (UpdateBar.IsOpen)
            return;
        _updateUrl = url;
        UpdateBar.Title = Loc.T("Mise à jour disponible");
        UpdateBar.Message = Loc.F("Version {0} (installée : {1})", version, Updater.Current);
        UpdateButton.Content = Loc.T("Mettre à jour");
        UpdateBar.Translation = new System.Numerics.Vector3(0, 0, 32); // élévation : ThemeShadow visible
        UpdateBar.IsOpen = true;
    }

    /// <summary>Premier lancement d'une nouvelle version : pop-up des nouveautés (notes de sa release GitHub), une seule fois.</summary>
    private async Task ShowChangelogAsync()
    {
        var version = Updater.Current;
#if DEBUG
        // Aperçu en Debug : ME_CHANGELOG=1 montre les notes de la dernière release.
        if (Environment.GetEnvironmentVariable("ME_CHANGELOG") == "1")
            version = (await Updater.LatestAsync()).Version;
        else
#endif
        if (!Updater.IsRelease || AppSettings.Current.LastVersion == version.ToString())
            return;
        if (await Updater.NotesAsync(version) is not { } body)
            return; // hors ligne : réessayé au prochain lancement
        AppSettings.Current.LastVersion = Updater.Current.ToString();
        AppSettings.Current.Save();

        var (title, items) = Updater.ParseNotes(body);
        if (items.Count == 0 && title.Length == 0)
            return;
        if (items.Count == 0) // ancienne release : une seule ligne
            (title, items) = ("", [new(title, "")]);
        ChangelogTitle.Text = title.Length > 0 ? title : Loc.T("Nouvelle version");
        ChangelogVersion.Text = Loc.F("Version {0}", version);
        ChangelogList.Children.Clear();
        // Un encadré par nouveauté, couleurs et icônes en rotation (comme des catégories).
        string[] glyphs = ["", "", "", "", "", ""];
        string[] brushes = ["AppAccentBrush", "AppSuccessBrush", "AppWarningBrush", "AppDangerBrush"];
        for (var i = 0; i < items.Count; i++)
        {
            var tint = AppTheme.Brush(brushes[i % brushes.Length]);
            var icon = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top };
            icon.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = tint, Opacity = 0.15 });
            icon.Children.Add(new Border { CornerRadius = new CornerRadius(10), BorderBrush = tint, BorderThickness = new Thickness(1) });
            icon.Children.Add(new FontIcon { Glyph = glyphs[i % glyphs.Length], FontSize = 18, Foreground = tint });

            var text = new StackPanel { Spacing = 6 };
            text.Children.Add(new TextBlock
            {
                Text = items[i].Title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
                FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["AppDisplayFont"],
            });
            if (items[i].Text.Length > 0)
                text.Children.Add(new TextBlock
                {
                    Text = items[i].Text, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap,
                    Foreground = AppTheme.Brush("AppTextSecondaryBrush"),
                });

            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(icon);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            ChangelogList.Children.Add(new Border
            {
                Child = row, Padding = new Thickness(18), CornerRadius = new CornerRadius(10),
                Background = AppTheme.Brush("AppCardBrush"),
                BorderBrush = tint, BorderThickness = new Thickness(i == 0 ? 2 : 1), // 1re nouveauté mise en avant
            });
        }
        ChangelogOverlay.Visibility = Visibility.Visible;
    }

    private void ChangelogClose_Click(object sender, RoutedEventArgs e) => ChangelogOverlay.Visibility = Visibility.Collapsed;

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        UpdateBar.Severity = InfoBarSeverity.Informational;
        UpdateBar.Message = Loc.T("Téléchargement… L'app redémarrera toute seule.");
        try
        {
            await Updater.InstallAsync(_updateUrl!);
            Quit();
        }
        catch
        {
            UpdateBar.Severity = InfoBarSeverity.Error;
            UpdateBar.Message = Loc.T("Échec du téléchargement de la mise à jour.");
            UpdateButton.IsEnabled = true;
        }
    }

    private void Quit()
    {
        _quitting = true;
        _clock.Stop();
        Status.Dispose();
        _tray.Dispose();
        Close();
    }

    private void ResizeAndCenter(int width, int height)
    {
        var scale = Content.XamlRoot?.RasterizationScale
            ?? GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        // Petit écran : la fenêtre ne dépasse jamais 92 % de la zone de travail.
        var size = new SizeInt32(
            Math.Min((int)(width * scale), (int)(area.Width * 0.92)),
            Math.Min((int)(height * scale), (int)(area.Height * 0.92)));

        AppWindow.MoveAndResize(new RectInt32(
            area.X + (area.Width - size.Width) / 2,
            area.Y + (area.Height - size.Height) / 2,
            size.Width,
            size.Height));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}
