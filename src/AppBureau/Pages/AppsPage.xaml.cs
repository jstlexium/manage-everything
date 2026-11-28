using System.Diagnostics;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Pages;

public sealed partial class AppsPage : Page
{
    public AppsPage()
    {
        ViewModel = new AppsViewModel();
        InitializeComponent();

        // L'horloge de balayage ne tourne que tant que la page est affichée.
        Loaded += (_, _) => ViewModel.Start();
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public AppsViewModel ViewModel { get; }

    public Visibility HasText(string? text) =>
        string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    private void SectionTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var startup = sender.Items.IndexOf(sender.SelectedItem) == 1;
        RunningPanel.Visibility = startup ? Visibility.Collapsed : Visibility.Visible;
        StartupPanel.Visibility = startup ? Visibility.Visible : Visibility.Collapsed;
        SubtitleText.Text = startup
            ? Loc.T("Les programmes qui se lancent tout seuls quand tu ouvres ta session")
            : Loc.T("Les programmes qui tournent en ce moment : ferme ceux dont tu n'as pas besoin");
    }

    private void OpenTaskManager_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunningAppItem item)
            await CloseAsync(item, force: item.NeedsForce);
    }

    private async void ForceClose_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunningAppItem item)
            await CloseAsync(item, force: true);
    }

    private async Task CloseAsync(RunningAppItem item, bool force)
    {
        // Forcer une fenêtre peut perdre un travail non enregistré : on demande d'abord.
        if (force && item.Kind == Apps.AppKind.Window)
        {
            var dialog = new ContentDialog
            {
                RequestedTheme = AppTheme.Current,
                XamlRoot = XamlRoot,
                Title = Loc.F("Forcer la fermeture de {0} ?", item.Name),
                Content = new TextBlock
                {
                    Text = Loc.T("Le programme est arrêté immédiatement : ce qui n'est pas enregistré sera perdu."),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = Loc.T("Forcer"),
                CloseButtonText = Loc.T("Annuler"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        await ViewModel.CloseAsync(item, force);
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is RunningAppItem item && File.Exists(item.ExePath))
            Process.Start("explorer.exe", $"/select,\"{item.ExePath}\"");
    }

    private async void RefreshStartup_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadStartupAsync();
}
