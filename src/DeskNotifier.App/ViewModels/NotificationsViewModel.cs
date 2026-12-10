using System.Collections.ObjectModel;
using Avalonia.Collections;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一段，例如「今天」或「示範插件」。</summary>
public sealed class NotificationGroup : ObservableObject
{
    private string _title;

    internal NotificationGroup(string key, string title)
    {
        Key = key;
        _title = title;
    }

    /// <summary>段落的名稱。</summary>
    public string Title
    {
        get => _title;
        internal set => SetProperty(ref _title, value);
    }

    /// <summary>這一段的通知，新的在前。</summary>
    public ObservableCollection<NotificationItemViewModel> Items { get; } = [];

    internal string Key { get; }
}

/// <summary>
/// 「通知」畫面：一個地方（所有通知、一個插件或回收桶）的通知，依時間或依來源分段，新的在上面。可以只看未讀或已讀，也可以搜尋。
/// 通知中心變了就跟著變，「5 分鐘前」這類文字在畫面看得到時每分鐘更新。只能在畫面執行緒上使用。
/// </summary>
public sealed class NotificationsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SearchDelay = TimeSpan.FromSeconds(0.2);

    private readonly NotificationCenter _center;
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly TimeProvider _time;
    private readonly Action<Uri> _openLink;
    private readonly Dictionary<PluginEntry, PluginLook> _looks = new(ReferenceEqualityComparer.Instance);

    // 選了「未讀」或「已讀」後，使用者在這個畫面自己改了已讀未讀的。先留在清單上，不然按下去那一則馬上不見，鍵盤的焦點也跟著跳走
    private readonly HashSet<(string ConnectionId, string ItemId)> _kept = [];

    // 勾選的，一定是清單上看得到的。看不到的在 Refresh 拿掉，才不會刪到使用者沒看到的
    private readonly HashSet<(string ConnectionId, string ItemId)> _selected = [];

    // Shift + 點勾選框時，從這一則開始
    private (string ConnectionId, string ItemId)? _anchor;

    private ListPlace _place = ListPlace.All;
    private IReadOnlyList<StoredItem> _shown = [];
    private int _countHere;
    private int _unreadHere;
    private ReadFilter _filter;
    private string _searchText = "";

    // 停止打字 0.2 秒後才拿來找，打字的時候清單不會一直跳
    private string _searching = "";
    private ITimer? _searchTimer;
    private int _searchRound;

    private IReadOnlyList<(PluginEntry Entry, string Name)> _knownPlugins = [];

    // 閱讀畫面設定稍後提醒之前的提醒時間，「復原」用。原本不在等的是 null
    private readonly Dictionary<(string, string), DateTimeOffset?> _snoozedBefore = [];
    private PaletteColors _palette = DeskKit.UI.Look.Palette.Get(dark: false, DeskKit.Core.Look.AccentColor.Teal);
    private PluginLook? _unknownPlugin;
    private bool _groupBySource;
    private ITimer? _ticker;
    private bool _isShown;
    private bool _isDisposed;
    private int _isRefreshQueued;

    // 確認視窗開著的時候又按了一次，不再開第二個
    private bool _isAsking;

    private ReadingViewModel? _reading;

    /// <param name="center">收件夾和回收桶的通知。</param>
    /// <param name="plugins">插件的名稱、圖示和代表色從這裡讀。</param>
    /// <param name="settings">依時間或依來源排列。</param>
    /// <param name="time">「5 分鐘前」這類文字和搜尋的延遲用這個時間。</param>
    /// <param name="openLink">用瀏覽器打開內文的連結，已經問過使用者。只會給 http 和 https，沒有帳號密碼。</param>
    public NotificationsViewModel(NotificationCenter center, PluginManager plugins, JsonStore<AppSettings> settings, TimeProvider time, Action<Uri>? openLink = null)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);

        _center = center;
        _plugins = plugins;
        _settings = settings;
        _time = time;
        _openLink = openLink ?? (_ => { });
        MarkAllReadCommand = new RelayCommand(MarkAllRead);

        center.Changed += OnCenterChanged;
        plugins.Changed += OnPluginsChanged;
        settings.Changed += OnSettingsChanged;

        _groupBySource = settings.Current.GroupBySource;
        Refresh();
    }

    /// <summary>按了「刪除」，那幾則已經移到回收桶，照清單上的順序。畫面要顯示「復原」。</summary>
    public event Action<IReadOnlyList<NotificationItemViewModel>>? MovedToTrash;

    /// <summary>閱讀畫面設定了稍後提醒，已經回到清單。參數是那一則和提醒的時間，畫面要顯示「會在 … 提醒」和「復原」。</summary>
    public event Action<IReadOnlyList<NotificationItemViewModel>, DateTimeOffset>? Snoozed;

    /// <summary><see cref="Rows"/> 要整份換掉之前觸發。換掉時畫面上每一列都重建，焦點會不見。</summary>
    public event Action? RowsReplacing;

    /// <summary><see cref="Rows"/> 整份換掉之後觸發。</summary>
    public event Action? RowsReplaced;

    /// <summary>
    /// 清單，每一段至少有一則。還在清單裡的段落和通知一直是同一個物件，只加上和拿掉有變的。
    /// </summary>
    public ObservableCollection<NotificationGroup> Groups { get; } = [];

    /// <summary>
    /// 畫面用的清單：<see cref="Groups"/> 攤平，每一段的 <see cref="NotificationGroup"/> 後面接那一段的 <see cref="NotificationItemViewModel"/>。
    /// 畫面只建看得到的列，分段標題要和通知在同一個清單裡，才能一起只建看得到的。
    /// 物件和 <see cref="Groups"/> 裡的是同一個。平常只加上和拿掉有變的，畫面上的按鈕和鍵盤的焦點才會留著。
    /// 留下來的不到一半時（例如換地方、清掉搜尋）整份換掉，畫面只要處理一次。
    /// </summary>
    public AvaloniaList<object> Rows { get; } = [];

    /// <summary>現在看的地方，用 <see cref="Show"/> 換。</summary>
    public ListPlace Place => _place;

    /// <summary>清單的標題，就是 <see cref="Place"/> 的標題。</summary>
    public string Heading => _place.Title;

    /// <summary>「未讀」選項上的字，後面接這個地方全部的未讀數，例如「未讀 3」，不管篩選和搜尋。沒有未讀是「未讀」。</summary>
    public string UnreadText => _unreadHere > 0 ? $"未讀 {_unreadHere}" : "未讀";

    /// <summary>標題下面那一排：「全選」、「全部／未讀／已讀」、「全部標成已讀」。回收桶和稍後提醒沒有篩選，空的時候整排不顯示。</summary>
    public bool ShowsToolbar => ShowsFilters || HasItems;

    /// <summary>有「全部／未讀／已讀」。只有收件夾有。</summary>
    public bool ShowsFilters => IsInbox;

    /// <summary>篩選之後清單上還有通知。</summary>
    public bool HasItems => _shown.Count > 0;

    /// <summary>清單是空的時候要說的話，不是空的就是 null。</summary>
    public string? EmptyText =>
        _shown.Count > 0 ? null
        : _countHere > 0 ? "找不到符合的通知"
        : _place.Kind == ListKind.Trash ? "回收桶是空的"
        : _place.Kind == ListKind.Snoozed ? "沒有稍後提醒的通知"
        : _place.Kind == ListKind.Starred ? "沒有加星號的通知"
        : "還沒有通知";

    /// <summary>在回收桶。回收桶沒有「全部／未讀／已讀」和「全部標成已讀」。</summary>
    public bool IsTrash => _place.Kind == ListKind.Trash;

    /// <summary>在稍後提醒。稍後提醒沒有「全部／未讀／已讀」和「全部標成已讀」，打開一則不會標成已讀。</summary>
    public bool IsSnoozed => _place.Kind == ListKind.Snoozed;

    /// <summary>在「所有通知」、一個插件的收件夾或「已加星號」，列的都是收件夾裡的。</summary>
    public bool IsInbox => _place.Kind is ListKind.All or ListKind.Plugin or ListKind.Starred;

    /// <summary>在回收桶，而且回收桶不是空的，搜尋找不到的時候也算。清單上方要說超過 30 天會自動刪除，旁邊是「清空回收桶」。</summary>
    public bool ShowsTrashNotice => IsTrash && _countHere > 0;

    /// <summary>
    /// 正在看的那一則，沒有在看是 null。開著的時候清單藏起來，不拿掉，捲動位置和畫面物件都留著。
    /// 那一則被永久刪除的話自動關掉。換到「插件」或「設定」再回來還在。
    /// </summary>
    public ReadingViewModel? Reading
    {
        get => _reading;
        private set
        {
            if (SetProperty(ref _reading, value)) OnPropertyChanged(nameof(IsReading));
        }
    }

    /// <summary>閱讀畫面開著。</summary>
    public bool IsReading => _reading is not null;

    /// <summary>
    /// 打開一則的閱讀畫面，例如點了那一則的系統通知（通知中心已經標成已讀）。那一則在目前的清單上看不到的話，
    /// 先呼叫 <paramref name="showAll"/> 換到「所有通知」。選了「未讀」時那一則留在清單上，回來時看得到。清單裡沒有這一則就什麼都不做。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId">通知的 Id。</param>
    /// <param name="showAll">換到「所有通知」，例如改左側選單選到的那一列。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void Read(string connectionId, string itemId, Action showAll)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);
        ArgumentNullException.ThrowIfNull(showAll);

        Keep(connectionId, itemId);
        Refresh();
        if (!_shown.Any(i => i.ConnectionId == connectionId && i.Item.Id == itemId))
        {
            // 換地方會清掉 _kept，所以換完再留一次
            showAll();
            Keep(connectionId, itemId);
            Refresh();
        }

        OpenReading(connectionId, itemId, FindShown(connectionId, itemId));
    }

    /// <summary>關掉閱讀畫面，回到清單。沒開著就什麼都不做。</summary>
    public void CloseReading() => Reading = null;

    /// <summary>現在的外觀，打開確認視窗時用。</summary>
    public Appearance Appearance => _settings.Current.Appearance;

    /// <summary>清單上有未讀的，而且不在回收桶。</summary>
    public bool CanMarkAllRead => IsInbox && _shown.Any(i => !i.IsRead);

    /// <summary>「全部標成已讀」。只動清單上看得到的，按下去的瞬間剛到、還沒顯示的不算。</summary>
    public IRelayCommand MarkAllReadCommand { get; }

    /// <summary>
    /// 「全部／未讀／已讀」。換地方時不變，重開程式後是「全部」。選了「未讀」或「已讀」之後，在這個畫面自己改了已讀未讀的先留著，
    /// 換選項或換地方之後才拿掉，不然按下去那一則馬上不見。插件說在別的地方讀過的不留。回收桶不管這個，一律全部列出來。
    /// </summary>
    public ReadFilter Filter
    {
        get => _filter;
        set
        {
            if (!SetProperty(ref _filter, value)) return;
            _kept.Clear();
            OnPropertyChanged(nameof(ShowsAll));
            OnPropertyChanged(nameof(ShowsUnread));
            OnPropertyChanged(nameof(ShowsRead));
            Refresh();
        }
    }

    /// <summary>選了「全部」。給選項綁定用，設成 false 不做事，由另一個選項設成 true。</summary>
    public bool ShowsAll
    {
        get => _filter == ReadFilter.All;
        set { if (value) Filter = ReadFilter.All; }
    }

    /// <summary>選了「未讀」。</summary>
    public bool ShowsUnread
    {
        get => _filter == ReadFilter.Unread;
        set { if (value) Filter = ReadFilter.Unread; }
    }

    /// <summary>選了「已讀」。</summary>
    public bool ShowsRead
    {
        get => _filter == ReadFilter.Read;
        set { if (value) Filter = ReadFilter.Read; }
    }

    /// <summary>搜尋框的字。停止打字 0.2 秒後，找標題或內文有這段字的，不分大小寫，前後的空白不算。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            // 綁定的 TextBox.Text 可以是 null
            if (!SetProperty(ref _searchText, value ?? "")) return;

            StopSearchTimer();
            var round = _searchRound;
            _searchTimer = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() =>
            {
                // 排隊的時候又打了字、清掉了或換了地方，就不算數
                if (round == _searchRound) ApplySearch();
            }), null, SearchDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>換到另一個地方。<see cref="ListPlace.Kind"/> 或 <see cref="ListPlace.ConnectionId"/> 不同才算換地方，會清掉搜尋；只改了標題的話只換標題。</summary>
    /// <param name="place">要看的地方。</param>
    /// <exception cref="ArgumentNullException"><paramref name="place"/> 是 null。</exception>
    public void Show(ListPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);

        var isMoving = place.Kind != _place.Kind || place.ConnectionId != _place.ConnectionId;
        if (!SetProperty(ref _place, place, nameof(Place))) return;
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(IsTrash));
        OnPropertyChanged(nameof(IsSnoozed));
        OnPropertyChanged(nameof(IsInbox));
        OnPropertyChanged(nameof(ShowsFilters));
        if (!isMoving) return;

        _kept.Clear();
        _selected.Clear();
        _anchor = null;
        ClearSearch();
    }

    /// <summary>勾了幾則。</summary>
    public int SelectedCount => _selected.Count;

    /// <summary>有勾選。畫面要顯示選取列，每一則的勾選框都出現。</summary>
    public bool HasSelection => _selected.Count > 0;

    /// <summary>選取列上的「已選 3 則」。</summary>
    public string SelectionText => $"已選 {_selected.Count} 則";

    /// <summary>收件夾選取列上的按鈕：勾的裡面有未讀的是「標成已讀」，全是已讀是「標成未讀」。</summary>
    public string MarkSelectedText => SelectedStored().Any(i => !i.IsRead) ? "標成已讀" : "標成未讀";

    /// <summary>選取列的「加星號」或「移除星號」：勾的有一則沒有星號就是「加星號」。</summary>
    public string StarSelectedText => SelectedStored().Any(i => !i.IsStarred) ? "加星號" : "移除星號";

    /// <summary>「全選」勾選框：清單上看得到的全部勾了是 true，一則都沒勾是 false，勾了一部分是 null。</summary>
    public bool? AllSelected => _selected.Count == 0 ? false : _selected.Count == _shown.Count ? true : null;

    /// <summary>勾選或取消一則。清單上看不到的不理。</summary>
    /// <param name="item">那一則。</param>
    /// <param name="selected">要勾起還是取消。</param>
    /// <param name="extend">Shift + 點：從上一次點的那一則到這一則，整段都照 <paramref name="selected"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> 是 null。</exception>
    public void Select(NotificationItemViewModel item, bool selected, bool extend)
    {
        ArgumentNullException.ThrowIfNull(item);

        var items = ShownItems();
        var at = items.IndexOf(item);
        if (at < 0) return;

        var from = extend && _anchor is { } anchor ? items.FindIndex(i => (i.ConnectionId, i.ItemId) == anchor) : -1;
        if (from < 0) from = at;
        for (var i = Math.Min(from, at); i <= Math.Max(from, at); i++)
        {
            if (selected) _selected.Add(KeyOf(items[i]));
            else _selected.Remove(KeyOf(items[i]));
        }

        _anchor = KeyOf(item);
        ShowSelection();
    }

    /// <summary>勾起清單上看得到的每一則，搜尋和「未讀」「已讀」篩過之後的。</summary>
    public void SelectAll()
    {
        foreach (var item in _shown) _selected.Add((item.ConnectionId, item.Item.Id));
        ShowSelection();
    }

    /// <summary>全部取消勾選。</summary>
    public void ClearSelection()
    {
        _selected.Clear();
        _anchor = null;
        ShowSelection();
    }

    /// <summary>
    /// 收件夾的「刪除」：勾選的一次移到回收桶，只寫一次檔案，然後清掉勾選。真的移進去的交給 <see cref="MovedToTrash"/>。
    /// 按下去的當下勾著的才算，之後清單再變也不會多刪。
    /// </summary>
    public void DeleteSelected()
    {
        if (IsTrash) return;

        var chosen = SelectedItems();
        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count == 0) return;

        // 清單還沒跟上時，有的可能已經在來源被刪掉，只說真的移進去的
        var moved = _center.MoveToTrash(stored).Select(i => (i.ConnectionId, i.Item.Id)).ToHashSet();
        List<NotificationItemViewModel> items = [.. chosen.Where(i => moved.Contains(KeyOf(i)))];
        if (items.Count > 0) MovedToTrash?.Invoke(items);
    }

    /// <summary>
    /// 收件夾選取列的「標成已讀」或「標成未讀」，看 <see cref="MarkSelectedText"/>。只寫一次檔案，勾選留著，方便接著刪除。
    /// 選了「未讀」或「已讀」時，按下去的那幾則先留在清單上，和一則一則按的一樣。
    /// </summary>
    public void MarkSelectedReadOrUnread()
    {
        var stored = SelectedStored();
        if (!IsInbox || stored.Count == 0) return;

        foreach (var item in stored) Keep(item.ConnectionId, item.Item.Id);
        if (stored.Any(i => !i.IsRead)) _center.MarkAllRead(stored);
        else _center.MarkUnread(stored);
    }

    /// <summary>
    /// 選取列的「加星號」或「移除星號」，看 <see cref="StarSelectedText"/>。只寫一次檔案，勾選留著。
    /// 在「已加星號」移除的那幾則先留在清單上，離開再回來才不見，和一則一則按的一樣。
    /// </summary>
    public void StarSelected()
    {
        var stored = SelectedStored();
        if (IsTrash || stored.Count == 0) return;

        if (_place.Kind == ListKind.Starred) foreach (var item in stored) _kept.Add((item.ConnectionId, item.Item.Id));
        _center.SetStarred(stored, stored.Any(i => !i.IsStarred));
    }

    /// <summary>收件夾選取列的「稍後提醒」：勾選的一次移到稍後提醒，只寫一次檔案，然後清掉勾選。移走的那幾則交給 <see cref="Snoozed"/>。</summary>
    /// <param name="at">提醒的時間。</param>
    public void SnoozeSelected(DateTimeOffset at)
    {
        if (!IsInbox) return;

        var chosen = SelectedItems();
        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count == 0) return;

        foreach (var item in stored) _snoozedBefore[(item.ConnectionId, item.Item.Id)] = item.RemindAt;
        _center.Snooze(stored, at);
        Snoozed?.Invoke(chosen, at);
    }

    /// <summary>稍後提醒的「取消提醒」：勾選的一次回到收件夾，已讀或未讀照設定提醒之前的，然後清掉勾選。</summary>
    public void CancelSnoozeSelected()
    {
        if (!IsSnoozed) return;

        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count > 0) _center.CancelSnooze(stored);
    }

    /// <summary>回收桶的「移回收件夾」：勾選的一次移回，已讀或未讀不變，然後清掉勾選。</summary>
    public void RestoreSelected()
    {
        if (!IsTrash) return;

        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count > 0) _center.Restore(stored);
    }

    /// <summary>
    /// 回收桶的「永久刪除」：用 <paramref name="confirm"/> 問過，按了「刪除」才永久刪除問的時候勾著、而且還在回收桶的那幾則。
    /// 按「取消」的話勾選留著。確認視窗已經開著的話什麼都不做。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「刪除」時回傳 true。</param>
    /// <returns>真的刪了。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="confirm"/> 是 null。</exception>
    public async Task<bool> DeleteSelectedForeverAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        var asked = SelectedStored();
        if (!IsTrash || asked.Count == 0) return false;
        if (!await AskAsync(confirm, new ConfirmViewModel($"要永久刪除選取的 {asked.Count} 則通知嗎？", "刪除後找不回來。", "刪除"))) return false;

        _center.EmptyTrash(asked);
        ClearSelection();
        return true;
    }

    /// <summary>清掉搜尋，馬上顯示全部，不等 0.2 秒。</summary>
    public void ClearSearch()
    {
        StopSearchTimer();
        SetProperty(ref _searchText, "", nameof(SearchText));
        ApplySearch();
    }

    /// <summary>
    /// 「復原」：那幾則一起移回收件夾，已讀或未讀照刪除前的樣子，只寫一次檔案。已經不在回收桶的（例如在來源被刪掉了）略過，
    /// 回收桶裡其他的不動。
    /// </summary>
    /// <param name="items"><see cref="MovedToTrash"/> 給的那幾則。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void Undo(IReadOnlyList<NotificationItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = items.Select(KeyOf).ToHashSet();
        List<StoredItem> trashed = [.. _center.Trash.Where(i => keys.Contains((i.ConnectionId, i.Item.Id)))];
        if (trashed.Count > 0) _center.Restore(trashed);
    }

    /// <summary>稍後提醒的「復原」：回到設定之前的樣子。原本就在等的回到原本的提醒時間，原本不在等的取消提醒。已經不在等的略過。</summary>
    /// <param name="items"><see cref="Snoozed"/> 給的那幾則。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void UndoSnooze(IReadOnlyList<NotificationItemViewModel> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        List<StoredItem> cancel = [];
        foreach (var item in items)
        {
            var key = KeyOf(item);
            _snoozedBefore.Remove(key, out var before);
            if (_center.Snoozed.FirstOrDefault(i => (i.ConnectionId, i.Item.Id) == key) is not { } stored) continue;

            if (before is { } at) _center.Snooze([stored], at);
            else cancel.Add(stored);
        }

        if (cancel.Count > 0) _center.CancelSnooze(cancel);
    }

    /// <summary>「會在 明天 09:00 提醒」，<see cref="Snoozed"/> 之後的訊息列用。</summary>
    /// <param name="at">提醒的時間。</param>
    /// <returns>訊息列的文字。</returns>
    public string RemindText(DateTimeOffset at) => SnoozeTimes.RemindText(at, _time.GetLocalNow());

    /// <summary>「永久刪除」：用 <paramref name="confirm"/> 問過，按了「刪除」才永久刪除那一則。確認視窗已經開著的話什麼都不做。</summary>
    /// <param name="item">回收桶裡的一則。</param>
    /// <param name="confirm">顯示確認視窗，使用者按「刪除」時回傳 true。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public async Task DeleteForeverAsync(NotificationItemViewModel item, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(confirm);

        if (await AskAsync(confirm, new ConfirmViewModel("要永久刪除這則通知嗎？", "刪除後找不回來。", "刪除")))
            _center.Delete(item.ConnectionId, item.ItemId);
    }

    /// <summary>
    /// 「清空回收桶」：用 <paramref name="confirm"/> 問過，按了「刪除」才永久刪除問的時候在回收桶裡的全部通知，問完之後才移進來的留著。
    /// 有搜尋的時候也是全部，問的時候說的也是全部的數量。回收桶是空的，或確認視窗已經開著的話，什麼都不做。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「刪除」時回傳 true。</param>
    /// <exception cref="ArgumentNullException"><paramref name="confirm"/> 是 null。</exception>
    public async Task EmptyTrashAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        // 問的時候說的數量就是這幾則。確認視窗開著時每小時的整理可能又移進新的，使用者沒看過，不能跟著刪
        var asked = _center.Trash;
        if (asked.Count == 0) return;
        if (await AskAsync(confirm, new ConfirmViewModel($"要永久刪除回收桶裡的 {asked.Count} 則通知嗎？", "刪除後找不回來。", "刪除")))
            _center.EmptyTrash(asked);
    }

    /// <summary>視窗現在的顏色。插件的代表色和背景對比不夠時，圖示改用主題色。</summary>
    public PaletteColors Palette
    {
        get => _palette;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _palette, value)) return;
            foreach (var item in Groups.SelectMany(g => g.Items)) item.IconBrush = IconBrush(item.Look.Color, value);
        }
    }

    /// <summary>畫面看得到。看不到的時候不更新時間，看得到時馬上更新一次。</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isDisposed || !SetProperty(ref _isShown, value)) return;

            _ticker?.Dispose();
            _ticker = null;
            if (!value) return;

            Refresh();
            _ticker = _time.CreateTimer(_ => Dispatcher.UIThread.Post(Tick), null, TickInterval, TickInterval);
        }
    }

    /// <summary>不再跟著通知中心、插件和設定更新，也不再更新時間。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _center.Changed -= OnCenterChanged;
        _plugins.Changed -= OnPluginsChanged;
        _settings.Changed -= OnSettingsChanged;
        _ticker?.Dispose();
        _ticker = null;
        StopSearchTimer();
    }

    // 清單點一則：標成已讀，打開閱讀畫面。「打開網頁」在閱讀畫面上
    // 等稍後提醒的不標，標了就等於取消提醒
    internal void Open(NotificationItemViewModel item)
    {
        Keep(item.ConnectionId, item.ItemId);
        if (!item.IsSnoozed) _center.MarkRead(item.ConnectionId, item.ItemId);
        OpenReading(item.ConnectionId, item.ItemId, item);
    }

    internal void KeepShown(string connectionId, string itemId) => Keep(connectionId, itemId);

    internal void DeleteReading(ReadingViewModel reading)
    {
        var stored = FindNotInTrash(reading);
        if (stored is null || !_center.MoveToTrash(reading.ConnectionId, reading.ItemId)) return;

        // 「復原」只看連線和 Id。那一則不在目前的清單上時（例如從系統通知打開），也要能復原
        var item = FindShown(reading.ConnectionId, reading.ItemId) ?? reading.OpenedFrom
            ?? new NotificationItemViewModel(stored, _unknownPlugin ??= PluginLook.Of(null, null), this, _time.GetLocalNow());
        CloseReading();
        MovedToTrash?.Invoke([item]);
    }

    internal IReadOnlyList<SnoozeChoice> SnoozeChoices()
    {
        var rules = _settings.Current.ToastRules ?? ToastRules.None;
        return SnoozeTimes.Choices(_time.GetLocalNow(), rules.WorkStartHour, rules.WorkEndHour);
    }

    internal CustomSnoozeViewModel CustomSnooze() => new(_time, (_settings.Current.ToastRules ?? ToastRules.None).WorkStartHour);

    internal void SnoozeReading(ReadingViewModel reading, DateTimeOffset at)
    {
        var stored = FindNotInTrash(reading);
        if (stored is null) return;

        // 「復原」要回到原本的提醒時間，所以先記下來
        _snoozedBefore[(stored.ConnectionId, stored.Item.Id)] = stored.RemindAt;
        _center.Snooze([stored], at);

        // 「復原」只看連線和 Id。那一則不在目前的清單上時（例如從系統通知打開），也要能復原
        var item = FindShown(reading.ConnectionId, reading.ItemId) ?? reading.OpenedFrom
            ?? new NotificationItemViewModel(stored, _unknownPlugin ??= PluginLook.Of(null, null), this, _time.GetLocalNow());
        CloseReading();
        Snoozed?.Invoke([item], at);
    }

    // 收件夾和稍後提醒裡的那一則
    private StoredItem? FindNotInTrash(ReadingViewModel reading) => FindNotInTrash(reading.ConnectionId, reading.ItemId);

    private StoredItem? FindNotInTrash(string connectionId, string itemId) =>
        _center.Inbox.Concat(_center.Snoozed).FirstOrDefault(i => i.ConnectionId == connectionId && i.Item.Id == itemId);

    /// <summary>清單和閱讀畫面的星號按鈕。在回收桶的不改。</summary>
    internal void SetStarred(string connectionId, string itemId, bool starred)
    {
        // 在「已加星號」移除的先留在清單上，離開再回來才不見，清單才不會在滑鼠底下少一則
        if (_place.Kind == ListKind.Starred) _kept.Add((connectionId, itemId));
        if (FindNotInTrash(connectionId, itemId) is { } stored) _center.SetStarred([stored], starred);
    }

    internal void ToggleStar(NotificationItemViewModel item) => SetStarred(item.ConnectionId, item.ItemId, !item.IsStarred);

    internal void CancelSnoozeReading(ReadingViewModel reading)
    {
        if (_center.Snoozed.FirstOrDefault(i => i.ConnectionId == reading.ConnectionId && i.Item.Id == reading.ItemId) is { } stored)
            _center.CancelSnooze([stored]);
        if (ReferenceEquals(Reading, reading)) CloseReading();
    }

    internal async Task<bool> DeleteReadingForeverAsync(ReadingViewModel reading, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        if (!await AskAsync(confirm, new ConfirmViewModel("要永久刪除這則通知嗎？", "刪除後找不回來。", "刪除"))) return false;
        _center.Delete(reading.ConnectionId, reading.ItemId);
        if (ReferenceEquals(Reading, reading)) CloseReading();
        return true;
    }

    internal async Task<bool> OpenLinkAsync(RichLink link, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(confirm);

        if (LinkCheck.Check(link.Text, link.Target) is not { } decision) return false;
        if (decision.NeedsConfirmation && !await AskAsync(confirm, new ConfirmViewModel(decision.Title!, decision.Details!, "打開"))) return false;

        _openLink(decision.Target);
        return true;
    }

    private void OpenReading(string connectionId, string itemId, NotificationItemViewModel? shown)
    {
        if (FindStored(connectionId, itemId) is not { } stored) return;

        var look = shown?.Look ?? LookOf(_plugins.Plugins.FirstOrDefault(p => p.ConnectionId == connectionId));
        var reading = new ReadingViewModel(stored, shown, look, shown?.IconBrush ?? IconBrush(look.Color, _palette), _center, this, _time.GetLocalNow());
        Reading = reading;
        reading.Load(() => ReferenceEquals(Reading, reading));
    }

    private StoredItem? FindStored(string connectionId, string itemId) =>
        _center.Inbox.Concat(_center.Snoozed).Concat(_center.Trash).FirstOrDefault(i => i.ConnectionId == connectionId && i.Item.Id == itemId);

    private NotificationItemViewModel? FindShown(string connectionId, string itemId) =>
        Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.ConnectionId == connectionId && i.ItemId == itemId);

    internal void ToggleRead(NotificationItemViewModel item)
    {
        Keep(item.ConnectionId, item.ItemId);
        if (item.IsRead) _center.MarkUnread(item.ConnectionId, item.ItemId);
        else _center.MarkRead(item.ConnectionId, item.ItemId);
    }

    internal void Delete(NotificationItemViewModel item)
    {
        // 清單還沒跟上時，那一則可能已經在來源被刪掉，沒有移動就不能說「已移到回收桶」
        if (_center.MoveToTrash(item.ConnectionId, item.ItemId)) MovedToTrash?.Invoke([item]);
    }

    private static (string, string) KeyOf(NotificationItemViewModel item) => (item.ConnectionId, item.ItemId);

    // 清單上的順序，和畫面由上到下一樣
    private List<NotificationItemViewModel> ShownItems() => [.. Groups.SelectMany(g => g.Items)];

    private List<NotificationItemViewModel> SelectedItems() => [.. ShownItems().Where(i => _selected.Contains(KeyOf(i)))];

    private List<StoredItem> SelectedStored() => [.. _shown.Where(i => _selected.Contains((i.ConnectionId, i.Item.Id)))];

    private void ShowSelection()
    {
        foreach (var item in Groups.SelectMany(g => g.Items)) item.IsSelected = _selected.Contains(KeyOf(item));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(MarkSelectedText));
        OnPropertyChanged(nameof(StarSelectedText));
    }

    internal void Restore(NotificationItemViewModel item) => _center.Restore(item.ConnectionId, item.ItemId);

    internal void CancelSnooze(NotificationItemViewModel item)
    {
        if (_shown.FirstOrDefault(i => i.ConnectionId == item.ConnectionId && i.Item.Id == item.ItemId) is { } stored) _center.CancelSnooze([stored]);
    }

    // 圖示和文字一樣要看得清楚，所以也要 4.5。項目滑過、選到時底色會換成主題色的底色，三種都要夠
    private static IBrush IconBrush(Color? color, PaletteColors palette) =>
        new SolidColorBrush(
            color is { } c && new[] { palette.Background, palette.Card, palette.AccentBackground }.All(b => DeskKit.UI.Look.Palette.Contrast(c, b) >= 4.5)
                ? c
                : palette.Accent);

    // 換掉 target 的內容，讓它和 wanted 一樣。兩邊都有的不動，畫面上的按鈕才不會重建
    private static void Sync<T>(IList<T> target, IReadOnlyList<T> wanted)
        where T : class
    {
        var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i])) continue;
            var at = target.IndexOf(wanted[i]);
            if (at >= 0) target.RemoveAt(at);
            target.Insert(i, wanted[i]);
        }
    }

    // 一列一列加的話，畫面要處理上千次。整份換掉只處理一次，但是畫面上的列會全部重建，焦點要靠畫面在 RowsReplaced 放回去
    private void SyncRows(List<object> wanted)
    {
        var shown = new HashSet<object>(Rows, ReferenceEqualityComparer.Instance);
        var kept = wanted.Count(shown.Contains);
        if (kept * 2 >= Math.Max(Rows.Count, wanted.Count))
        {
            Sync(Rows, wanted);
            return;
        }

        RowsReplacing?.Invoke();
        Rows.Clear();
        Rows.AddRange(wanted);
        RowsReplaced?.Invoke();
    }

    private static string NameOf(string connectionId, Dictionary<string, PluginEntry> plugins) =>
        plugins.TryGetValue(connectionId, out var plugin) ? plugin.DisplayName : connectionId;

    // PluginEntry 沒有覆寫 Equals，比的是同一個物件
    private static List<(PluginEntry Entry, string Name)> Known(IReadOnlyList<PluginEntry> plugins) => [.. plugins.Select(p => (p, p.DisplayName))];

    private void Refresh()
    {
        if (_isDisposed) return;

        var now = _time.GetLocalNow();
        var plugins = _plugins.Plugins;
        _knownPlugins = Known(plugins);
        var byConnection = new Dictionary<string, PluginEntry>();
        foreach (var plugin in plugins) byConnection.TryAdd(plugin.ConnectionId, plugin);

        var existing = new Dictionary<(string, string), NotificationItemViewModel>();
        foreach (var item in Groups.SelectMany(g => g.Items)) existing.TryAdd((item.ConnectionId, item.ItemId), item);

        var here = ItemsHere();
        _countHere = here.Count;
        _unreadHere = here.Count(i => !i.IsRead);
        _shown = [.. here.Where(IsWanted)];
        // 稍後提醒先到的在上面，其他的新的在上面
        var ordered = IsSnoozed ? _shown.OrderBy(NotificationItemViewModel.TimeOf) : _shown.OrderByDescending(NotificationItemViewModel.TimeOf);
        var items = ordered.Select(stored =>
        {
            var look = LookOf(byConnection.GetValueOrDefault(stored.ConnectionId));
            if (existing.TryGetValue((stored.ConnectionId, stored.Item.Id), out var old) && ReferenceEquals(old.Look, look))
            {
                old.Update(stored, now);
                return old;
            }

            return new NotificationItemViewModel(stored, look, this, now) { IconBrush = IconBrush(look.Color, _palette) };
        }).ToList();

        // GroupBy 照第一次出現的順序分段，段落裡也維持原本的順序，所以新的在上面。單一插件只有一個來源，一律依時間
        // 稍後提醒照哪一天提醒分段，key 和收件夾的分開，換地方時才不會拿「今天」那一段來用
        var wanted = IsSnoozed
            ? items.GroupBy(i => SnoozeTimes.Day(i.Time, now)).Select(g => (Key: $"remind {g.Key}", Title: g.Key, Items: g.ToList()))
            : _groupBySource && _place.Kind != ListKind.Plugin
            ? items.GroupBy(i => i.ConnectionId).Select(g => (Key: $"source {g.Key}", Title: NameOf(g.Key, byConnection), Items: g.ToList()))
            : items.GroupBy(i => RelativeTime.Day(i.Time, now)).Select(g => (Key: $"day {g.Key}", Title: g.Key, Items: g.ToList()));
        var oldGroups = Groups.ToDictionary(g => g.Key);
        var groups = wanted.Select(w =>
        {
            var group = oldGroups.GetValueOrDefault(w.Key) ?? new NotificationGroup(w.Key, w.Title);
            group.Title = w.Title;
            Sync(group.Items, w.Items);
            return group;
        }).ToList();
        Sync(Groups, groups);
        SyncRows([.. groups.SelectMany(g => g.Items.Prepend<object>(g))]);

        // 搜尋、篩選改了，或在來源被刪掉，看不到的就不算勾選
        var shownKeys = _shown.Select(i => (i.ConnectionId, i.Item.Id)).ToHashSet();
        _selected.IntersectWith(shownKeys);
        if (_anchor is { } anchor && !shownKeys.Contains(anchor)) _anchor = null;
        ShowSelection();

        // 看的時候那一則被永久刪除了（例如在來源被刪掉），自動回到清單。被移到回收桶的話按鈕跟著換
        if (_reading is { } reading)
        {
            if (FindStored(reading.ConnectionId, reading.ItemId) is { } current) reading.Update(current);
            else CloseReading();
        }

        OnPropertyChanged(nameof(UnreadText));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowsToolbar));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CanMarkAllRead));
        OnPropertyChanged(nameof(ShowsTrashNotice));
    }

    private IReadOnlyList<StoredItem> ItemsHere() => _place switch
    {
        { Kind: ListKind.Trash } => _center.Trash,
        { Kind: ListKind.Snoozed } => _center.Snoozed,
        // 在這裡移除星號的留到離開，清單才不會在滑鼠底下少一則
        { Kind: ListKind.Starred } => [.. _center.Inbox.Where(i => i.IsStarred || _kept.Contains((i.ConnectionId, i.Item.Id)))],
        { Kind: ListKind.Plugin, ConnectionId: { } connectionId } => [.. _center.Inbox.Where(i => i.ConnectionId == connectionId)],
        { Kind: ListKind.Plugin } => [],
        _ => _center.Inbox,
    };

    private bool IsWanted(StoredItem item) =>
        (!IsInbox || _kept.Contains((item.ConnectionId, item.Item.Id)) || _filter switch
        {
            ReadFilter.Unread => !item.IsRead,
            ReadFilter.Read => item.IsRead,
            _ => true,
        })
        && (_searching.Length == 0
            || item.Item.Title.Contains(_searching, StringComparison.OrdinalIgnoreCase)
            // 清單上內文的換行顯示成空白，照畫面上看到的文字找
            || item.Item.Body.Replace('\n', ' ').Contains(_searching, StringComparison.OrdinalIgnoreCase));

    private void MarkAllRead()
    {
        List<StoredItem> unread = [.. _shown.Where(i => !i.IsRead)];
        foreach (var item in unread) Keep(item.ConnectionId, item.Item.Id);
        _center.MarkAllRead(unread);
    }

    private async Task<bool> AskAsync(Func<ConfirmViewModel, Task<bool>> confirm, ConfirmViewModel question)
    {
        if (_isAsking) return false;

        _isAsking = true;
        try
        {
            return await confirm(question);
        }
        finally
        {
            _isAsking = false;
        }
    }

    private void Keep(string connectionId, string itemId)
    {
        if (_filter != ReadFilter.All) _kept.Add((connectionId, itemId));
    }

    private void ApplySearch()
    {
        _searching = _searchText.Trim();
        Refresh();
    }

    private void StopSearchTimer()
    {
        _searchRound++;
        _searchTimer?.Dispose();
        _searchTimer = null;
    }

    private PluginLook LookOf(PluginEntry? plugin)
    {
        // 插件移除或還沒載入，但是清單裡還有它的通知
        if (plugin is null) return _unknownPlugin ??= PluginLook.Of(null, null);
        if (!_looks.TryGetValue(plugin, out var look)) _looks[plugin] = look = PluginLook.Of(plugin.Info.Icon, plugin.Info.AccentColor);
        return look;
    }

    // 只改有變的，過了午夜「今天」也會變成「昨天」
    private void Tick()
    {
        if (_isShown) Refresh();
    }

    // 下面三個事件可能在任何執行緒上觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    // 補漏一次送來上百則時每一則都會觸發，Refresh 每次都要走過整個收件夾，所以一連串的變化只排一次
    private void OnCenterChanged()
    {
        if (Interlocked.Exchange(ref _isRefreshQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            // 先放開再讀通知中心，讀的時候又有變化的話會再排一次
            Interlocked.Exchange(ref _isRefreshQueued, 0);
            Refresh();
        });
    }

    private void OnPluginsChanged() => Dispatcher.UIThread.Post(() =>
    {
        // 插件的狀態常常變，不用每次都重排。換了一批插件或改了顯示名稱時，分段的標題和圖示才會變
        if (!_isDisposed && !Known(_plugins.Plugins).SequenceEqual(_knownPlugins)) Refresh();
    });

    private void OnSettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed || _settings.Current.GroupBySource == _groupBySource) return;
        _groupBySource = _settings.Current.GroupBySource;
        Refresh();
    });
}
