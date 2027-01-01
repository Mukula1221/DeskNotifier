using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskNotifier.App.Views;

/// <summary>讀取中的圖示：一圈淡色的底，上面一段主題色的弧。會不會轉由 <c>App.axaml</c> 的樣式決定，系統關掉動畫時不轉。</summary>
internal sealed class Spinner : Control
{
    private const double MostThickness = 3.5;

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
        var size = Math.Min(Bounds.Width, Bounds.Height);

        // 放在按鈕裡的只有 16，線要跟著細，和旁邊的線條圖示一樣粗
        var thickness = Math.Min(MostThickness, size / 8);
        var radius = (size - thickness) / 2;
        if (radius <= 0) return;

        context.DrawEllipse(null, new Pen(Track, thickness), center, radius, radius);
        var arc = new StreamGeometry();
        using (var draw = arc.Open())
        {
            draw.BeginFigure(center + new Point(0, -radius), isFilled: false);
            draw.ArcTo(center + new Point(radius, 0), new Size(radius, radius), 0, isLargeArc: false, SweepDirection.Clockwise);
        }

        context.DrawGeometry(null, new Pen(Foreground, thickness, lineCap: PenLineCap.Round), arc);
    }
}
