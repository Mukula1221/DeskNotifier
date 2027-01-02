using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.Removal;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「移除 Desk Notifier」。由 <see cref="RemovalProgram"/> 打開，那時候主程式沒有在執行。</summary>
internal sealed partial class RemovalWindow : Window
{
    private readonly RemovalViewModel _removal;
    private readonly Appearance _look;

    /// <param name="removal">選項和結果。</param>
    /// <param name="look">使用者在主程式選的外觀。</param>
    public RemovalWindow(RemovalViewModel removal, Appearance look)
    {
        InitializeComponent();
        _removal = removal;
        _look = look;
        DataContext = removal;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        new LookManager(this).Apply(look);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 刪到一半關掉的話，使用者不知道刪了哪些
        if (_removal.IsRemoving) e.Cancel = true;
        base.OnClosing(e);
    }

    private async void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (_removal.Question is { } question && !await new ConfirmDialog(question, _look).ShowDialog<bool>(this)) return;
        await _removal.RemoveAsync();
    }

    private async void OnRetryClick(object? sender, RoutedEventArgs e) => await _removal.RemoveAsync();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ManualStep step } button || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(step.Command);
        button.Content = "已複製";
    }
}
