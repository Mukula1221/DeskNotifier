using Avalonia.Controls;
using Avalonia.Interactivity;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>從插件檔安裝前的確認。用 <c>ShowDialog&lt;bool&gt;</c> 打開，按「安裝」是 true，取消或關掉視窗是 false。</summary>
internal sealed partial class InstallDialog : Window
{
    /// <param name="question">要裝的插件、版本和警告。</param>
    /// <param name="look">和主視窗一樣的外觀。</param>
    public InstallDialog(InstallViewModel question, Appearance look)
    {
        InitializeComponent();
        DataContext = question;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        new LookManager(this).Apply(look);
    }

    private void OnInstallClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
