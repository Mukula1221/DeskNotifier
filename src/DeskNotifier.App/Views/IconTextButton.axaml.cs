using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskNotifier.App.Views;

/// <summary>
/// 圖示加文字的按鈕。文字是 <c>Content</c>，只收字串，圖示是 <see cref="Icon"/>。
/// 要只剩圖示時，用樣式把裡面的 <c>TextBlock.label</c> 藏起來，螢幕報讀照樣念 <c>Content</c>。
/// </summary>
internal sealed partial class IconTextButton : Button
{
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<IconTextButton, Geometry?>(nameof(Icon));

    public IconTextButton() => InitializeComponent();

    /// <summary>文字左邊的圖示，24x24 的線條，例如 App.axaml 的 <c>TrashIcon</c>。</summary>
    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    // 不寫的話樣式會找 IconTextButton，一般按鈕的樣式都用不到
    protected override Type StyleKeyOverride => typeof(Button);
}
