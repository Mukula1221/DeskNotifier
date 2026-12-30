using Avalonia.Controls;

namespace DeskNotifier.App.Views;

/// <summary>「稍後提醒」，按了打開選時間的選單。選單用 <see cref="SnoozeMenu"/> 填。清單的一列和閱讀畫面共用。</summary>
internal sealed partial class SnoozeButton : Button
{
    public SnoozeButton() => InitializeComponent();

    // 不寫的話樣式會找 SnoozeButton，一般按鈕的樣式都用不到
    protected override Type StyleKeyOverride => typeof(Button);
}
