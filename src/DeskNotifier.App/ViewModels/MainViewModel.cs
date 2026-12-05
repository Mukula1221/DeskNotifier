using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Look;
using DeskKit.UI;

namespace DeskNotifier.App.ViewModels;

/// <summary>主視窗左側的三頁。</summary>
public enum Page
{
    /// <summary>還沒看的通知。</summary>
    Notifications,

    /// <summary>插件的設定。</summary>
    Plugins,

    /// <summary>程式的設定。</summary>
    Settings,
}

/// <summary>左側下方一個插件的狀態，例如「示範插件 正常」。</summary>
/// <param name="Text">插件名稱和狀態。</param>
/// <param name="IsOk">連上了，正常運作。</param>
/// <param name="NeedsAttention">連不上、需要重新登入或出錯已停止。</param>
public sealed record PluginStatus(string Text, bool IsOk, bool NeedsAttention);

/// <summary>
/// 主視窗：現在在哪一頁、插件的狀態、外觀，以及第一次執行、檔案壞掉、系統通知跳不出來的說明。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const string WelcomeTray = "關掉視窗後，程式會在右下角的工作列繼續執行。圖示可能收在「^」裡面，把它拖到工作列上就會一直看得到。";

    private readonly AppServices _services;
    private Page _currentPage;
    private IReadOnlyList<PluginStatus> _statuses;
    private Appearance _appearance;
    private bool _showsWelcome;
    private string? _brokenFiles;
    private string? _toastProblem;
    private bool _isDisposed;

    /// <param name="services">主程式的零件。</param>
    /// <param name="time">「5 分鐘前」這類文字用這個時間。</param>
    /// <param name="files">匯出和匯入設定時選檔案。</param>
    /// <param name="pluginFiles">「從檔案安裝…」選插件檔。</param>
    public MainViewModel(AppServices services, TimeProvider time, IFilePicker files, IFilePicker pluginFiles)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(time);

        _services = services;
        Notifications = new NotificationsViewModel(services.Notifications, services.Plugins, services.Settings, time);
        Plugins = new PluginsViewModel(services, pluginFiles);
        Settings = new SettingsViewModel(services, Plugins, files);
        DismissWelcomeCommand = new RelayCommand(DismissWelcome);
        DismissBrokenFilesCommand = new RelayCommand(() => BrokenFiles = null);

        _statuses = ReadStatuses();
        _appearance = services.Settings.Current.Appearance;
        _showsWelcome = !services.Settings.Current.HasSeenWelcome;
        _brokenFiles = DescribeBrokenFiles();
        _toastProblem = services.ToastProblem;

        services.Settings.Changed += OnSettingsChanged;
        services.Plugins.Changed += OnPluginsChanged;
        services.ToastProblemChanged += OnToastProblemChanged;
    }

    /// <summary>「通知」畫面。</summary>
    public NotificationsViewModel Notifications { get; }

    /// <summary>「插件」畫面。</summary>
    public PluginsViewModel Plugins { get; }

    /// <summary>「設定」畫面。</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>現在在哪一頁。</summary>
    public Page CurrentPage
    {
        get => _currentPage;
        set
        {
            if (!SetProperty(ref _currentPage, value)) return;
            Plugins.IsPageShown = value == Page.Plugins;
            if (value == Page.Settings) Settings.ReadStartup();
            OnPropertyChanged(nameof(ShowsNotifications));
            OnPropertyChanged(nameof(ShowsPlugins));
            OnPropertyChanged(nameof(ShowsSettings));
        }
    }

    /// <summary>在「通知」頁。設成 true 就換過去，給左側的選項綁定。</summary>
    public bool ShowsNotifications
    {
        get => CurrentPage == Page.Notifications;
        set => Choose(Page.Notifications, value);
    }

    /// <summary>在「插件」頁。</summary>
    public bool ShowsPlugins
    {
        get => CurrentPage == Page.Plugins;
        set => Choose(Page.Plugins, value);
    }

    /// <summary>在「設定」頁。</summary>
    public bool ShowsSettings
    {
        get => CurrentPage == Page.Settings;
        set => Choose(Page.Settings, value);
    }

    /// <summary>每個插件的狀態，順序和「插件」畫面一樣。</summary>
    public IReadOnlyList<PluginStatus> Statuses
    {
        get => _statuses;
        private set => SetProperty(ref _statuses, value);
    }

    /// <summary>設定裡的外觀，改了馬上跟著變。</summary>
    public Appearance Appearance
    {
        get => _appearance;
        private set => SetProperty(ref _appearance, value);
    }

    /// <summary>第一次執行的說明。開機啟動沒有登記成功的話，不說會自動啟動。</summary>
    public string WelcomeText => _services.StartupFailed
        ? WelcomeTray
        : WelcomeTray + "開機時會自動啟動，不要的話到「設定」關掉。";

    /// <summary>第一次執行，要說明常駐圖示在哪裡。</summary>
    public bool ShowsWelcome
    {
        get => _showsWelcome;
        private set => SetProperty(ref _showsWelcome, value);
    }

    /// <summary>啟動時哪些檔案壞掉了，一行一個。都沒有壞，或使用者按了「知道了」是 null。</summary>
    public string? BrokenFiles
    {
        get => _brokenFiles;
        private set => SetProperty(ref _brokenFiles, value);
    }

    /// <summary>系統通知、通知中心、通知清單或瀏覽器的問題，一行一種，和常駐圖示的說明一樣。沒有問題是 null。</summary>
    public string? ToastProblem
    {
        get => _toastProblem;
        private set => SetProperty(ref _toastProblem, value);
    }

    /// <summary>第一次執行的說明按了「知道了」。</summary>
    public IRelayCommand DismissWelcomeCommand { get; }

    /// <summary>檔案壞掉的說明按了「知道了」。</summary>
    public IRelayCommand DismissBrokenFilesCommand { get; }

    /// <summary>換到「通知」頁，例如點了合併的通知。</summary>
    public void ShowList() => CurrentPage = Page.Notifications;

    /// <summary>
    /// 換到「插件」頁並選到這組連線的插件，例如點了「需要重新登入」的通知。
    /// 正在改的插件還沒存的話，先問要不要放棄修改。不認得的連線只換頁。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    public void ShowConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        CurrentPage = Page.Plugins;
        Plugins.SelectConnection(connectionId);
    }

    /// <summary>不再跟著主程式的零件更新。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _services.Settings.Changed -= OnSettingsChanged;
        _services.Plugins.Changed -= OnPluginsChanged;
        _services.ToastProblemChanged -= OnToastProblemChanged;
        Notifications.Dispose();
        Plugins.Dispose();
        Settings.Dispose();
    }

    private void Choose(Page page, bool isChosen)
    {
        if (isChosen) CurrentPage = page;
    }

    private string? DescribeBrokenFiles()
    {
        var lines = new List<string>();
        if (_services.Settings.WasBroken) lines.Add("上次的設定讀不出來，已經用預設值重新開始");
        if (_services.NotificationsWereBroken) lines.Add("上次的通知清單讀不出來，已經從空的清單重新開始");
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private IReadOnlyList<PluginStatus> ReadStatuses() =>
        [.. _services.Plugins.Plugins.Select(p => new PluginStatus($"{p.DisplayName} {p.State.Label}", p.State.Condition == Core.Plugins.PluginCondition.Ok, p.State.NeedsAttention))];

    private void DismissWelcome()
    {
        ShowsWelcome = false;
        try
        {
            _services.Settings.Update(s => s with { HasSeenWelcome = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 這次已經收起來了。沒存到的話下次啟動會再說明一次，不影響使用
            _services.Log.Write("畫面", ex);
        }
    }

    // 下面三個事件可能在任何執行緒上觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void OnSettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        Appearance = _services.Settings.Current.Appearance;
    });

    private void OnPluginsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        Statuses = ReadStatuses();
    });

    private void OnToastProblemChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        ToastProblem = _services.ToastProblem;
    });
}
