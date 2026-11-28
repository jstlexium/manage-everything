using System.Diagnostics;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Pages;

public sealed partial class WallpaperPage : Page
{
    public WallpaperPage()
    {
        ViewModel = new WallpaperViewModel();
        Workshop = new WorkshopViewModel(ViewModel.IsWorkshopInstalled);
        Builtin = new WindowsWallpaperViewModel();
        ViewModel.LibraryChanged += Workshop.RefreshInstalled;
        InitializeComponent();

        // Wallpaper Engine vient d'être installé : la galerie intégrée n'est plus affichée.
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WallpaperViewModel.IsInstalled) && ViewModel.IsInstalled)
                Builtin.Stop();
        };

        Loaded += (_, _) =>
        {
            if (ViewModel.IsMissing)
            {
                SetupStoreCard();
                ShowMissingMode();
            }
            ViewModel.Start();
        };
        Unloaded += (_, _) =>
        {
            ViewModel.Dispose();
            Workshop.Dispose();
            Builtin.Dispose();
        };
    }

    public WallpaperViewModel ViewModel { get; }
    public WorkshopViewModel Workshop { get; }
    public WindowsWallpaperViewModel Builtin { get; }

    // ================= Sans Wallpaper Engine : choix et fonds intégrés =================

    private const string BuiltinMode = "builtin";

    /// <summary>Le choix (fonds intégrés / Wallpaper Engine), ou la galerie si les fonds intégrés ont été choisis.</summary>
    private void ShowMissingMode()
    {
        var builtin = AppSettings.Current.WallpaperMode == BuiltinMode;
        ChoicePanel.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;
        BuiltinPanel.Visibility = builtin ? Visibility.Visible : Visibility.Collapsed;
        BuiltinHeaderButtons.Visibility = BuiltinPanel.Visibility;
        MissingSubtitle.Text = builtin
            ? Loc.T("Clique sur une photo pour la mettre en fond, clic droit pour choisir l'écran")
            : Loc.T("Choisis comment changer ton fond d'écran");

        if (builtin)
        {
            Builtin.Start();
            return;
        }
        Builtin.Stop();

        var samples = Wallpaper.WindowsWallpaperService.LoadBuiltin();
        BuiltinDescription.Text = Loc.F("{0} photos de paysages (montagnes, aurores, forêts, mer, désert) fournies avec l'app, posées comme fond Windows.", samples.Count);
        var images = new[] { Sample1, Sample2, Sample3 };
        // Trois photos bien différentes : une montagne, une aurore, un coucher de soleil.
        var picks = new[] { "01.jpg", "06.jpg", "12.jpg" }
            .Select(f => samples.FirstOrDefault(s => Path.GetFileName(s.Path) == f))
            .OfType<Wallpaper.BuiltinWallpaper>()
            .ToList();
        for (var i = 0; i < images.Length && i < picks.Count; i++)
            images[i].Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(picks[i].Path)) { DecodePixelWidth = 260 };
    }

    private void UseBuiltin_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.WallpaperMode = BuiltinMode;
        AppSettings.Current.Save();
        ShowMissingMode();
    }

    private void BackToChoice_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.WallpaperMode = "";
        AppSettings.Current.Save();
        ShowMissingMode();
    }

    private void BuiltinCategory_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        Builtin.CategoryIndex = sender.Items.IndexOf(sender.SelectedItem);

    private async void Builtin_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BuiltinWallpaperItem item)
            await Builtin.ApplyAsync(item);
    }

    private async void BuiltinApply_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BuiltinWallpaperItem item)
            await Builtin.ApplyAsync(item);
    }

    private async void BuiltinSource_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BuiltinWallpaperItem item)
            await Windows.System.Launcher.LaunchUriAsync(new Uri(item.Info.Source));
    }

    /// <summary>« Mettre sur l'écran N » / « sur tous les écrans » dans le menu d'une photo.</summary>
    private void BuiltinMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu)
            return;
        foreach (var old in menu.Items.Where(i => i.Tag is ScreenMenuTag).ToList())
            menu.Items.Remove(old);

        var item = menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault()?.Tag as BuiltinWallpaperItem;
        if (item is null || Builtin.Screens.Count < 2)
            return;

        var at = 1;
        foreach (var screen in Builtin.Screens)
        {
            var entry = new MenuFlyoutItem
            {
                Text = Loc.F("Mettre sur l'écran {0}", screen.Index + 1),
                Tag = new ScreenMenuTag(),
                Icon = new FontIcon { Glyph = "" },
            };
            var index = screen.Index;
            entry.Click += async (_, _) => await Builtin.ApplyAsync(item, index);
            menu.Items.Insert(at++, entry);
        }
        var all = new MenuFlyoutItem
        {
            Text = Loc.T("Mettre sur tous les écrans"),
            Tag = new ScreenMenuTag(),
            Icon = new FontIcon { Glyph = "" },
        };
        all.Click += async (_, _) => await Builtin.ApplyAsync(item, MonitorChoice.All);
        menu.Items.Insert(at++, all);
        menu.Items.Insert(at, new MenuFlyoutSeparator { Tag = new ScreenMenuTag() });
    }

    /// <summary>N'importe quelle image du PC, sur l'écran visé.</summary>
    private async void PickImage_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail,
        };
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp" })
            picker.FileTypeFilter.Add(ext);
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        if (await picker.PickSingleFileAsync() is { } file)
            await Builtin.ApplyAsync(file.Path, Path.GetFileNameWithoutExtension(file.Path));
    }

    private void SectionTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var workshop = sender.Items.IndexOf(sender.SelectedItem) == 1;
        Library.Visibility = workshop ? Visibility.Collapsed : Visibility.Visible;
        LibraryToolbar.Visibility = Library.Visibility;
        WorkshopPanel.Visibility = workshop ? Visibility.Visible : Visibility.Collapsed;
        WorkshopToolbar.Visibility = WorkshopPanel.Visibility;
        // La sélection multiple ne concerne que la bibliothèque.
        if (workshop && SelectToggle.IsChecked == true)
            SelectToggle.IsChecked = false;
        SubtitleText.Text = workshop
            ? Loc.T("Cherche des fonds pas encore téléchargés ; ceux déjà installés s'appliquent en un clic")
            : Loc.T("Clique sur un fond pour l'appliquer, clic droit pour plus d'options");
        if (workshop)
            Workshop.EnsureStarted();
    }

    private void WorkshopTypeTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        Workshop.TypeIndex = sender.Items.IndexOf(sender.SelectedItem);

    private void WorkshopSearch_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            Workshop.NewSearch();
    }

    private async void Workshop_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not WorkshopItem item)
            return;
        // Déjà téléchargé : on l'applique. Sinon, sa page Steam (bouton « S'abonner »).
        if (item.IsInstalled && ViewModel.ApplyWorkshop(item.Id))
            return;
        await Windows.System.Launcher.LaunchUriAsync(Wallpaper.WorkshopService.SteamPage(item.Id));
    }

    private async void WorkshopSteam_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is WorkshopItem item)
            await Windows.System.Launcher.LaunchUriAsync(Wallpaper.WorkshopService.SteamPage(item.Id));
    }

    private async void WorkshopWeb_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is WorkshopItem item)
            await Windows.System.Launcher.LaunchUriAsync(Wallpaper.WorkshopService.WebPage(item.Id));
    }

    private void Library_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WallpaperItem item)
            ViewModel.Apply(item);
    }

    private void TypeTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ViewModel.TypeFilter = sender.Items.IndexOf(sender.SelectedItem);

    // ================= Sélection multiple / désabonnement =================

    private void SelectToggle_Changed(object sender, RoutedEventArgs e)
    {
        var on = SelectToggle.IsChecked == true;
        Library.SelectionMode = on ? ListViewSelectionMode.Multiple : ListViewSelectionMode.None;
        Library.IsItemClickEnabled = !on;
        SelectionBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void Library_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Fonds non désabonnables (affichés, ou pas du Workshop) : on refuse la case.
        foreach (var item in e.AddedItems.OfType<WallpaperItem>().Where(i => !WallpaperViewModel.CanUnsubscribe(i)).ToList())
            Library.SelectedItems.Remove(item);
        UpdateSelection();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in ViewModel.Items.Where(WallpaperViewModel.CanUnsubscribe))
            if (!Library.SelectedItems.Contains(item))
                Library.SelectedItems.Add(item);
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e) => Library.SelectedItems.Clear();

    private void UpdateSelection()
    {
        var n = Library.SelectedItems.Count;
        SelectionCount.Text = n switch
        {
            0 => Loc.T("Aucun fond sélectionné"),
            1 => Loc.T("1 fond sélectionné"),
            _ => Loc.F("{0} fonds sélectionnés", n),
        };
        UnsubscribeText.Text = n > 0 ? Loc.F("Se désabonner ({0})", n) : Loc.T("Se désabonner");
        UnsubscribeButton.IsEnabled = n > 0;
    }

    private async void Unsubscribe_Click(object sender, RoutedEventArgs e)
    {
        var items = Library.SelectedItems.OfType<WallpaperItem>().ToList();
        if (items.Count == 0)
            return;

        var names = string.Join("\n", items.Take(8).Select(i => "• " + i.Title));
        if (items.Count > 8)
            names += "\n" + Loc.F("… et {0} autre(s)", items.Count - 8);
        var dialog = new ContentDialog
        {
            RequestedTheme = AppTheme.Current,
            XamlRoot = XamlRoot,
            Title = items.Count == 1 ? Loc.T("Se désabonner de ce fond ?") : Loc.F("Se désabonner de {0} fonds ?", items.Count),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = names + "\n\n" + Loc.T("Steam les retire de ton compte et supprime leurs fichiers. Tu pourras te réabonner depuis le Workshop."),
            },
            PrimaryButtonText = Loc.T("Se désabonner"),
            CloseButtonText = Loc.T("Annuler"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        await ViewModel.UnsubscribeAsync(items);
        UpdateSelection();
    }

    private void Screen_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ScreenSlot screen)
            return;
        if (Builtin.Screens.Contains(screen))
            Builtin.SelectScreen(screen);
        else
            ViewModel.SelectScreen(screen);
    }

    /// <summary>Ajoute au menu d'une vignette « Mettre sur l'écran N » pour chaque écran, et « sur tous ».</summary>
    private void TileMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu)
            return;

        foreach (var old in menu.Items.Where(i => i.Tag is ScreenMenuTag).ToList())
            menu.Items.Remove(old);

        var item = menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault()?.Tag as WallpaperItem;
        if (item is null || ViewModel.Screens.Count < 2)
            return;

        var at = 1;
        foreach (var screen in ViewModel.Screens)
        {
            var entry = new MenuFlyoutItem
            {
                Text = Loc.F("Mettre sur l'écran {0}", screen.Index + 1),
                Tag = new ScreenMenuTag(),
                Icon = new FontIcon { Glyph = "" },
            };
            var index = screen.Index;
            entry.Click += (_, _) => ViewModel.Apply(item, index);
            menu.Items.Insert(at++, entry);
        }
        var all = new MenuFlyoutItem
        {
            Text = Loc.T("Mettre sur tous les écrans"),
            Tag = new ScreenMenuTag(),
            Icon = new FontIcon { Glyph = "" },
        };
        all.Click += (_, _) => ViewModel.Apply(item, MonitorChoice.All);
        menu.Items.Insert(at++, all);
        menu.Items.Insert(at, new MenuFlyoutSeparator { Tag = new ScreenMenuTag() });
    }

    private sealed class ScreenMenuTag;

    private void ApplyMenu_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            ViewModel.Apply(item);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.Info.Folder}\"") { UseShellExecute = true })?.Dispose();
    }

    private async void OpenWorkshop_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.Info.WorkshopId is { } id)
            await Windows.System.Launcher.LaunchUriAsync(new Uri($"steam://url/CommunityFilePage/{id}"));
    }

    private async void OpenWorkshopBrowse_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("steam://url/SteamWorkshopPage/431960"));

    private static bool HasSteam
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                return key?.GetValue("SteamExe") is string exe && File.Exists(exe.Replace('/', '\\'));
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Sans Wallpaper Engine : textes adaptés selon que Steam est installé ou non.</summary>
    private void SetupStoreCard()
    {
        var steam = HasSteam;
        StoreButtonText.Text = steam ? Loc.T("Voir sur Steam") : Loc.T("Voir la page de la boutique");
        StoreHint.Text = steam
            ? Loc.T("Achète-le et installe-le depuis Steam : cette page se mettra à jour toute seule.")
            : Loc.T("Il faut d'abord installer Steam (gratuit), puis Wallpaper Engine : cette page se mettra à jour toute seule.");
    }

    // Steam présent : la boutique s'ouvre dans le client. Sinon : la page web, d'où on peut aussi télécharger Steam.
    private async void OpenStore_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(HasSteam
            ? new Uri("steam://store/431960")
            : new Uri("https://store.steampowered.com/app/431960/"));

    private static WallpaperItem? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as WallpaperItem;
}
