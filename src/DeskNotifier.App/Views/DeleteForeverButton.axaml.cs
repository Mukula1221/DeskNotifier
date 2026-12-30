using Avalonia.Controls;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>回收桶的「永久刪除」，<c>DataContext</c> 是 <see cref="NotificationStateViewModel"/>。清單的一列和閱讀畫面共用。要先問過才刪，所以由放這個按鈕的畫面處理 <c>Click</c>。</summary>
internal sealed partial class DeleteForeverButton : Button
{
    public DeleteForeverButton() => InitializeComponent();

    // 不寫的話樣式會找 DeleteForeverButton，一般按鈕的樣式都用不到
    protected override Type StyleKeyOverride => typeof(Button);
}
