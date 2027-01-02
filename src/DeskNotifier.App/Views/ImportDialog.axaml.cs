using Avalonia.Controls;
using Avalonia.Interactivity;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>匯入設定前的預覽。用 <c>ShowDialog&lt;ImportAnswer&gt;</c> 打開，取消或關掉視窗是 <see cref="ImportAnswer.Cancel"/>。</summary>
internal sealed partial class ImportDialog : Window
{
    /// <param name="preview">匯入檔裡的每一組連線。視窗關掉時由呼叫的人 Dispose。</param>
    /// <param name="look">和主視窗一樣的外觀。</param>
    public ImportDialog(ImportViewModel preview, Appearance look)
    {
        InitializeComponent();
        DataContext = preview;
        preview.Answered += answer => Close(answer);

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        new LookManager(this).Apply(look);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(ImportAnswer.Cancel);
}
