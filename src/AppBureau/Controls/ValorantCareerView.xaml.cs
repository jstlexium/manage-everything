using System.Diagnostics;
using AppBureau.Games;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Controls;

/// <summary>Onglet « Carrière » de Valorant dans la page Jeux (rang, stats, historique des parties).</summary>
public sealed partial class ValorantCareerView : UserControl
{
    public ValorantCareerView()
    {
        InitializeComponent();
        MatchView.TrackRequested += (puuid, player) => TrackRequested?.Invoke(puuid, player);
    }

    public ValorantCareerViewModel Career { get; } = new();

    /// <summary>Nom cliqué dans le tableau des scores d'une partie : ouvrir sa carrière dans l'onglet Tracker.</summary>
    public event Action<string, string>? TrackRequested;

    private int _mode = -1;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyWidth(e.NewSize.Width);

    /// <summary>
    /// Mise en page selon la largeur, pour que rien ne se chevauche :
    /// ≥ 900 tout sur une ligne ; en dessous, profil sur deux lignes, tuiles en 3 × 2, agents et cartes l'un sous l'autre ;
    /// l'historique perd ADR / HS sous 860.
    /// </summary>
    private void ApplyWidth(double width)
    {
        Career.RowLayout.ShowShots = width >= 860;

        var mode = width >= 900 ? 0 : 1;
        if (mode == _mode)
            return;
        _mode = mode;
        var wide = mode == 0;

        // Profil
        Grid.SetColumnSpan(HeroName, wide ? 1 : 3);
        Grid.SetRow(RankBox, wide ? 0 : 1);
        Grid.SetColumn(RankBox, wide ? 1 : 0);
        Grid.SetRow(PeakBox, wide ? 0 : 1);
        Grid.SetColumn(PeakBox, wide ? 2 : 1);
        PeakBox.HorizontalAlignment = wide ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        HeroGrid.RowSpacing = wide ? 0 : 14;
        HeroBox.Height = wide ? 184 : 300;

        // Tuiles : 6 colonnes ou 3 × 2
        var columns = wide ? 6 : 3;
        StatsGrid.ColumnDefinitions.Clear();
        for (var i = 0; i < columns; i++)
            StatsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < StatsGrid.Children.Count; i++)
        {
            var tile = (FrameworkElement)StatsGrid.Children[i];
            Grid.SetColumn(tile, i % columns);
            Grid.SetRow(tile, i / columns);
        }
        StatsGrid.RowSpacing = wide ? 0 : 10;

        // Agents | cartes, ou l'un sous l'autre
        SplitGrid.ColumnDefinitions.Clear();
        SplitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (wide)
            SplitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(MapsBox, wide ? 1 : 0);
        Grid.SetRow(MapsBox, wide ? 0 : 1);
        SplitGrid.RowSpacing = wide ? 0 : 12;
    }

    private void Match_Click(object sender, RoutedEventArgs e)
    {
        // ItemsRepeater ne remplit pas DataContext avec x:Bind : la partie est passée par Tag.
        if (((FrameworkElement)sender).Tag is ValorantMatchItem row)
            Career.OpenMatch(row);
    }

    private void MatchView_Closed(object? sender, EventArgs e) => Career.CloseMatch();

    private async void OpenRiotClient_Click(object sender, RoutedEventArgs e)
    {
        if (ValorantStoreService.RiotClientPath() is not { } path)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
            return;
        }
        // Le temps qu'il démarre et reconnecte le compte, puis on relit.
        await Task.Delay(TimeSpan.FromSeconds(20));
        Career.Refresh();
    }
}
