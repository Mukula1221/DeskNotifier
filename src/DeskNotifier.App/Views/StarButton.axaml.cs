using Avalonia.Controls;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「加星號」「移除星號」，<c>DataContext</c> 是 <see cref="NotificationStateViewModel"/>。清單的一列和閱讀畫面共用。</summary>
internal sealed partial class StarButton : Button
{
    public StarButton() => InitializeComponent();

    // 不寫的話樣式會找 StarButton，一般按鈕的樣式都用不到
    protected override Type StyleKeyOverride => typeof(Button);
}
