using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Look;
using DeskKit.UI;

namespace DeskNotifier.App.ViewModels;

/// <summary>主視窗右邊顯示的那一頁。</summary>
public enum Page
{
    /// <summary>通知清單：所有通知、一個插件或回收桶。</summary>
    Notifications,

    /// <summary>插件的設定。</summary>
    Plugins,

    /// <summary>程式的設定。</summary>
    Settings,
}

/// <summary>
/// 主視窗：左側選單、現在在哪一頁、外觀，以及第一次執行、檔案壞掉、系統通知跳不出來的說明。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;

    // 插件那幾列各是「插件」畫面的哪一個，名稱和連線 Id 從那裡讀
    private readonly Dictionary<SideNavItem, PluginItemViewModel> _pluginRows = [];
    private SideNavItem _selectedNav;
    private Page _currentPage;
    private Appearance _appearance;
    private bool _showsWelcome;
    private string? _brokenFiles;
    private string? _toastProblem;
    private bool _isPluginRowsQueued;
    private int _isCountQueued;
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
        Notifications = new NotificationsViewModel(services.Notifications, services.Plugins, services.Settings, time, services.OpenLink);
        Plugins = new PluginsViewModel(services, pluginFiles);
        Settings = new SettingsViewModel(services, Plugins, files);
        DismissWelcomeCommand = new RelayCommand(DismissWelcome);
        DismissBrokenFilesCommand = new RelayCommand(() => BrokenFiles = null);

        AllNotificationsNav = new SideNavItem("all", "所有通知") { IsExpanded = !services.Settings.Current.IsAllNotificationsCollapsed };
        SnoozedNav = new SideNavItem("snoozed", "稍後提醒");
        StarredNav = new SideNavItem("starred", "已加星號");
        TrashNav = new SideNavItem("trash", "回收桶");
        PluginsNav = new SideNavItem("plugins", "插件") { StartsGroup = true, Count = services.Updates.UpdateCount };
        SettingsNav = new SideNavItem("settings", "設定");
        Nav = [AllNotificationsNav, SnoozedNav, StarredNav, TrashNav, PluginsNav, SettingsNav];
        _selectedNav = AllNotificationsNav;
        ShowPluginRows();

        _appearance = services.Settings.Current.Appearance;
        _showsWelcome = !services.Settings.Current.HasSeenWelcome;
        _brokenFiles = DescribeBrokenFiles();
        _toastProblem = services.ToastProblem;

        AllNotificationsNav.PropertyChanged += OnAllNotificationsChanged;
        Plugins.Items.CollectionChanged += OnPluginItemsChanged;
        services.Notifications.Changed += OnCenterChanged;
        services.Settings.Changed += OnSettingsChanged;
        services.ToastProblemChanged += OnToastProblemChanged;
        services.Updates.Changed += OnUpdatesChanged;
        Plugins.HostUpdateRequested += ShowHostUpdate;
    }

    /// <summary>「通知」畫面。</summary>
    public NotificationsViewModel Notifications { get; }

    /// <summary>「插件」畫面。</summary>
    public PluginsViewModel Plugins { get; }

    /// <summary>「設定」畫面。</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>
    /// 左側選單，由上到下是「所有通知」、「回收桶」、「插件」、「設定」，每個插件是「所有通知」底下的一列。
    /// 插件那幾列跟著「插件」畫面左欄，只少了上次啟動資料夾刪不掉的，同一組連線只列一列。改了名稱只改那一列；換了一批插件時，還在的插件留著同一列。
    /// </summary>
    public IReadOnlyList<SideNavItem> Nav { get; }

    /// <summary>
    /// 左側選單選到的那一列，選了就換頁：「所有通知」、插件和「回收桶」是「通知」頁，清單換成那個地方。
    /// 選到的插件從選單拿掉的話，改選「所有通知」。設成 null 不理會。
    /// </summary>
    public SideNavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            // SideNav 只在選到的最上層的列被拿掉時設成 null，這裡最上層的列不會拿掉
            if (value is null || !SetProperty(ref _selectedNav, value)) return;
            ShowSelected();
        }
    }

    /// <summary>現在在哪一頁。設成「通知」頁時，原本在看插件或回收桶的話留著，不然換到「所有通知」。</summary>
    public Page CurrentPage
    {
        get => _currentPage;
        set => SelectedNav = value switch
        {
            Page.Plugins => PluginsNav,
            Page.Settings => SettingsNav,
            _ => _currentPage == Page.Notifications ? _selectedNav : AllNotificationsNav,
        };
    }

    /// <summary>在「通知」頁。設成 true 就換過去。</summary>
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

    /// <summary>設定裡的外觀，改了馬上跟著變。</summary>
    public Appearance Appearance
    {
        get => _appearance;
        private set => SetProperty(ref _appearance, value);
    }

    /// <summary>第一次執行的說明。開機啟動沒有登記成功的話，不說會自動啟動。</summary>
    public string WelcomeText => _services.StartupFailed
        ? SystemText.Current.Tray
        : SystemText.Current.Tray + "開機時會自動啟動，不要的話到「設定」關掉。";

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

    /// <summary>左側選單的「所有通知」。</summary>
    internal SideNavItem AllNotificationsNav { get; }

    /// <summary>左側選單的「稍後提醒」。</summary>
    internal SideNavItem SnoozedNav { get; }

    /// <summary>左側選單的「已加星號」。旁邊不顯示數字。</summary>
    internal SideNavItem StarredNav { get; }

    /// <summary>左側選單的「回收桶」。</summary>
    internal SideNavItem TrashNav { get; }

    /// <summary>左側選單的「插件」。</summary>
    internal SideNavItem PluginsNav { get; }

    /// <summary>左側選單的「設定」。</summary>
    internal SideNavItem SettingsNav { get; }

    /// <summary>選到「所有通知」，例如點了合併的通知。</summary>
    public void ShowList() => SelectedNav = AllNotificationsNav;

    /// <summary>換到「設定」。</summary>
    public void ShowSettings() => SelectedNav = SettingsNav;

    /// <summary>
    /// 通知中心要使用者看通知清單，例如點了合併的通知，或要打開的那一則網址不能用。
    /// 視窗看得到，而且已經在看通知（所有通知、一個插件或回收桶）的話，留在原地，搜尋也不清掉。其他時候和 <see cref="ShowList"/> 一樣。
    /// </summary>
    public void ShowListOnRequest()
    {
        // 使用者在清單裡點開的那一則網址不能開，也會走到這裡，不能把人帶離開原本在看的地方
        if (ShowsNotifications && Notifications.IsShown) return;
        ShowList();
    }

    /// <summary>
    /// 換到「通知」頁，打開一則的閱讀畫面，例如點了那一則的系統通知。在目前的地方看得到那一則就留在原地，看不到就換到「所有通知」。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId">通知的 Id。</param>
    public void ShowItem(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        CurrentPage = Page.Notifications;
        Notifications.Read(connectionId, itemId, ShowList);
    }

    /// <summary>
    /// 使用者在左側選單點了一列，點已經選到的那一列也算。點的是通知的地方（所有通知、插件、回收桶）就關掉閱讀畫面，顯示那裡的清單。
    /// 「插件」和「設定」不關，換回來時閱讀畫面還在。
    /// </summary>
    /// <param name="item">點的那一列。</param>
    public void OnNavInvoked(SideNavItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item != PluginsNav && item != SettingsNav) Notifications.CloseReading();
    }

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

        AllNotificationsNav.PropertyChanged -= OnAllNotificationsChanged;
        Plugins.Items.CollectionChanged -= OnPluginItemsChanged;
        foreach (var plugin in _pluginRows.Values) plugin.PropertyChanged -= OnPluginChanged;
        _services.Notifications.Changed -= OnCenterChanged;
        _services.Settings.Changed -= OnSettingsChanged;
        _services.ToastProblemChanged -= OnToastProblemChanged;
        _services.Updates.Changed -= OnUpdatesChanged;
        Plugins.HostUpdateRequested -= ShowHostUpdate;
        Notifications.Dispose();
        Plugins.Dispose();
        Settings.Dispose();
    }

    // 用 Move 不用先拿掉再加回去：選到的那一列一離開 Children，SideNav 就會改選「所有通知」
    private static void Sync(ObservableCollection<SideNavItem> rows, List<SideNavItem> wanted)
    {
        var keep = wanted.ToHashSet();
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(rows[i])) rows.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var at = rows.IndexOf(wanted[i]);
            if (at < 0) rows.Insert(i, wanted[i]);
            else if (at != i) rows.Move(at, i);
        }
    }

    private void Choose(Page page, bool isChosen)
    {
        if (isChosen) CurrentPage = page;
    }

    // 「插件」畫面按了「更新主程式」
    private void ShowHostUpdate()
    {
        CurrentPage = Page.Settings;
        Settings.HostUpdate.RequestShow();
    }

    private void ShowSelected()
    {
        var page = _selectedNav == PluginsNav ? Page.Plugins
            : _selectedNav == SettingsNav ? Page.Settings
            : Page.Notifications;
        if (page == Page.Notifications) Notifications.Show(PlaceOf(_selectedNav));
        if (_currentPage == page) return;

        // 「已經是最新版」換到別的畫面再回來就消失，和插件的「都是最新版」一樣
        if (_currentPage == Page.Settings) _services.HostUpdates?.ClearFoundNothing();
        _currentPage = page;
        Plugins.IsPageShown = page == Page.Plugins;
        if (page == Page.Settings) Settings.ReadStartup();
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(ShowsNotifications));
        OnPropertyChanged(nameof(ShowsPlugins));
        OnPropertyChanged(nameof(ShowsSettings));
    }

    private ListPlace PlaceOf(SideNavItem item) =>
        item == TrashNav ? ListPlace.Trash
        : item == SnoozedNav ? ListPlace.Snoozed
        : item == StarredNav ? ListPlace.Starred
        : _pluginRows.TryGetValue(item, out var plugin) ? ListPlace.Plugin(plugin.ConnectionId, plugin.Name)
        : ListPlace.All;

    /// <summary>照「插件」畫面左欄重排插件那幾列。同一個 Key 的留著原本那一列，選到的才不會跑掉。</summary>
    private void ShowPluginRows()
    {
        var old = new Dictionary<string, SideNavItem>();
        foreach (var row in AllNotificationsNav.Children) old.TryAdd(row.Key, row);
        foreach (var plugin in _pluginRows.Values) plugin.PropertyChanged -= OnPluginChanged;
        _pluginRows.Clear();

        var rows = new List<SideNavItem>();
        var connections = new HashSet<string>();
        for (var i = 0; i < Plugins.Items.Count; i++)
        {
            var plugin = Plugins.Items[i];
            if (plugin.IsLeftover) continue;

            // 沒有載入的那一份可能和載入好的插件同一個識別碼，也就是同一組連線。一組連線只列一列，留排前面的載入好的那一份
            if (plugin.ConnectionId is { } connection && !connections.Add(connection)) continue;

            var key = plugin.ConnectionId is { } id ? $"plugin:{id}" : $"plugin#{i}";
            if (old.Remove(key, out var row))
            {
                row.Text = plugin.Name;
                row.Icon = plugin.Icon;
            }
            else
            {
                row = new SideNavItem(key, plugin.Name) { Icon = plugin.Icon };
            }

            _pluginRows[row] = plugin;
            plugin.PropertyChanged += OnPluginChanged;
            rows.Add(row);
        }

        Sync(AllNotificationsNav.Children, rows);
        ShowCounts();

        // 視窗在畫面上的話，SideNav 已經改選「所有通知」了。視窗還沒打開時 SideNav 不會管，要自己改
        if (!Nav.Contains(_selectedNav) && !_pluginRows.ContainsKey(_selectedNav)) SelectedNav = AllNotificationsNav;
        else if (_currentPage == Page.Notifications) Notifications.Show(PlaceOf(_selectedNav));
    }

    // 「插件」畫面換清單時先清空再一個一個加，等加完再重排。清空的時候就拿掉的話，選到的插件會被 SideNav 改選成「所有通知」
    private void OnPluginItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isPluginRowsQueued) return;
        _isPluginRowsQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isPluginRowsQueued = false;
            if (!_isDisposed) ShowPluginRows();
        });
    }

    private void OnPluginChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PluginItemViewModel.Name) || sender is not PluginItemViewModel plugin) return;
        foreach (var (row, rowPlugin) in _pluginRows)
        {
            if (rowPlugin != plugin) continue;
            row.Text = plugin.Name;
            if (row == _selectedNav) Notifications.Show(PlaceOf(row));
        }
    }

    // 可能在任何執行緒上觸發，所以排進畫面執行緒
    // 收件夾有上千則，算一次要走過全部。一連串的變化只排一次
    private void OnCenterChanged()
    {
        if (Interlocked.Exchange(ref _isCountQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _isCountQueued, 0);
            if (!_isDisposed) ShowCounts();
        });
    }

    private void ShowCounts()
    {
        var unread = new Dictionary<string, int>();
        var total = 0;
        foreach (var item in _services.Notifications.Inbox)
        {
            if (item.IsRead) continue;
            total++;
            unread[item.ConnectionId] = unread.GetValueOrDefault(item.ConnectionId) + 1;
        }

        AllNotificationsNav.Count = total;
        SnoozedNav.Count = _services.Notifications.Snoozed.Count;
        foreach (var (row, plugin) in _pluginRows)
            row.Count = plugin.ConnectionId is { } id ? unread.GetValueOrDefault(id) : 0;
    }

    private void OnAllNotificationsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SideNavItem.IsExpanded)) return;
        var isCollapsed = !AllNotificationsNav.IsExpanded;
        if (_services.Settings.Current.IsAllNotificationsCollapsed == isCollapsed) return;
        try
        {
            _services.Settings.Update(s => s with { IsAllNotificationsCollapsed = isCollapsed });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 這次已經收合或展開了。沒存到的話下次打開是上次存的樣子，不影響使用
            _services.Log.Write("畫面", ex);
        }
    }

    private string? DescribeBrokenFiles()
    {
        var lines = new List<string>();
        if (_services.Settings.WasBroken) lines.Add("上次的設定讀不出來，已經用預設值重新開始");
        if (_services.NotificationsWereBroken) lines.Add("上次的通知清單讀不出來，已經從空的清單重新開始");
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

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

    private void OnToastProblemChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        ToastProblem = _services.ToastProblem;
    });

    // 下載中每 100 毫秒就會觸發一次，數字沒變時 SideNavItem 不會重畫
    private void OnUpdatesChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        PluginsNav.Count = _services.Updates.UpdateCount;
    });
}
