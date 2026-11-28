using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Pages;

public sealed partial class SoundPage : Page
{
    public SoundPage()
    {
        ViewModel = new SoundViewModel();
        InitializeComponent();

        // La page vit le temps d'une visite : l'horloge audio tourne seulement quand elle est affichée.
        Loaded += (_, _) =>
        {
            ApplyLayout(LoadHorizontal());
            ViewModel.Start();
        };
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public SoundViewModel ViewModel { get; }

    // ================= Disposition verticale / horizontale (mémorisée) =================

    private const string SettingsKey = @"Software\ManageEverything";
    private const string LayoutValue = "SoundLayout";

    private static bool LoadHorizontal()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey);
            return key?.GetValue(LayoutValue) as string == "horizontal";
        }
        catch
        {
            return false;
        }
    }

    private static void SaveHorizontal(bool horizontal)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey);
            key.SetValue(LayoutValue, horizontal ? "horizontal" : "vertical");
        }
        catch { }
    }

    private void ApplyLayout(bool horizontal)
    {
        HorizontalMixer.Visibility = horizontal ? Visibility.Visible : Visibility.Collapsed;
        VerticalMixer.Visibility = horizontal ? Visibility.Collapsed : Visibility.Visible;
        HorizontalModeButton.IsChecked = horizontal;
        VerticalModeButton.IsChecked = !horizontal;
    }

    private void VerticalMode_Click(object sender, RoutedEventArgs e)
    {
        ApplyLayout(false);
        SaveHorizontal(false);
    }

    private void HorizontalMode_Click(object sender, RoutedEventArgs e)
    {
        ApplyLayout(true);
        SaveHorizontal(true);
    }

    private void MasterMute_Click(object sender, RoutedEventArgs e) => ViewModel.Master?.ToggleMute();

    private async void OpenWindowsMixer_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:apps-volume"));
}
