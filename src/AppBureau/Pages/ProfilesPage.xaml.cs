using AppBureau.Profiles;
using AppBureau.Shell;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace AppBureau.Pages;

public sealed partial class ProfilesPage : Page
{
    public ProfilesPage()
    {
        ViewModel = new ProfilesViewModel();
        InitializeComponent();
    }

    public ProfilesViewModel ViewModel { get; }

    public bool IsNotEmpty(string? text) => !string.IsNullOrEmpty(text);
    public InfoBarSeverity SeverityOf(bool error) => error ? InfoBarSeverity.Warning : InfoBarSeverity.Success;

    // ======================= Cartes =======================

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Profile profile)
            await ViewModel.ApplyAsync(profile);
    }

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.StartNewAsync())
            await ShowEditorAsync(Loc.T("Nouveau profil"), isNew: true);
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Profile profile)
            return;
        ViewModel.StartEdit(profile);
        await ShowEditorAsync(Loc.T("Modifier le profil"), isNew: false);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Profile profile)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Loc.F("Supprimer « {0} » ?", profile.DisplayName),
            Content = Loc.T("Les réglages du PC ne changent pas."),
            PrimaryButtonText = Loc.T("Supprimer"),
            CloseButtonText = Loc.T("Annuler"),
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = AppTheme.Current,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            ViewModel.Delete(profile);
    }

    // ======================= Dialogue =======================

    private async Task ShowEditorAsync(string title, bool isNew)
    {
        EditDialog.Title = title;
        EditDialog.PrimaryButtonText = isNew ? Loc.T("Enregistrer") : Loc.T("Enregistrer les changements");
        EditDialog.CloseButtonText = Loc.T("Annuler");
        RecaptureLink.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;

        if (isNew)
            EditDialog.Opened += SelectName;
        if (await EditDialog.ShowAsync() == ContentDialogResult.Primary)
            ViewModel.CommitDraft();
        else
            ViewModel.CancelDraft();
        EditDialog.Opened -= SelectName;
    }

    private void SelectName(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    private void Glyph_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string glyph)
            ViewModel.SetGlyph(glyph);
        GlyphFlyout.Hide();
    }

    private async void Recapture_Click(object sender, RoutedEventArgs e) => await ViewModel.RecaptureDraftAsync();

    private void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AppEntry entry)
            ViewModel.RemoveApp(entry);
    }

    /// <summary>Menu « Ajouter une application » : parcourir, ou un programme ouvert.</summary>
    private async void AddApp_Click(object sender, RoutedEventArgs e)
    {
        var anchor = (FrameworkElement)sender;
        var menu = new MenuFlyout();
        var browse = new MenuFlyoutItem { Text = Loc.T("Parcourir…"), Icon = new FontIcon { Glyph = "" } };
        browse.Click += async (_, _) => await BrowseAsync();
        menu.Items.Add(browse);

        var running = await ProfilesViewModel.RunningAppsAsync();
        if (running.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(new MenuFlyoutItem { Text = Loc.T("Programmes ouverts"), IsEnabled = false });
            foreach (var app in running)
            {
                var item = new MenuFlyoutItem { Text = app.Name };
                ToolTipService.SetToolTip(item, app.ExePath);
                item.Click += (_, _) => ViewModel.AddApp(app.ExePath, app.Name);
                menu.Items.Add(item);
            }
        }
        menu.ShowAt(anchor);
    }

    private async Task BrowseAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add(".exe");
        picker.FileTypeFilter.Add(".lnk");
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        if (await picker.PickSingleFileAsync() is { } file)
            ViewModel.AddApp(file.Path, Path.GetFileNameWithoutExtension(file.Path));
    }
}
