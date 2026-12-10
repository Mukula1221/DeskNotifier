using Avalonia.Controls;
using Avalonia.Interactivity;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>稍後提醒的「自訂…」。用 <c>ShowDialog&lt;DateTimeOffset?&gt;</c> 打開，按「設定提醒」是提醒時間，取消或關掉視窗是 null。</summary>
internal sealed partial class SnoozeDialog : Window
{
    /// <param name="choice">輸入和預覽。</param>
    /// <param name="look">和主視窗一樣的外觀。</param>
    public SnoozeDialog(CustomSnoozeViewModel choice, Appearance look)
    {
        InitializeComponent();
        DataContext = choice;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        new LookManager(this).Apply(look);
    }

    // 小視窗開著時時間過了的話設不了，留著讓使用者看原因
    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CustomSnoozeViewModel choice && choice.Confirm() is { } at) Close(at);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
