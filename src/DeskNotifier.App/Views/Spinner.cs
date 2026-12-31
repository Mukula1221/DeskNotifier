using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskNotifier.App.Views;

/// <summary>讀取中的圖示：一圈淡色的底，上面一段主題色的弧。會不會轉由 <c>App.axaml</c> 的樣式決定，系統關掉動畫時不轉。</summary>
internal sealed class Spinner : Control
{
    private const double Thickness = 3.5;

    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<Spinner, IBrush?>(nameof(Track));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<Spinner, IBrush?>(nameof(Foreground));

    static Spinner() => AffectsRender<Spinner>(TrackProperty, ForegroundProperty);

    /// <summary>底下那一圈的顏色。</summary>
    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    /// <summary>弧的顏色。</summary>
    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var center = new Rect(Bounds.Size).Center;
        var radius = (Math.Min(Bounds.Width, Bounds.Height) - Thickness) / 2;
        if (radius <= 0) return;

        context.DrawEllipse(null, new Pen(Track, Thickness), center, radius, radius);
        var arc = new StreamGeometry();
        using (var draw = arc.Open())
        {
            draw.BeginFigure(center + new Point(0, -radius), isFilled: false);
            draw.ArcTo(center + new Point(radius, 0), new Size(radius, radius), 0, isLargeArc: false, SweepDirection.Clockwise);
        }

        context.DrawGeometry(null, new Pen(Foreground, Thickness, lineCap: PenLineCap.Round), arc);
    }
}
