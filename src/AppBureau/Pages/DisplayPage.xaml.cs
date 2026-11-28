using System.ComponentModel;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace AppBureau.Pages;

public sealed partial class DisplayPage : Page
{
    private const int RevertSeconds = 15;
    private const double ViewportMargin = 36;
    private const double TileGap = 6;

    private readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private string _layoutSignature = "";

    public DisplayPage()
    {
        ViewModel = new DisplayViewModel { ConfirmModeChange = ConfirmAsync };
        InitializeComponent();

        ViewModel.PropertyChanged += OnViewModelChanged;
        // La disposition peut changer ailleurs (Paramètres Windows, panneau NVIDIA) : on la relit.
        _layoutTimer.Tick += (_, _) => DrawLayout();
        Loaded += (_, _) => _layoutTimer.Start();
        // Schéma construit en code : il se redessine avec les couleurs de la nouvelle apparence.
        ActualThemeChanged += (_, _) => DrawLayout(force: true);
        Unloaded += (_, _) =>
        {
            _layoutTimer.Stop();
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.Dispose();
        };
    }

    public DisplayViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DisplayViewModel.SelectedMonitor))
            DrawLayout(force: true);
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => DrawLayout(force: true);

    private async void OpenDisplaySettings_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:display"));

    // ======================= Schéma de disposition =======================

    /// <summary>Dessine les écrans à l'échelle de leur position réelle sur le bureau.</summary>
    private void DrawLayout(bool force = false)
    {
        var monitors = ViewModel.Monitors
            .Select(m => (Monitor: m, Bounds: m.Bounds))
            .Where(x => x.Bounds is not null)
            .Select(x => (x.Monitor, Bounds: x.Bounds!.Value))
            .ToList();

        var signature = string.Join(";", monitors.Select(x => $"{x.Bounds}{x.Monitor.IsPrimary}{x.Monitor.Summary}"))
            + $"|{Viewport.ActualWidth}x{Viewport.ActualHeight}|{ViewModel.SelectedMonitor?.Number}";
        if (!force && signature == _layoutSignature)
            return;
        _layoutSignature = signature;

        LayoutCanvas.Children.Clear();
        if (monitors.Count == 0 || Viewport.ActualWidth < 2 * ViewportMargin || Viewport.ActualHeight < 2 * ViewportMargin)
            return;

        var minX = monitors.Min(x => x.Bounds.X);
        var minY = monitors.Min(x => x.Bounds.Y);
        var totalW = monitors.Max(x => x.Bounds.X + x.Bounds.Width) - minX;
        var totalH = monitors.Max(x => x.Bounds.Y + x.Bounds.Height) - minY;

        var scale = Math.Min(
            (Viewport.ActualWidth - 2 * ViewportMargin) / totalW,
            (Viewport.ActualHeight - 2 * ViewportMargin) / totalH);
        var offsetX = (Viewport.ActualWidth - totalW * scale) / 2;
        var offsetY = (Viewport.ActualHeight - totalH * scale) / 2;

        foreach (var (monitor, b) in monitors)
        {
            var tile = BuildTile(monitor, b.Width * scale - TileGap, b.Height * scale - TileGap);
            Canvas.SetLeft(tile, offsetX + (b.X - minX) * scale + TileGap / 2);
            Canvas.SetTop(tile, offsetY + (b.Y - minY) * scale + TileGap / 2);
            LayoutCanvas.Children.Add(tile);
        }
    }

    private FrameworkElement BuildTile(MonitorItem monitor, double width, double height)
    {
        var selected = ReferenceEquals(monitor, ViewModel.SelectedMonitor);
        var resting = selected
            ? Theme("AppAccentGlowBrush")
            : Theme("AppCardBrush");

        var tile = new Grid
        {
            Width = Math.Max(width, 40),
            Height = Math.Max(height, 30),
            CornerRadius = new CornerRadius(8),
            Background = resting,
            BorderBrush = selected ? Theme("AppAccentBrush") : Theme("AppCardBorderBrush"),
            BorderThickness = new Thickness(selected ? 2 : 1),
        };
        ToolTipService.SetToolTip(tile, $"{monitor.Name} · {monitor.Summary}");

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
        };
        content.Children.Add(new TextBlock
        {
            Text = monitor.NumberText,
            FontFamily = new FontFamily("Segoe UI Variable Display"),
            FontSize = Math.Clamp(height * 0.28, 18, 44),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = selected ? Theme("AppAccentBrush") : Theme("AppTextPrimaryBrush"),
        });
        if (height > 80 && width > 120)
        {
            content.Children.Add(new TextBlock
            {
                Text = monitor.Name,
                FontSize = 12,
                MaxWidth = width - 24,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Theme("AppTextPrimaryBrush"),
            });
            content.Children.Add(new TextBlock
            {
                Text = monitor.Summary,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Theme("AppTextTertiaryBrush"),
            });
        }
        tile.Children.Add(content);

        // L'écran principal porte la barre des tâches, comme dans Windows.
        if (monitor.IsPrimary)
        {
            tile.Children.Add(new Rectangle
            {
                Height = 4,
                Margin = new Thickness(width * 0.3, 0, width * 0.3, 6),
                RadiusX = 2,
                RadiusY = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                Fill = selected ? Theme("AppAccentBrush") : Theme("AppTextTertiaryBrush"),
            });
        }

        tile.PointerEntered += (_, _) => { if (!selected) tile.Background = Theme("AppCardHoverBrush"); };
        tile.PointerExited += (_, _) => tile.Background = resting;
        tile.Tapped += (_, _) => ViewModel.SelectedMonitor = monitor;
        return tile;
    }

    private static Brush Theme(string key) => Shell.AppTheme.Brush(key);

    // ======================= Confirmation des changements =======================

    /// <summary>« Garder ces paramètres ? » avec retour automatique après 15 s, comme Windows.</summary>
    private async Task<bool> ConfirmAsync()
    {
        var remaining = RevertSeconds;
        var message = new TextBlock { Text = Countdown(remaining), TextWrapping = TextWrapping.Wrap };

        var dialog = new ContentDialog
        {
            RequestedTheme = AppTheme.Current,
            XamlRoot = XamlRoot,
            Title = Loc.T("Garder ces paramètres d'affichage ?"),
            Content = message,
            PrimaryButtonText = Loc.T("Garder"),
            CloseButtonText = Loc.T("Rétablir"),
            DefaultButton = ContentDialogButton.Primary,
        };

        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            remaining--;
            message.Text = Countdown(remaining);
            if (remaining <= 0)
                dialog.Hide(); // Pas de réponse : on rétablit.
        };

        timer.Start();
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            timer.Stop();
        }
    }

    private static string Countdown(int seconds) =>
        Loc.F("Retour aux paramètres précédents dans {0} s.", seconds);
}
