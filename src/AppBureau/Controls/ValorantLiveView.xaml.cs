using System.Diagnostics;
using AppBureau.Games;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Controls;

/// <summary>Onglet « Live » de Valorant dans la page Jeux (joueurs de la partie en cours).</summary>
public sealed partial class ValorantLiveView : UserControl
{
    public ValorantLiveView()
    {
        InitializeComponent();
    }

    public ValorantLiveViewModel Live { get; } = new();

    private void OpenRiotClient_Click(object sender, RoutedEventArgs e)
    {
        if (ValorantStoreService.RiotClientPath() is not { } path)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }
}
