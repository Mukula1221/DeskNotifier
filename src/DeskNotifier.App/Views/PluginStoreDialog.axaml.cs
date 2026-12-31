using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「可安裝插件」。用 <c>ShowDialog&lt;bool&gt;</c> 打開，按「重新啟動」是 true，關掉視窗是 false。</summary>
internal sealed partial class PluginStoreDialog : Window
{
    private readonly PluginStoreViewModel _store;

    // 使用者最近一次是用鍵盤還是滑鼠按按鈕，決定焦點移回來時要不要看得到外框
    private NavigationMethod _method;

    /// <param name="store">插件的清單和選到的插件。</param>
    /// <param name="look">和主視窗一樣的外觀。</param>
    /// <param name="method">用鍵盤還是滑鼠打開的。</param>
    public PluginStoreDialog(PluginStoreViewModel store, Appearance look, NavigationMethod method)
    {
        InitializeComponent();
        _store = store;
        _method = method;
        DataContext = store;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        new LookManager(this).Apply(look);

        // 右邊換插件時用的是同一塊捲動的地方，不移回最上面的話會停在上一個插件捲到的位置
        store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginStoreViewModel.Selected)) Details.Offset = default;
        };
        store.CloseRequested += Close;
        store.Refreshed += () => Dispatcher.UIThread.Post(KeepFocus);
        // 視窗變成使用中時 Avalonia 會換一次焦點，所以等換完再看
        Activated += (_, _) => Dispatcher.UIThread.Post(KeepFocus);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    // 按下去的按鈕會反灰或不見，焦點跟著不見。移到左邊選到的那一列，或「再試一次」，用鍵盤的人才不用從頭再走一次
    private void KeepFocus()
    {
        // 剛打開時拿到的還是主視窗的按鈕，只有在這個視窗裡面的才算
        if (!IsVisible || (FocusManager?.GetFocusedElement() is Visual focused && ReferenceEquals(GetTopLevel(focused), this))) return;

        // 內容剛換過，新的那一列還沒排版
        UpdateLayout();
        Control? target = RetryButton.IsEffectivelyVisible
            ? RetryButton
            : List.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault(r => ReferenceEquals(r.DataContext, _store.Selected));
        target?.Focus(_method);
    }

    private void OnActionClick(object? sender, RoutedEventArgs e) => _method = Focusing.MethodOf(sender);

    private void OnRestartClick(object? sender, RoutedEventArgs e) => Close(true);
}
