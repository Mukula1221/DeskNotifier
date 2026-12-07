using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>主視窗：左側選單是所有通知、每個插件、回收桶、插件和設定。關掉只是收起來，位置和大小留到程式結束。</summary>
internal sealed partial class MainWindow : Window
{
    private const int MaxPluginFileBytes = 100 * 1024 * 1024;

    private readonly LookManager _look;

    /// <param name="services">主程式的零件。</param>
    /// <param name="time">「5 分鐘前」這類文字用這個時間。</param>
    /// <param name="files">匯出和匯入設定時選檔案，null 的話用作業系統選擇檔案的視窗。測試傳假的進來。</param>
    /// <param name="pluginFiles">「從檔案安裝…」選插件檔，null 的話用作業系統選擇檔案的視窗。測試傳假的進來。</param>
    public MainWindow(AppServices services, TimeProvider time, IFilePicker? files = null, IFilePicker? pluginFiles = null)
    {
        InitializeComponent();
        ViewModel = new MainViewModel(
            services,
            time,
            files ?? new FilePicker(this, "設定檔", "json"),
            pluginFiles ?? new FilePicker(this, "插件檔", "dnplugin", MaxPluginFileBytes));
        DataContext = ViewModel;
        ViewModel.AllNotificationsNav.Icon = NavIcon("BellIcon");
        ViewModel.TrashNav.Icon = NavIcon("TrashIcon");
        ViewModel.PluginsNav.Icon = NavIcon("PlugIcon");
        ViewModel.SettingsNav.Icon = NavIcon("GearIcon");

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

            // 視窗收起來的時候，使用者可能在工作管理員改了開機啟動
            if (IsVisible && ViewModel.ShowsSettings) ViewModel.Settings.ReadStartup();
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

    private Geometry NavIcon(string key) =>
        this.TryFindResource(key, out var icon) && icon is Geometry geometry ? geometry : throw new InvalidOperationException($"找不到圖示 {key}。");

    private void ShowLook()
    {
        _look.Apply(ViewModel.Appearance);
        ViewModel.Notifications.Palette = _look.Colors;
    }
}
