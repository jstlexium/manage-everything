using AppBureau.Controls;
using AppBureau.Games;
using AppBureau.Shell;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.Pages;

/// <summary>
/// Paramètres de l'application : comptes Riot (bascule par le Riot Client) et Epic, langue, thème.
/// Thème et langue passent par la fenêtre (MainWindow), qui relit les couleurs et recharge la page.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private bool _ready;

    public SettingsPage()
    {
        Valorant = new ValorantViewModel();
        InitializeComponent();
        RiotPicker.ViewModel = Valorant;

        LanguageChoice.SelectedIndex = Loc.IsEnglish ? 1 : 0;
        foreach (var palette in AppPalettes.All)
            ThemeChoice.Items.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Tag = palette,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(palette.Accent), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = Loc.T(palette.Name) },
                },
            });
        ThemeChoice.SelectedIndex = Array.IndexOf(AppPalettes.All, AppPalettes.Current);
        string[] gameNames = ["Fortnite", "Valorant", "Wuthering Waves", "Zenless Zone Zero"];
        for (var i = 0; i < gameNames.Length; i++)
        {
            var box = new CheckBox { Content = gameNames[i], Tag = AppSettings.GameRoutes[i], IsChecked = AppSettings.Current.ShownGames.Contains(AppSettings.GameRoutes[i]) };
            box.Checked += GameChoice_Changed;
            box.Unchecked += GameChoice_Changed;
            GameChoices.Children.Add(box);
        }
        UpdateGamesCount();
        UpdateEpic();
        UpdateDiscord();
        VersionText.Text = Loc.F("Version installée : {0}", Updater.Current);
        _ready = true;

        Loaded += (_, _) => { Valorant.Start(); CheckUpdate_Click(this, new RoutedEventArgs()); };
        Unloaded += (_, _) => Valorant.Dispose();
    }

    public ValorantViewModel Valorant { get; }

    private void ForgetRiot_Click(object sender, RoutedEventArgs e) => Valorant.ForgetSelected();

    // ---- Epic ----

    private void UpdateEpic(string? error = null)
    {
        var connected = EpicAccountService.IsConnected;
        EpicName.Text = connected ? EpicAccountService.SavedName ?? Loc.T("Compte Epic") : Loc.T("Aucun compte connecté");
        EpicStatus.Text = error ?? (connected ? Loc.T("V-Bucks, rang et stats Fortnite") : Loc.T("Connecte ton compte Epic pour tes V-Bucks, ton rang et tes stats Fortnite."));
        EpicConnectButton.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        EpicDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ConnectEpic_Click(object sender, RoutedEventArgs e)
    {
        if (await EpicLogin.ShowAsync(XamlRoot) is not { } code)
            return;
        EpicBusy.IsActive = true;
        EpicConnectButton.IsEnabled = false;
        string? error = null;
        try
        {
            await EpicAccountService.ConnectAsync(code, CancellationToken.None);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        EpicBusy.IsActive = false;
        EpicConnectButton.IsEnabled = true;
        UpdateEpic(error);
    }

    private async void DisconnectEpic_Click(object sender, RoutedEventArgs e)
    {
        await EpicAccountService.DisconnectAsync();
        UpdateEpic();
    }

    // ---- Discord ----

    private void UpdateDiscord(string? message = null)
    {
        var linked = DiscordAlerts.IsLinked;
        DiscordStatus.Text = message ?? (linked
            ? Loc.F("Lié (ID {0}) : le bot t'envoie un MP quand un de tes favoris Valorant ou Fortnite est en boutique.", AppSettings.Current.DiscordId ?? "")
            : Loc.T("Reçois un MP du bot Discord dès qu'un skin Valorant ou Fortnite que tu trackes arrive en boutique (en plus de la notification Windows)."));
        DiscordBadge.Text = Loc.T(linked ? "● Activé" : "○ Pas lié");
        DiscordBadge.Foreground = (Brush)Application.Current.Resources[linked ? "AppAccentBrush" : "AppTextTertiaryBrush"];
        DiscordLinkPanel.Visibility = linked ? Visibility.Collapsed : Visibility.Visible;
        DiscordUnlinkButton.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void DiscordCode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await DiscordAlerts.SendCodeAsync(DiscordIdBox.Text.Trim());
            UpdateDiscord(Loc.T("Code envoyé en MP par le bot Track Anything : tape-le à l'étape 4."));
        }
        catch (Exception ex)
        {
            UpdateDiscord(ex.Message);
        }
    }

    private async void DiscordVerify_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await DiscordAlerts.VerifyAsync(DiscordIdBox.Text.Trim(), DiscordCodeBox.Text);
            UpdateDiscord();
        }
        catch (Exception ex)
        {
            UpdateDiscord(ex.Message);
        }
    }

    private async void DiscordJoin_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri(DiscordAlerts.Invite));

    private void DiscordUnlink_Click(object sender, RoutedEventArgs e)
    {
        DiscordAlerts.Unlink();
        UpdateDiscord();
    }

    // ---- Mise à jour ----

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!Updater.IsRelease)
        {
            UpdateStatus.Text = Loc.T("Build de développement : pas de comparaison avec GitHub.");
            return;
        }
        UpdateBusy.IsActive = true;
        CheckUpdateButton.IsEnabled = false;
        UpdateStatus.Text = Loc.T("Vérification sur GitHub…");
        try
        {
            var (latest, url) = await Updater.LatestAsync();
            if (latest <= Updater.Current)
                UpdateStatus.Text = Loc.F("À jour (dernière version : {0})", latest);
            else if (url is null)
                UpdateStatus.Text = Loc.F("Version {0} publiée, mais sans setup à télécharger.", latest);
            else
            {
                UpdateStatus.Text = Loc.F("Version {0} disponible.", latest);
                MainWindow.Instance?.OfferUpdate(latest, url);
            }
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = Loc.F("Impossible de joindre GitHub : {0}", ex.Message);
        }
        UpdateBusy.IsActive = false;
        CheckUpdateButton.IsEnabled = true;
    }

    // ---- Jeux affichés ----

    private void GameChoice_Changed(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ShownGames = GameChoices.Children.OfType<CheckBox>()
            .Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
        AppSettings.Current.Save();
        MainWindow.Instance?.ApplyShownGames();
        UpdateGamesCount();
    }

    private void UpdateGamesCount() =>
        GamesCount.Text = Loc.F("{0} sur {1} dans le menu", AppSettings.Current.ShownGames.Count, AppSettings.GameRoutes.Length);

    // ---- Langue et thème ----

    private void LanguageChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && LanguageChoice.SelectedIndex >= 0)
            MainWindow.Instance?.SetLanguage(LanguageChoice.SelectedIndex == 1 ? "en" : "fr");
    }

    private void ThemeChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && (ThemeChoice.SelectedItem as FrameworkElement)?.Tag is AppPalettes.Palette palette)
            MainWindow.Instance?.ApplyPalette(palette);
    }

    private async void OpenWindowsSettings_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:"));
}
