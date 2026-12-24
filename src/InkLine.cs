using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LineArt;

/// <summary>Progress line that tapers at its tip, like the fold strokes in the finished line art.</summary>
public sealed class InkLine : FrameworkElement
{
    const double TaperLength = 72;
    static readonly Brush Ink = Frozen(new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x1D)));
    static readonly Pen Track = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0xB9, 0xC2, 0xCA))), 1));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(InkLine), new PropertyMetadata(0.0, (d, e) => ((InkLine)d).MoveTo((double)e.NewValue)));

    static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        "Shown", typeof(double), typeof(InkLine), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 to 100.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    void MoveTo(double value)
    {
        // Respects the Windows "Animation effects" setting.
        var duration = IsLoaded && SystemParameters.ClientAreaAnimation ? 220 : 0;
        BeginAnimation(ShownProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(duration)) { EasingFunction = new QuadraticEase() });
    }

    protected override void OnRender(DrawingContext dc)
    {
        double value = (double)GetValue(ShownProperty), y = ActualHeight / 2, x = ActualWidth * value / 100;
        dc.DrawLine(Track, new(0, y), new(ActualWidth, y));
        if (x < 1) return;
        var taper = value >= 100 ? 0 : Math.Min(x, TaperLength);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new(0, 0), true, true);
            c.LineTo(new(x - taper, 0), false, false);
            c.QuadraticBezierTo(new(x - taper / 2, 0), new(x, y), false, false);
            c.QuadraticBezierTo(new(x - taper / 2, ActualHeight), new(x - taper, ActualHeight), false, false);
            c.LineTo(new(0, ActualHeight), false, false);
        }
        dc.DrawGeometry(Ink, null, g);
    }

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
