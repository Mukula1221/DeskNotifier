using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「插件」畫面，<c>DataContext</c> 是 <see cref="PluginsViewModel"/>。</summary>
internal sealed partial class PluginsView : UserControl
{
    public PluginsView() => InitializeComponent();

    private async void OnSaveClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "TestButton", detail => detail.SaveAsync());

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "TestButton", detail => detail.SaveOrEnableAsync());

    private async void OnTestClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "TestButton", detail => detail.TestAsync());

    private async void OnEnableClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.ToggleEnabledAsync());

    private async void OnRestartClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.RestartAsync());

    private async void OnMuteClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.ToggleMuteAsync());

    private async void OnDiscardClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "TestButton", detail =>
    {
        detail.Discard();
        return Task.CompletedTask;
    });

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(sender);
        await page.BrowseAsync(store => new PluginStoreDialog(store, page.Appearance, method).ShowDialog<bool>(owner));

        // 裝了第一個插件之後，畫面換成兩欄，原本按的按鈕不見了
        if (owner.FocusManager is { } focus && focus.GetFocusedElement() is null) FocusButton(method, "BrowseButton");
    }

    private async void OnInstallClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(sender);
        await page.InstallAsync(question => new InstallDialog(question, page.Appearance).ShowDialog<bool>(owner));

        // 安裝時整頁擋住，焦點跟著不見。回到「從檔案安裝…」，用鍵盤的人才不用從頭再走一次
        if (owner.FocusManager is { } focus && focus.GetFocusedElement() is null) FocusButton(method, "InstallButton");
    }

    private async void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(sender);
        await page.RemoveAsync(question => new ConfirmDialog(question, page.Appearance).ShowDialog<bool>(owner));

        // 選單關起來、移除時整頁擋住，焦點跟著不見。取消安裝的話那一列也不見了，沒有插件時改回「從檔案安裝…」
        if (owner.FocusManager is { } focus && focus.GetFocusedElement() is null) FocusButton(method, "MoreButton", "InstallButton");
    }

    private async void OnAddConnectionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page) return;

        var method = Focusing.MethodOf(sender);
        await page.AddConnectionAsync();

        // 換到新的那一列時，右欄整個換掉，焦點跟著不見
        if (TopLevel.GetTopLevel(this)?.FocusManager is { } focus && focus.GetFocusedElement() is null) FocusButton(method, "MoreButton");
    }

    private async void OnRemoveConnectionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(sender);
        await page.RemoveConnectionAsync(question => new ConfirmDialog(question, page.Appearance).ShowDialog<bool>(owner));
        if (owner.FocusManager is { } focus && focus.GetFocusedElement() is null) FocusButton(method, "MoreButton");
    }

    private void OnRestartAppClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PluginsViewModel page) page.Restart();
    }

    private void OnDiscardChangesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page) return;
        var method = Focusing.MethodOf(sender);
        page.DiscardChanges();
        FocusSelectedPlugin(page, method);
    }

    private void OnKeepEditingClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PluginsViewModel page) return;
        var method = Focusing.MethodOf(sender);
        page.KeepEditing();
        FocusSelectedPlugin(page, method);
    }

    // 有還沒存的修改時，PluginsViewModel 不會換插件，但是選項已經自己勾起來了。綁定不會把同樣的值再送一次，所以要在這裡改回去。
    // 等勾選全部改完再改，不然同一組的其他選項會又被取消
    private void OnPluginCheckedChanged(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        foreach (var option in this.GetVisualDescendants().OfType<RadioButton>())
        {
            if (option.DataContext is PluginItemViewModel item && option.IsChecked != item.IsSelected)
                option.SetCurrentValue(ToggleButton.IsCheckedProperty, item.IsSelected);
        }
    });

    /// <summary>把焦點移到 <paramref name="names"/> 裡第一個看得到的按鈕。</summary>
    private void FocusButton(NavigationMethod method, params string[] names)
    {
        // 清單剛換過的話，原本收起來的那一塊還沒排版，裡面的按鈕還沒建出來
        UpdateLayout();
        var buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        names.Select(name => buttons.FirstOrDefault(b => b.Name == name)).FirstOrDefault(b => b is not null)?.Focus(method);
    }

    /// <summary>
    /// 做完之後，按下去的按鈕可能變成不能按，選單項目也跟著選單關起來，焦點就跟著不見。移到 <paramref name="fallback"/>，用鍵盤的人才不用從頭再走一次。
    /// 使用者在等的時候自己移走了焦點就不動。
    /// </summary>
    private async Task RunAsync(object? sender, string fallback, Func<PluginDetailViewModel, Task> action)
    {
        if (sender is not Control { DataContext: PluginDetailViewModel detail } control) return;

        var method = Focusing.MethodOf(control);
        await action(detail);
        if (TopLevel.GetTopLevel(this)?.FocusManager is { } focus && focus.GetFocusedElement() is null)
            this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == fallback && b.IsEffectivelyVisible)?.Focus(method);
    }

    // 問題的說明收起來了，焦點回到選到的插件
    private void FocusSelectedPlugin(PluginsViewModel page, NavigationMethod method) =>
        this.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(r => r.DataContext == page.Selected)?.Focus(method);
}
