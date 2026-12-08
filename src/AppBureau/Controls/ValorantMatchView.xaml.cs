using AppBureau.Games;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.Controls;

/// <summary>Détail d'une partie de l'onglet Carrière (déroulé, analyse, notes, tableau des scores).</summary>
public sealed partial class ValorantMatchView : UserControl
{
    private ValorantMatchViewModel? _match;

    public ValorantMatchView()
    {
        InitializeComponent();
    }

    /// <summary>Partie affichée ; null quand l'historique est à l'écran.</summary>
    public ValorantMatchViewModel? Match
    {
        get => _match;
        set
        {
            if (_match == value)
                return;
            _match = value;
            ApplyWidth(ActualWidth);
            Bindings.Update();
            Scroller.ChangeView(null, 0, null, true);
        }
    }

    // Légende de la frise (mêmes dégradés que les cases).
    public Brush WinFill => MatchFormat.WinFill;
    public Brush LossFill => MatchFormat.LossFill;

    private bool? _wide;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyWidth(e.NewSize.Width);

    /// <summary>
    /// Étroit (sous 820) : bilans l'un sous l'autre, tableau manche par manche sans « fin de manche » ni « achat ».
    /// </summary>
    private void ApplyWidth(double width)
    {
        if (width <= 0)
            return;
        var wide = width >= 820;
        if (_match is not null)
            _match.Layout.ShowShots = wide;
        if (wide == _wide)
            return;
        _wide = wide;
        TallyGrid.RowDefinitions.Clear();
        for (var i = 0; i < (wide ? 2 : 4); i++)
            TallyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TallyGrid.ColumnDefinitions.Clear();
        TallyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (wide)
            TallyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Ordre : camps, économie, armes, duels.
        for (var i = 0; i < TallyGrid.Children.Count; i++)
        {
            var card = (FrameworkElement)TallyGrid.Children[i];
            Grid.SetColumn(card, wide ? i % 2 : 0);
            Grid.SetRow(card, wide ? i / 2 : i);
        }
    }

    /// <summary>Retour à l'historique.</summary>
    public event EventHandler? Closed;

    private void Back_Click(object sender, RoutedEventArgs e) => Closed?.Invoke(this, EventArgs.Empty);

    private void Retry_Click(object sender, RoutedEventArgs e) => _ = _match?.LoadAsync();

    /// <summary>Clic sur un nom du tableau des scores : ouvrir sa carrière dans le Tracker (puuid, Riot ID).</summary>
    public event Action<string, string>? TrackRequested;

    private async void Player_Click(object sender, RoutedEventArgs e)
    {
        // ItemsRepeater ne remplit pas DataContext avec x:Bind : le joueur est passé par Tag.
        if (((FrameworkElement)sender).Tag is not MatchPlayerItem p)
            return;
        // Riot masque les pseudos dans le détail des parties : Riot ID relu par name-service (nom de l'agent si échec).
        var player = p.RiotId;
        if (!p.HasName)
        {
            try
            {
                var api = await ValorantStoreService.ConnectAsync(CancellationToken.None);
                if ((await ValorantLiveService.NamesAsync(api, [p.Puuid], CancellationToken.None)).TryGetValue(p.Puuid, out var name))
                    player = name;
            }
            catch (Exception)
            {
                // Riot Client fermé… : le Tracker s'ouvre quand même, titré du nom de l'agent.
            }
        }
        TrackRequested?.Invoke(p.Puuid, player);
    }
}
