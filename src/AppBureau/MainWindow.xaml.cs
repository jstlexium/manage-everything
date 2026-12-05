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
        ["Profiles"] = (typeof(ProfilesPage), 2),
        ["Sound"] = (typeof(SoundPage), 3),
        ["Display"] = (typeof(DisplayPage), 4),
        ["Network"] = (typeof(NetworkPage), 5),
        ["Wallpaper"] = (typeof(WallpaperPage), 6),
        ["Apps"] = (typeof(AppsPage), 7),
        ["Optimization"] = (typeof(OptimizationPage), 8),
        // Jeux (menu Divers) : même page, la clé en minuscules choisit le jeu.
        ["Fortnite"] = (typeof(GamesPage), 9),
        ["Valorant"] = (typeof(GamesPage), 10),
        ["Wuwa"] = (typeof(GamesPage), 11),
        ["Zzz"] = (typeof(GamesPage), 12),
    };

    private static readonly string IconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");

    private readonly TrayIcon _tray;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private int _currentIndex = -1;
    private bool _quitting;

    public MainWindow(string? startPage = null)
    {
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

        // La recherche et les boutons apparence / langue sont dans la barre de titre :
        // ils doivent recevoir les clics au lieu de déplacer la fenêtre.
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarRegions();
        SearchBox.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TitleBarSwitches.SizeChanged += (_, _) => UpdateTitleBarRegions();

        Root.RequestedTheme = AppTheme.Current;
        AppTheme.ApplyCaptionButtons(AppWindow.TitleBar);
        UpdateSwitches();

        // Fermer la fenêtre la range dans la zone de notification : l'app (et le voile
        // de luminosité) continue de tourner. « Quitter » dans le menu de l'icône l'arrête.
        _tray = new TrayIcon(IconPath, "Manage Everything");
        _tray.OpenRequested += ShowFromTray;
        _tray.QuitRequested += Quit;
        _tray.ProfilesProvider = () => ProfileStore.Current.Profiles
            .Select(p => (p.Id, p.DisplayName, p.IsActive)).ToList();
        _tray.ProfileRequested += ApplyProfileFromTray;
        AppWindow.Closing += OnClosing;

        // Menu : nom du profil actif à côté de « Profils ».
        ProfileStore.ActiveChanged += UpdateProfileBadge;
        Loc.Changed += UpdateProfileBadge;
        UpdateProfileBadge();

        _clock.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clock.Start();
        Status.Start();

        // « --page Network » au lancement ouvre directement cette page.
        Select(startPage ?? "Profiles");

        _ = CheckForUpdateAsync();
        _ = LoadGameIconsAsync();

        // Au lancement, le focus va au menu plutôt qu'à la recherche (sinon le curseur y clignote).
        Root.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            new[] { ProfilesNav, SoundNav, DisplayNav, NetworkNav, WallpaperNav, AppsNav, OptimizationNav, FortniteNav, ValorantNav, WuwaNav, ZzzNav }
                .FirstOrDefault(n => n.IsChecked == true)?.Focus(FocusState.Programmatic));
    }

    /// <summary>État résumé du PC, affiché dans le menu et la barre d'état.</summary>
    public SystemStatus Status { get; }

    // ======================= Navigation =======================

    private void Nav_Checked(object sender, RoutedEventArgs e) => NavigateToSelection();

    private void NavigateToSelection()
    {
        var key = ProfilesNav.IsChecked == true ? "Profiles"
            : FortniteNav.IsChecked == true ? "Fortnite"
            : ValorantNav.IsChecked == true ? "Valorant"
            : WuwaNav.IsChecked == true ? "Wuwa"
            : ZzzNav.IsChecked == true ? "Zzz"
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

    /// <summary>Menu Divers : icône de chaque jeu installé à la place du glyphe manette.</summary>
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

    private void Select(string route)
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
            _ => SoundNav,
        };
        nav.IsChecked = true;
    }

    private void StatusItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string route)
            Select(route);
    }

    private async void OpenWindowsSettings_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:"));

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
            : SearchEntry.All.Where(e => e.Matches(query)).ToList();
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
            ?? SearchEntry.All.FirstOrDefault(e => args.QueryText.Trim().Length > 0 && e.Matches(args.QueryText.Trim()));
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

    /// <summary>Zones cliquables de la barre de titre (recherche, apparence, langue), en pixels physiques.</summary>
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
            .SetRegionRects(NonClientRegionKind.Passthrough, [Region(SearchBox), Region(TitleBarSwitches)]);
    }

    // ======================= Apparence et langue =======================

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        AppTheme.Current = AppTheme.IsLight ? ElementTheme.Dark : ElementTheme.Light;
        Root.RequestedTheme = AppTheme.Current;
        AppTheme.ApplyCaptionButtons(AppWindow.TitleBar);
        UpdateSwitches();
    }

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        // Les textes XAML marqués l:Tr.* se retraduisent seuls ; ceux calculés en code
        // (pages, barre d'état, recherche) sont relus : on recharge la page affichée.
        Loc.Language = Loc.IsEnglish ? "fr" : "en";
        UpdateSwitches();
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

    /// <summary>Icône et info-bulle des deux boutons : elles annoncent ce que fait le clic.</summary>
    private void UpdateSwitches()
    {
        ThemeIcon.Glyph = AppTheme.IsLight ? "" : ""; // lune : passer en sombre ; soleil : passer en clair
        var themeTip = AppTheme.IsLight ? Loc.T("Passer en apparence sombre") : Loc.T("Passer en apparence claire");
        ToolTipService.SetToolTip(ThemeButton, themeTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ThemeButton, themeTip);

        LanguageText.Text = Loc.IsEnglish ? "EN" : "FR";
        var languageTip = Loc.IsEnglish ? "Passer en français" : "Switch to English";
        ToolTipService.SetToolTip(LanguageButton, languageTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LanguageButton, languageTip);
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
    }

    // ======================= Mise à jour =======================

    private string? _updateUrl;

    private async Task CheckForUpdateAsync()
    {
        if (await Updater.CheckAsync() is not { } update)
            return;
        _updateUrl = update.Url;
        UpdateBar.Title = Loc.T("Mise à jour disponible");
        UpdateBar.Message = Loc.F("Version {0} (installée : {1})", update.Version, Updater.Current);
        UpdateButton.Content = Loc.T("Mettre à jour");
        UpdateBar.IsOpen = true;
    }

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
