using Avalonia;
using Avalonia.Controls;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>主視窗：左側是通知、插件、設定三頁和插件的狀態。關掉只是收起來，位置和大小留到程式結束。</summary>
internal sealed partial class MainWindow : Window
{
    private readonly LookManager _look;

    /// <param name="services">主程式的零件。</param>
    /// <param name="time">「5 分鐘前」這類文字用這個時間。</param>
    public MainWindow(AppServices services, TimeProvider time)
    {
        InitializeComponent();
        ViewModel = new MainViewModel(services, time);
        DataContext = ViewModel;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        _look = new LookManager(this);
        ShowLook();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Appearance)) ShowLook();
        };

        // 「跟著系統」時，Windows 換明暗之後 LookManager 先換好顏色，再通知這裡
        ActualThemeVariantChanged += (_, _) => ViewModel.Notifications.Palette = _look.Colors;
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            ViewModel.Notifications.IsShown = IsVisible;
            ViewModel.Plugins.IsWindowShown = IsVisible;
        };
    }

    public MainViewModel ViewModel { get; }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 使用者按 X 只收起來，程式繼續常駐。選「結束」時是 ApplicationShutdown，要真的關掉
        if (e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.Dispose();
        base.OnClosed(e);
    }

    private void ShowLook()
    {
        _look.Apply(ViewModel.Appearance);
        ViewModel.Notifications.Palette = _look.Colors;
    }
}
