using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace AppBureau.Pages;

public sealed partial class NetworkPage : Page
{
    public NetworkPage()
    {
        ViewModel = new NetworkViewModel { ConfirmLicense = ConfirmLicenseAsync };
        InitializeComponent();

        Loaded += (_, _) => ViewModel.Start();
        // Quitter la page arrête un test en cours (le dernier résultat est gardé).
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public NetworkViewModel ViewModel { get; }

    private void WifiTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ViewModel.ShowNearby = sender.Items.IndexOf(sender.SelectedItem) == 1;

    private async void OpenNetworkSettings_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-status"));

    private async void OpenLocationSettings_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-location"));

    /// <summary>Licence d'Ookla, présentée une fois avant le premier test.</summary>
    private async Task<bool> ConfirmLicenseAsync()
    {
        var text = new RichTextBlock { TextWrapping = TextWrapping.Wrap };
        var paragraph = new Paragraph();
        paragraph.Inlines.Add(new Run
        {
            Text = Loc.T("Le test utilise Speedtest CLI d'Ookla. Il n'est autorisé que pour un usage personnel et non commercial. "
                 + "Ookla recueille ton adresse IP et des informations sur ta connexion, qu'il peut partager avec des fournisseurs d'accès.") + "\n\n",
        });
        AddLink(paragraph, Loc.T("Contrat de licence"), "https://www.speedtest.net/about/eula");
        paragraph.Inlines.Add(new Run { Text = "  ·  " });
        AddLink(paragraph, Loc.T("Conditions d'utilisation"), "https://www.speedtest.net/about/terms");
        paragraph.Inlines.Add(new Run { Text = "  ·  " });
        AddLink(paragraph, Loc.T("Confidentialité"), "https://www.speedtest.net/about/privacy");
        text.Blocks.Add(paragraph);

        var dialog = new ContentDialog
        {
            RequestedTheme = AppTheme.Current,
            XamlRoot = XamlRoot,
            Title = Loc.T("Licence Speedtest by Ookla"),
            Content = text,
            PrimaryButtonText = Loc.T("J'accepte"),
            CloseButtonText = Loc.T("Annuler"),
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static void AddLink(Paragraph paragraph, string label, string url)
    {
        var link = new Hyperlink { NavigateUri = new Uri(url) };
        link.Inlines.Add(new Run { Text = label });
        paragraph.Inlines.Add(link);
    }
}
