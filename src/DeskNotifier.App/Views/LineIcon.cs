using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace DeskNotifier.App.Views;

/// <summary>線條圖示，照 24x24 的座標畫，線的顏色跟著旁邊的文字。沒有設 <c>Width</c>、<c>Height</c> 的話是 16x16。</summary>
internal sealed class LineIcon : Control
{
    private const double GridSize = 24;
    private const double DefaultSize = 16;
    private const double Thickness = 1.8;

    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<LineIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<LineIcon, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<LineIcon>();

    static LineIcon() => AffectsRender<LineIcon>(DataProperty, FillProperty, ForegroundProperty);

    /// <summary>圖示的形狀。null 就什麼都不畫。</summary>
    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>裡面塗的顏色，例如有星號的星星。null 就只畫線。</summary>
    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>線的顏色。</summary>
    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data) return;

        var scale = Math.Min(Bounds.Width, Bounds.Height) / GridSize;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(Fill, new Pen(Foreground, Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), data);
    }

    protected override Size MeasureOverride(Size availableSize) => new(DefaultSize, DefaultSize);
}
