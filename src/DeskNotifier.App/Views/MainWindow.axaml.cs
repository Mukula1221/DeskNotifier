using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskKit.Platform;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Transfer;

namespace DeskNotifier.App.Views;

/// <summary>主視窗：左側選單是所有通知、回收桶這些地方、每個插件和使用者分的群組、插件和設定。關掉只是收起來，下次打開的大小和位置都和關掉時一樣。</summary>
internal sealed partial class MainWindow : Window
{
    // 右邊的內容至少要這麼寬才排得下，左側選單拉寬之後視窗又變窄時先讓出位置
    private const double ContentWidth = WindowPlace.MinWidth - SideNav.DefaultPaneWidth;

    private readonly LookManager _look;
    private readonly Bitmap _icon;

    // 存成 IDisposable，關視窗時不用再判斷是不是 Windows
    private readonly IDisposable? _animation;

    /// <param name="services">主程式的零件。</param>
    /// <param name="time">「5 分鐘前」這類文字用這個時間。</param>
    /// <param name="files">匯出和匯入設定時選檔案，null 的話用作業系統選擇檔案的視窗。測試傳假的進來。</param>
    /// <param name="pluginFiles">「從檔案安裝…」選插件檔，null 的話用作業系統選擇檔案的視窗。測試傳假的進來。</param>
    /// <param name="effects">要不要用 Windows 11 的樣子：標題列延伸進視窗、Mica、跟著 Windows「動畫效果」設定的動畫。測試不開，截圖才穩定。</param>
    public MainWindow(AppServices services, TimeProvider time, IFilePicker? files = null, IFilePicker? pluginFiles = null, bool effects = false)
    {
        InitializeComponent();
        ViewModel = new MainViewModel(
            services,
            time,
            files ?? new FilePicker(this, "設定檔", "json"),
            pluginFiles ?? new FilePicker(this, "插件檔", "dnplugin", PluginPackage.MaxFileBytes));
        DataContext = ViewModel;
        ViewModel.Notifications.SavePicker = new SavePicker(this);
        Media.CreatePlayer = services.CreateVideoPlayer;
        ViewModel.AllNotificationsNav.Icon = Geometry.Parse(Tray.Bell);
        ViewModel.SnoozedNav.Icon = NavIcon("ClockIcon");
        ViewModel.StarredNav.Icon = NavIcon("StarIcon");
        ViewModel.TrashNav.Icon = NavIcon("TrashIcon");
        ViewModel.PluginsNav.Icon = NavIcon("PlugIcon");
        ViewModel.SettingsNav.Icon = NavIcon("GearIcon");
        ViewModel.GroupIcon = NavIcon("FolderIcon");

        // 和常駐圖示同一個圖案。執行檔的圖示是 Assets/DeskNotifier.ico，用同一個顏色畫的
        _icon = BadgeIcon.Draw(Tray.Normal, Tray.Bell, null);
        Icon = new WindowIcon(_icon);
        TitleIcon.Source = _icon;

        // 一定要在 InitializeComponent 之後，不然顏色可能會不見，而且沒有錯誤訊息
        _look = new LookManager(this);
        ShowLook();
        if (effects && OperatingSystem.IsWindows())
        {
            ExtendClientAreaToDecorationsHint = true;
            _look.Mica = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
            var animation = new ClientAreaAnimation();
            _animation = animation;
            _look.Motion = animation.IsOn;
            animation.Changed += on => Dispatcher.UIThread.Post(() => _look.Motion = on);
        }

        if (effects && OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, MacMenu.ForWindow(this));
            _look.Motion = !MacApp.ReducesMotion;
        }

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Appearance)) ShowLook();
        };

        // 「跟著系統」時，Windows 換明暗之後 LookManager 先換好顏色，再通知這裡
        ActualThemeVariantChanged += (_, _) => ShowPalette();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ClientSizeProperty)
            {
                Nav.WidthLimit = ClientSize.Width - ContentWidth;
                NotePlace();
            }

            if (e.Property != IsVisibleProperty) return;
            if (!IsVisible) SavePlace();
            ViewModel.Notifications.IsShown = IsVisible;
            ViewModel.Plugins.IsWindowShown = IsVisible;

            // 視窗收起來的時候，使用者可能在工作管理員改了開機啟動
            if (IsVisible && ViewModel.ShowsSettings) ViewModel.Settings.ReadStartup();
        };
        RestorePlace(services.Settings.Current);
    }

    public MainViewModel ViewModel { get; }

    /// <summary>換到「設定」畫面，接著做重新啟動之前還沒做完的匯入。</summary>
    /// <param name="pending">重新啟動之前留下來的匯入檔。</param>
    internal async void ContinueImport(PendingImport pending)
    {
        ViewModel.ShowSettings();
        await ViewModel.Settings.ContinueImportAsync(pending, preview => new ImportDialog(preview, ViewModel.Appearance).ShowDialog<ImportAnswer>(this));
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 選「結束」或關機時視窗可能還開著，不會先收起來
        SavePlace();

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
        _animation?.Dispose();
        _icon.Dispose();
        base.OnClosed(e);
    }

    private void OnNavInvoked(object? sender, SideNavItem item) => ViewModel.OnNavInvoked(item);

    private void OnNavDropped(object? sender, SideNavDrop drop) => ViewModel.Drop(drop);

    private void OnNavRenamed(object? sender, SideNavRename rename) => ViewModel.Rename(rename);

    private Geometry NavIcon(string key) =>
        this.TryFindResource(key, out var icon) && icon is Geometry geometry ? geometry : throw new InvalidOperationException($"找不到圖示 {key}。");

    private void ShowLook()
    {
        _look.Apply(ViewModel.Appearance);
        ShowPalette();
    }

    private void ShowPalette() => ViewModel.Notifications.Palette = ViewModel.Plugins.Palette = _look.Colors;
}
