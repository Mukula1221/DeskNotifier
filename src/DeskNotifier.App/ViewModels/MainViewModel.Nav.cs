using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using DeskKit.UI;
using DeskNotifier.Core;

namespace DeskNotifier.App.ViewModels;

// 左側選單中間的插件和群組：怎麼排、數字、使用者拖動和改名
public sealed partial class MainViewModel
{
    private readonly ObservableCollection<SideNavItem> _nav;

    // 插件那幾列各是「插件」畫面的哪一個，名稱和連線 Id 從那裡讀
    private readonly Dictionary<SideNavItem, PluginItemViewModel> _pluginRows = [];
    private NavLayout _layout;

    // 現在的排法是從哪一份設定來的。匯入設定之後不一樣，要重排
    private AppSettings _shownSettings;

    // 沒存進設定檔的排法。這次照樣有用，下一次存的時候一起存
    private NavLayout? _unsavedLayout;
    private Geometry? _groupIcon;
    private double _sideNavWidth;
    private bool _isSideNavCollapsed;

    /// <summary>左側選單展開時的寬度，改了就存起來。</summary>
    public double SideNavWidth
    {
        get => _sideNavWidth;
        set
        {
            if (SetProperty(ref _sideNavWidth, value)) Save(s => s with { SideNavWidth = value });
        }
    }

    /// <summary>左側選單收成只剩圖示，改了就存起來。</summary>
    public bool IsSideNavCollapsed
    {
        get => _isSideNavCollapsed;
        set
        {
            if (SetProperty(ref _isSideNavCollapsed, value)) Save(s => s with { IsSideNavCollapsed = value });
        }
    }

    /// <summary>左側選單的群組，由上到下。</summary>
    public IEnumerable<SideNavItem> NavGroups => _nav.Where(row => row.IsGroup);

    /// <summary>群組的圖示，左側選單收成只剩圖示時看得到。</summary>
    internal Geometry? GroupIcon
    {
        get => _groupIcon;
        set
        {
            _groupIcon = value;
            foreach (var group in NavGroups) group.Icon = value;
        }
    }

    /// <summary>這一列在哪個群組，不在群組裡是 null。</summary>
    public SideNavItem? GroupOf(SideNavItem item) => NavGroups.FirstOrDefault(group => group.Children.Contains(item));

    /// <summary>使用者把左側選單的列拖到別的地方放開。</summary>
    /// <param name="drop">拖了哪些列，放在哪裡。</param>
    public void Drop(SideNavDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);
        if (IdOf(drop.Target) is not { } target) return;
        var ids = IdsOf(drop.Items);
        MoveTo(drop.Place == SideNavPlace.Into ? _layout.AddTo(ids, target) : _layout.Move(ids, target, drop.Place == SideNavPlace.After));
    }

    /// <summary>這幾個插件組成新的群組。</summary>
    /// <param name="items">插件，由上到下。</param>
    /// <returns>新的群組，接著要讓使用者取名稱。不能放進群組的是 null。</returns>
    public SideNavItem? NewGroup(IReadOnlyList<SideNavItem> items)
    {
        var (layout, groupId) = _layout.NewGroup(IdsOf(items));
        MoveTo(layout);
        return NavGroups.FirstOrDefault(group => group.Key == groupId);
    }

    /// <summary>把插件放進群組的最後面。</summary>
    public void AddToGroup(IReadOnlyList<SideNavItem> items, SideNavItem group)
    {
        if (IdOf(group) is { } groupId) MoveTo(_layout.AddTo(IdsOf(items), groupId));
    }

    /// <summary>把插件移出群組，放在群組的後面。</summary>
    public void TakeOutOfGroup(SideNavItem item)
    {
        if (IdOf(item) is { } id) MoveTo(_layout.TakeOut(id));
    }

    /// <summary>解散群組，插件留在原本的地方。</summary>
    public void Dissolve(SideNavItem group)
    {
        if (IdOf(group) is { } id) MoveTo(_layout.Dissolve(id));
    }

    /// <summary>使用者改好群組的名稱。</summary>
    public void Rename(SideNavRename rename)
    {
        ArgumentNullException.ThrowIfNull(rename);
        if (IdOf(rename.Item) is { } id) MoveTo(_layout.Rename(id, rename.Text));
    }

    /// <summary>能不能往上或往下一格。群組裡的插件只在群組裡換順序。</summary>
    /// <param name="item">插件或群組。</param>
    /// <param name="step">-1 是往上，1 是往下。</param>
    public bool CanShift(SideNavItem item, int step) => IdOf(item) is { } id && _layout.CanShift(id, step);

    /// <summary>往上或往下一格，和旁邊的換位置。</summary>
    /// <param name="item">插件或群組。</param>
    /// <param name="step">-1 是往上，1 是往下。</param>
    public void Shift(SideNavItem item, int step)
    {
        if (IdOf(item) is { } id) MoveTo(_layout.Shift(id, step));
    }

    /// <summary>這一列是「插件」畫面的哪一個，不是插件的是 null。</summary>
    public PluginItemViewModel? PluginOf(SideNavItem item) => _pluginRows.GetValueOrDefault(item);

    /// <summary>「重新整理」這個插件或群組。換到那裡的清單，才看得到正在檢查和結果。</summary>
    public void Refresh(SideNavItem item)
    {
        SelectedNav = item;
        Notifications.CloseReading();
        Notifications.RefreshCommand.Execute(null);
    }

    /// <summary>「打開網頁」打開的網址，和清單上方的一樣，看 <see cref="NotificationsViewModel.Website"/>。沒有是 null。</summary>
    public Uri? WebsiteOf(SideNavItem item) => Notifications.WebsiteOf(PlaceOf(item));

    /// <summary>「打開網頁」。</summary>
    public void OpenWebsite(SideNavItem item)
    {
        if (WebsiteOf(item) is { } website) _services.OpenLink(website);
    }

    /// <summary>這個插件或群組的未讀全部標成已讀。</summary>
    public void MarkAllRead(SideNavItem item) => Notifications.MarkAllRead(ConnectionsOf(item));

    /// <summary>「不跳通知」或「恢復跳通知」。存不進去的話換到「插件」畫面，原因寫在那裡。</summary>
    public async Task ToggleMuteAsync(SideNavItem item)
    {
        if (PluginOf(item) is not { Entry: { } entry, MuteState.IsEnabled: true } plugin) return;
        try
        {
            await _services.Plugins.SetToastsMutedAsync(entry.ConnectionId, !entry.MutesToasts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Log.Write("畫面", ex);
            ShowPlugin(plugin);
            if (Plugins.Detail is { } detail && detail.IsOf(entry)) detail.Problem = SettingsMessages.NotSaved;
        }
    }

    /// <summary>「插件設定」：換到「插件」畫面並選到這一個。正在改別的插件還沒存的話，先問要不要放棄修改。</summary>
    public void ShowPlugin(PluginItemViewModel plugin)
    {
        CurrentPage = Page.Plugins;
        Plugins.Select(plugin);
    }

    // 先放好再拿掉。同一列從群組搬到外面時，中間不會消失，畫面上才會滑過去，不是重新出現
    private static void Place(ObservableCollection<SideNavItem> rows, List<SideNavItem> wanted)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = rows.IndexOf(wanted[i]);
            if (at < 0) rows.Insert(i, wanted[i]);
            else if (at != i) rows.Move(at, i);
        }
    }

    private static void Trim(ObservableCollection<SideNavItem> rows, int count)
    {
        while (rows.Count > count) rows.RemoveAt(rows.Count - 1);
    }

    private void MoveTo(NavLayout layout)
    {
        if (ReferenceEquals(layout, _layout)) return;
        _unsavedLayout = Save(s => layout.SaveTo(s)) ? null : layout;
        ShowPluginRows();
    }

    // 插件自己的，或群組裡全部的連線
    private List<string> ConnectionsOf(SideNavItem item) => IdsOf(item.IsGroup ? item.Children : [item]);

    private List<string> IdsOf(IEnumerable<SideNavItem> items) => [.. items.Select(IdOf).OfType<string>()];

    // 排法用的識別碼：群組的，或連線的。還不知道連線的插件是 null，不能搬
    private string? IdOf(SideNavItem item) => item.IsGroup ? item.Key : _pluginRows.GetValueOrDefault(item)?.ConnectionId;

    private ListPlace PlaceOf(SideNavItem item) =>
        item == TrashNav ? ListPlace.Trash
        : item == SnoozedNav ? ListPlace.Snoozed
        : item == StarredNav ? ListPlace.Starred
        : item.IsGroup ? ListPlace.Group(item.Key, item.Text, ConnectionsOf(item))
        : _pluginRows.TryGetValue(item, out var plugin) ? ListPlace.Plugin(plugin.ConnectionId, plugin.Name)
        : ListPlace.All;

    /// <summary>照「插件」畫面左欄和使用者的排法，重排插件和群組。同一個 Key 的留著原本那一列，選到的才不會跑掉。</summary>
    private void ShowPluginRows()
    {
        var old = new Dictionary<string, SideNavItem>();
        foreach (var row in _nav.Concat(_nav.SelectMany(group => group.Children))) old.TryAdd(row.Key, row);
        foreach (var plugin in _pluginRows.Values) plugin.PropertyChanged -= OnPluginChanged;
        _pluginRows.Clear();

        var connected = new Dictionary<string, SideNavItem>();
        var others = new List<SideNavItem>();
        for (var i = 0; i < Plugins.Items.Count; i++)
        {
            var plugin = Plugins.Items[i];
            if (plugin.IsLeftover) continue;

            // 沒有載入的那一份可能和載入好的插件同一個識別碼，也就是同一組連線。一組連線只列一列，留排前面的載入好的那一份
            var id = plugin.ConnectionId;
            if (id is not null && connected.ContainsKey(id)) continue;

            var key = id is not null ? $"plugin:{id}" : $"plugin#{i}";
            if (!old.TryGetValue(key, out var row)) row = new SideNavItem(key, plugin.Name) { CanDrag = id is not null };
            row.Text = plugin.Name;
            row.Icon = plugin.Icon;
            _pluginRows[row] = plugin;
            plugin.PropertyChanged += OnPluginChanged;
            if (id is not null) connected[id] = row;
            else others.Add(row);
        }

        _shownSettings = _services.Settings.Current;
        _layout = NavLayout.Of(_unsavedLayout?.SaveTo(_shownSettings) ?? _shownSettings, connected.Keys);

        var middle = new List<SideNavItem>();
        var children = new Dictionary<SideNavItem, List<SideNavItem>>();
        foreach (var entry in _layout.Entries)
        {
            if (entry.Group is not { } group)
            {
                middle.Add(connected[entry.Id]);
                continue;
            }

            if (!old.TryGetValue(group.Id, out var row))
            {
                row = new SideNavItem(group.Id, group.Name) { IsGroup = true, CanDrag = true, Icon = GroupIcon, IsExpanded = !group.IsCollapsed };
                row.PropertyChanged += OnGroupChanged;
            }

            row.Text = group.Name;
            row.IsExpanded = !group.IsCollapsed;
            children[row] = [.. group.Connections.Select(id => connected[id])];
            Place(row.Children, children[row]);
            middle.Add(row);
        }

        List<SideNavItem> wanted = [AllNotificationsNav, SnoozedNav, StarredNav, TrashNav, .. middle, .. others, PluginsNav, SettingsNav];
        Place(_nav, wanted);
        foreach (var row in _nav) Trim(row.Children, children.GetValueOrDefault(row)?.Count ?? 0);
        Trim(_nav, wanted.Count);
        ShowCounts();

        if (!_pluginRows.ContainsKey(_selectedNav) && !_nav.Contains(_selectedNav)) SelectedNav = AllNotificationsNav;
        else if (_currentPage == Page.Notifications) Notifications.Show(PlaceOf(_selectedNav));
    }

    // 「插件」畫面換清單時先清空再一個一個加，等加完再重排。清空的時候就拿掉的話，選到的插件會變成「所有通知」
    private void OnPluginItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => _pluginRowsUpdate.Request();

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

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SideNavItem.IsExpanded) || sender is not SideNavItem row) return;
        if (_layout.FindGroup(row.Key) is { } group && group.IsCollapsed == row.IsExpanded) MoveTo(_layout.Collapse(row.Key, !row.IsExpanded));
    }

    // 匯入設定之後，群組和順序可能不一樣了
    private void ShowNavSettings()
    {
        var current = _services.Settings.Current;
        if (ReferenceEquals(current.NavGroups, _shownSettings.NavGroups) && ReferenceEquals(current.NavOrder, _shownSettings.NavOrder)) return;
        _unsavedLayout = null;
        ShowPluginRows();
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
        foreach (var group in NavGroups) group.Count = group.Children.Sum(row => row.Count);
    }
}
