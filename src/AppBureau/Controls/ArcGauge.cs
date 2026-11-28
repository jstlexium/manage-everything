using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace AppBureau.Controls;

/// <summary>
/// Jauge en arc ouvert vers le bas (270°), comme un compteur : une piste et un arc
/// de valeur (0–100). Le contenu (valeur, unité…) se pose au centre.
/// </summary>
public sealed class ArcGauge : UserControl
{
    private const double StartAngle = 135;
    private const double Sweep = 270;

    private readonly Path _track = new() { StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Path _value = new() { StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly ContentPresenter _center = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public ArcGauge()
    {
        ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();

        var root = new Grid();
        root.Children.Add(_track);
        root.Children.Add(_value);
        root.Children.Add(_center);
        base.Content = root;
        SizeChanged += (_, _) => Redraw();
    }

    /// <summary>Piste et dégradé de l'arc, relus à chaque changement d'apparence.</summary>
    private void ApplyThemeBrushes()
    {
        _track.Stroke = Shell.AppTheme.Brush("AppMeterTrackBrush");
        _value.Stroke = new LinearGradientBrush
        {
            StartPoint = new Point(0, 1),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop { Color = (Windows.UI.Color)Shell.AppTheme.Resource("AppGaugeStartColor"), Offset = 0 },
                new GradientStop { Color = (Windows.UI.Color)Shell.AppTheme.Resource("AppGaugeEndColor"), Offset = 1 },
            },
        };
    }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ArcGauge),
        new PropertyMetadata(0.0, (d, _) => ((ArcGauge)d).Redraw()));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(ArcGauge),
        new PropertyMetadata(12.0, (d, _) => ((ArcGauge)d).Redraw()));

    public static readonly DependencyProperty CenterProperty = DependencyProperty.Register(
        nameof(Center), typeof(object), typeof(ArcGauge),
        new PropertyMetadata(null, (d, e) => ((ArcGauge)d)._center.Content = e.NewValue));

    /// <summary>Remplissage de l'arc, de 0 à 100.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    /// <summary>Ce qui s'affiche au centre de la jauge.</summary>
    public object? Center { get => GetValue(CenterProperty); set => SetValue(CenterProperty, value); }

    private void Redraw()
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0)
            return;

        var thickness = Thickness;
        var radius = (size - thickness) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);

        _track.StrokeThickness = _value.StrokeThickness = thickness;
        _track.Data = Arc(center, radius, Sweep);

        var fraction = Math.Clamp(Value / 100, 0, 1);
        _value.Data = fraction > 0.002 ? Arc(center, radius, Sweep * fraction) : null;
    }

    private static Geometry Arc(Point center, double radius, double sweep)
    {
        static Point On(Point c, double r, double degrees)
        {
            var rad = degrees * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }

        var figure = new PathFigure { StartPoint = On(center, radius, StartAngle), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = On(center, radius, StartAngle + sweep),
            Size = new Size(radius, radius),
            IsLargeArc = sweep > 180,
            SweepDirection = SweepDirection.Clockwise,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
