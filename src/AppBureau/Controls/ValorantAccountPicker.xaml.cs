using System.ComponentModel;
using AppBureau.Games;
using AppBureau.Shell;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Controls;

/// <summary>
/// Sélecteur de comptes Valorant : bouton avec l'avatar du compte affiché, et une carte par compte dans le menu.
/// Rien ne se passe sans un clic (pas de sélection automatique).
/// </summary>
public sealed partial class ValorantAccountPicker : UserControl
{
    private ValorantViewModel? _vm;

    public ValorantAccountPicker()
    {
        InitializeComponent();
    }

    public ValorantViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null)
                _vm.PropertyChanged -= OnChanged;
            _vm = value;
            if (_vm is not null)
                _vm.PropertyChanged += OnChanged;
            UpdateCurrent();
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ValorantViewModel.SelectedAccount) or nameof(ValorantViewModel.AccountName) or nameof(ValorantViewModel.HasAccounts))
            UpdateCurrent();
    }

    private void UpdateCurrent()
    {
        var account = _vm?.SelectedAccount;
        CurrentName.Text = account?.GameName ?? Loc.T("Aucun compte");
        CurrentTag.Text = account?.TagLine ?? "";
        CurrentLine.Text = account is null ? Loc.T("Ouvre le Riot Client et connecte-toi") : account.StatusText + " · " + account.CardLine;
        CurrentInitial.Text = account?.Initial ?? "+";
        if (account is not null)
        {
            CurrentAvatar.Fill = account.AvatarBrush;
            CurrentDot.Fill = account.StatusBrush;
            CurrentDot.Visibility = Visibility.Visible;
        }
        else
        {
            CurrentDot.Visibility = Visibility.Collapsed;
        }
    }

    private void PickerFlyout_Opening(object? sender, object e)
    {
        var accounts = _vm?.Accounts.ToList() ?? [];
        AccountList.ItemsSource = accounts;
        EmptyText.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = accounts.Count == 0 ? "" : Loc.Plural(accounts.Count, "{0} compte", "{0} comptes");
        AddButton.Visibility = ValorantStoreService.RiotClientPath() is not null ? Visibility.Visible : Visibility.Collapsed;
        // Le compte affiché est mis en avant.
        AccountList.ElementPrepared -= OnPrepared;
        AccountList.ElementPrepared += OnPrepared;
    }

    private void OnPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Button { Tag: ValorantAccountItem account } button)
        {
            var selected = account.Puuid == _vm?.SelectedAccount?.Puuid;
            button.BorderBrush = selected ? AppTheme.Brush("AppAccentBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Background = selected ? AppTheme.Brush("AppAccentSubtleBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private void Account_Click(object sender, RoutedEventArgs e)
    {
        PickerFlyout.Hide();
        if (sender is FrameworkElement { Tag: ValorantAccountItem account })
            _vm?.Choose(account);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        PickerFlyout.Hide();
        _vm?.AddAccount();
    }
}
