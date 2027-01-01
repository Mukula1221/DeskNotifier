using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskKit.UI.Forms;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「插件」畫面，<c>DataContext</c> 是 <see cref="PluginsViewModel"/>。</summary>
internal sealed partial class PluginsView : UserControl
{
    public PluginsView()
    {
        InitializeComponent();
        ShownDetail.PropertyChanged += OnShownDetailChanged;
        foreach (var input in new RoutedEvent[] { PointerPressedEvent, KeyDownEvent, TextInputEvent })
            ShownDetail.AddHandler(input, OnInputToTheForm, RoutingStrategies.Tunnel);
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", async detail => ShowResult(sender, await detail.SaveAsync()));

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", async detail => ShowResult(sender, await detail.SaveOrEnableAsync()));

    private async void OnTestClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "TestButton", detail => detail.TestAsync());

    private async void OnEnableClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.ToggleEnabledAsync());

    private async void OnRestartClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.RestartAsync());

    private async void OnMuteClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail => detail.ToggleMuteAsync());

    private async void OnDiscardClick(object? sender, RoutedEventArgs e) => await RunAsync(sender, "MoreButton", detail =>
    {
        detail.Discard();
        return Task.CompletedTask;
    });

    private void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: PluginDetailViewModel detail } || Find<TextBox>("NameBox") is not { } box) return;
        detail.BeginRename();
        box.Focus();
        box.SelectAll();
    }

    private void OnNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || sender is not Control { DataContext: PluginDetailViewModel detail }) return;
        if (e.Key == Key.Enter) detail.EndRename();
        else detail.CancelRename();
        e.Handled = true;
        FocusButton(NavigationMethod.Tab, "RenameButton");
    }

    // 按了別的地方就是打好了，和檔案總管一樣。打開輸入框的右鍵選單也會失去焦點，那是要貼上
    private void OnNameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { ContextFlyout: not { IsOpen: true }, DataContext: PluginDetailViewModel detail }) detail.EndRename();
    }

    private void OnDetailScrolled(object? sender, ScrollChangedEventArgs e) =>
        Find<Border>("DetailHeader")?.Classes.Set("scrolled", sender is ScrollViewer { Offset.Y: > 0 });

    // 滑鼠停在長條上時，滾輪也要捲得動後面的表單
    private void OnFloatingBarWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Find<ScrollViewer>("DetailScroll")?.Presenter is not { } presenter) return;
        presenter.RaiseEvent(e);
        e.Handled = true;
    }

    // 正在儲存的表單過一下才變灰，在那之前也不能改，不然存好換成新的表單時會不見
    private void OnInputToTheForm(object? sender, RoutedEventArgs e)
    {
        if (ShownDetail.Content is PluginDetailViewModel { CanEdit: false } && e.Source is Visual source && Find<FormView>("DetailForm")?.IsVisualAncestorOf(source) == true)
            e.Handled = true;
    }

    // 兩個插件用的是同一組控制項，捲到哪裡、「已儲存」和長條不能留給下一個
    private void OnShownDetailChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ContentControl.ContentProperty) return;
        SavedBar.Close();
        if (Find<ScrollViewer>("DetailScroll") is { } scroll) scroll.Offset = default;
        if (e.NewValue is PluginDetailViewModel { ShowsBar: false } && Find<Border>("ActionBar") is { } bar) bar.IsVisible = false;
    }

    // 長條和「已儲存」在同一個位置，存好馬上又改一項時會疊在一起
    private void OnActionBarChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Entrance.IsOpenProperty && e.GetNewValue<bool>()) SavedBar.Close();
    }

    // 欄位有問題就不會存，那一格可能捲到看不到的地方了
    private void ShowResult(object? sender, string? saved)
    {
        if (saved is not null) SavedBar.Show(saved);
        else Find<FormView>("DetailForm")?.GoToFirstProblem(Focusing.MethodOf(sender));
    }

    // 焦點走到的欄位要捲到長條上面，不能被蓋住
    private void OnRequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (Find<Border>("ActionBar") is { IsVisible: true } bar) e.TargetRect = e.TargetRect.Inflate(new Thickness(0, 0, 0, bar.Bounds.Height + bar.Margin.Bottom + 4));
    }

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

    /// <summary>右欄裡的控制項。右欄是 DataTemplate，裡面的名稱不會變成欄位。</summary>
    private T? Find<T>(string name)
        where T : Control => ShownDetail.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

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
