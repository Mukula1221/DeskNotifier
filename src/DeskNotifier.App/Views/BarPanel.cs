using Avalonia;
using Avalonia.Controls;

namespace DeskNotifier.App.Views;

/// <summary>長條裡的排法，第一個子項目是文字，第二個是按鈕。文字在左、按鈕在右，放不下時按鈕換到文字下面，一樣靠右。</summary>
internal sealed class BarPanel : Panel
{
    private const double Gap = 16;
    private const double LineGap = 8;

    // 文字很長的時候，按鈕旁邊還有這麼寬就留在旁邊，文字自己換行
    private const double EnoughForText = 200;

    private bool _isStacked;

    private Control Text => Children[0];

    private Control Buttons => Children[1];

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        Text.Measure(Size.Infinity);
        Buttons.Measure(new Size(width, double.PositiveInfinity));
        var besideButtons = width - Gap - Buttons.DesiredSize.Width;
        _isStacked = besideButtons < Math.Min(Text.DesiredSize.Width, EnoughForText);

        Text.Measure(new Size(_isStacked ? width : besideButtons, double.PositiveInfinity));
        var (text, buttons) = (Text.DesiredSize, Buttons.DesiredSize);
        return _isStacked
            ? new Size(Math.Max(text.Width, buttons.Width), text.Height + LineGap + buttons.Height)
            : new Size(text.Width + Gap + buttons.Width, Math.Max(text.Height, buttons.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (text, buttons) = (Text.DesiredSize, Buttons.DesiredSize);
        var left = Math.Max(0, finalSize.Width - buttons.Width);
        if (_isStacked)
        {
            Text.Arrange(new Rect(0, 0, finalSize.Width, text.Height));
            Buttons.Arrange(new Rect(left, text.Height + LineGap, buttons.Width, buttons.Height));
        }
        else
        {
            Text.Arrange(new Rect(0, 0, Math.Max(0, left - Gap), finalSize.Height));
            Buttons.Arrange(new Rect(left, 0, buttons.Width, finalSize.Height));
        }

        return finalSize;
    }
}
