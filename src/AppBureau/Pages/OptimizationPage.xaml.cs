using AppBureau.Optimization;
using AppBureau.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Pages;

public sealed partial class OptimizationPage : Page
{
    private Tweaks.Backup? _backup;

    public OptimizationPage()
    {
        InitializeComponent();
        FpsSwitch.IsOn = FpsOverlay.IsRunning; // Le compteur survit à la page.
        Loaded += async (_, _) => await LoadAsync();
    }

    private void FpsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!FpsSwitch.IsOn)
            FpsOverlay.Stop();
        else if (!FpsOverlay.Start())
        {
            FpsSwitch.IsOn = false;
            StatusText.Text = Loc.T("Compteur de FPS non lancé : l'autorisation administrateur a été refusée.");
        }
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var body = (UIElement)FindName((string)button.Tag);
        var open = body.Visibility == Visibility.Collapsed;
        body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ((FontIcon)((StackPanel)button.Content).Children[0]).Glyph = open ? "" : "";
    }

    private async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            PerformanceList.Text = Bullets(await Tweaks.PerformanceAsync());
            NetworkList.Text = Bullets(await Tweaks.NetworkAsync());

            // Pas de sauvegarde : on l'impose avant toute optimisation (pas de bouton pour refuser).
            _backup = Tweaks.LoadBackup();
            if (_backup is null)
            {
                await ForceBackupDialogAsync();
                _backup = await Tweaks.SaveBackupAsync();
                StatusText.Text = Loc.T("Sauvegarde enregistrée.");
            }
        });
        UpdateBackup();
    }

    private async Task ForceBackupDialogAsync()
    {
        var dialog = new ContentDialog
        {
            RequestedTheme = AppTheme.Current,
            XamlRoot = XamlRoot,
            Title = Loc.T("Sauvegarder tes réglages actuels"),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Loc.T("Avant d'optimiser, l'app enregistre l'état actuel de tous les réglages touchés par les profils. Si le résultat ne te plaît pas, « Restaurer la sauvegarde » remet tout comme avant."),
            },
            PrimaryButtonText = Loc.T("Enregistrer la sauvegarde"),
            DefaultButton = ContentDialogButton.Primary,
        };
        // Échap ferme le dialogue sans réponse : on le rouvre jusqu'à l'accord.
        while (await dialog.ShowAsync() != ContentDialogResult.Primary) { }
    }

    private async void ApplyPerformance_Click(object sender, RoutedEventArgs e) =>
        await ApplyAsync(await Tweaks.PerformanceAsync(), "Performance");

    private async void ApplyNetwork_Click(object sender, RoutedEventArgs e) =>
        await ApplyAsync(await Tweaks.NetworkAsync(), "Réseau");

    private Task ApplyAsync(List<Tweak> tweaks, string name) => RunAsync(async () =>
    {
        StatusText.Text = Loc.F("Application du profil {0}…", Loc.T(name));
        var (done, total) = await Tweaks.ApplyProfileAsync(tweaks);
        StatusText.Text = done == total
            ? Loc.F("Profil {0} appliqué ({1} réglages).", Loc.T(name), total)
            : Loc.F("Profil {0} : {1} réglages sur {2} appliqués (invite administrateur refusée ou réglage bloqué).", Loc.T(name), done, total);
    });

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_backup is null)
            return;
        await RunAsync(async () =>
        {
            var (done, total) = await Tweaks.RestoreAsync(_backup);
            if (done == total)
            {
                _backup = null;
                StatusText.Text = Loc.T("Réglages d'origine restaurés. Une nouvelle sauvegarde sera demandée à la prochaine ouverture.");
            }
            else
                StatusText.Text = Loc.F("{0} réglages sur {1} restaurés : la sauvegarde est gardée, réessaie.", done, total);
        });
        UpdateBackup();
    }

    private async Task RunAsync(Func<Task> action)
    {
        Busy.IsActive = true;
        PerformanceButton.IsEnabled = NetworkButton.IsEnabled = RestoreButton.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            Busy.IsActive = false;
            PerformanceButton.IsEnabled = NetworkButton.IsEnabled = _backup is not null;
            RestoreButton.IsEnabled = _backup is not null;
        }
    }

    private void UpdateBackup() => BackupText.Text = _backup is null
        ? Loc.T("Aucune sauvegarde")
        : Loc.F("Sauvegarde du {0}", _backup.Date.ToString("g", Loc.Culture));

    private static string Bullets(IEnumerable<Tweak> tweaks) =>
        string.Join("\n", tweaks.Select(t => "•  " + Loc.T(t.Label)).Distinct());
}
