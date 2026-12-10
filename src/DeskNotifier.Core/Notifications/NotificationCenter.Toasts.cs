using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DeskKit.Core.Text;
using DeskKit.Core.Toasts;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

public sealed partial class NotificationCenter
{
    // 呼叫的人應該整理過了。再整理一次，漏掉的話通知上也不會出現改變文字方向的字元
    private static string NameOf(string name) => DisplayText.Clean(name, 50);

    private static NotificationItem Clean(NotificationItem item)
    {
        // 有 null 的原樣交給 NotificationStore，由它說明為什麼不收
        if (item is not { Title: not null, Body: not null, Kind: { Unit: not null, Name: not null } }) return item;

        var kind = new NotificationKind(CleanOr(item.Kind.Unit, 10, "則"), CleanOr(item.Kind.Name, 30, "通知"));
        return item with { Title = CleanOr(item.Title, 200, kind.Name), Body = DisplayText.Clean(item.Body, 1000, maxLines: 2), Kind = kind };
    }

    private static string CleanOr(string text, int maxLength, string fallback) =>
        DisplayText.Clean(text, maxLength) is { Length: > 0 } cleaned ? cleaned : fallback;

    // 太長的 Id，ToastService 重開之後就認不出來
    private static string ItemToastId(string connectionId, string itemId)
    {
        var id = $"item|{connectionId}|{itemId}";

        // # 開頭的一定是 SHA-256，所以沒有人能取一個 Id，剛好和另一個 Id 的 SHA-256 一樣
        return id.Length <= MaxToastIdLength && !itemId.StartsWith('#')
            ? id
            : $"item|{connectionId}|#{Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(itemId.AsSpan())))}";
    }

    // SaveFailed 的 handler 丟例外的話，清單還是變了，所以不管怎樣都要照新的清單決定
    private void ChangeList(Action change, Action? decide = null)
    {
        try
        {
            change();
        }
        finally
        {
            Decide(decide);
        }
    }

    // 所有的決定都經過這裡。下面其他的方法都只能在鎖裡面呼叫，要對外面做的事排進 _outputs，出了鎖才做
    private void Decide(Action? decide = null)
    {
        List<Countdown> countdowns;
        List<(string, string)> vanished;
        lock (_gate)
        {
            FollowTheList();
            decide?.Invoke();
            PlanReminder();
            if (_hasChanged) Raise(Changed, handler => handler());
            _hasChanged = false;
            (countdowns, _newCountdowns) = (_newCountdowns, []);
            (vanished, _vanished) = (_vanished, []);
        }

        foreach (var countdown in countdowns) countdown.Start(_time);
        if (vanished.Count > 0) _contents?.DeleteLater(vanished);
        _outputs.Run();
    }

    // 不能丟例外，不然 _outputs 會停住。Failed 的 handler 丟的不再交給 Failed，不然可能一直繞下去
    private void Report(Exception error)
    {
        if (Failed is not { } failed)
        {
            Trace.TraceError($"通知中心的 handler 或系統通知失敗：{error}");
            return;
        }

        foreach (var handler in Delegate.EnumerateInvocationList(failed))
        {
            try
            {
                handler(error);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"通知中心的 Failed handler 失敗：{ex}{Environment.NewLine}原本的例外：{error}");
            }
        }
    }

    // 每個 handler 各排一次，一個壞掉時其他的還是收得到
    private void Raise<T>(T? handlers, Action<T> call) where T : Delegate
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers)) _outputs.Add(() => call(handler));
    }

    // 比對清單，看多了哪些、少了哪些、留下來的狀態有沒有變。不能用「我剛剛加了哪一則」來決定：清單是在鎖外面改的，
    // 加入之後、決定之前，那一則可能已經被別的執行緒標成已讀
    private void FollowTheList()
    {
        var all = _store.Items;
        if (ReferenceEquals(all, _followed)) return;
        _followed = all;

        var current = new Dictionary<NotificationItem, StoredItem>(ReferenceEqualityComparer.Instance);
        foreach (var item in all) current[item.Item] = item;

        foreach (var entry in _entries.Values.ToList())
        {
            if (!current.TryGetValue(entry.Item, out var stored))
            {
                Forget(entry);
                continue;
            }

            if (stored == entry.Stored) continue;

            var wasUnread = entry.IsUnread;
            entry.Stored = stored;

            // 還在等的，使用者看不到，只有離開收件夾的未讀才有東西要告訴畫面
            if (!entry.IsHeld || !entry.IsUnread) _hasChanged = true;

            // 變回未讀的不跳，使用者剛剛才處理過
            if (wasUnread && !entry.IsUnread) Withdraw(entry);
        }

        // 清單是新的在前，先收到的要先跳
        foreach (var item in all.Reverse())
        {
            if (!_entries.ContainsKey(item.Item)) Arrive(item);
        }
    }

    private void Arrive(StoredItem item)
    {
        var entry = Remember(item);

        // 還沒決定就被讀掉或移走了，收件夾或回收桶裡有新的一則，但沒有東西可跳
        if (!entry.IsUnread)
        {
            _hasChanged = true;
            return;
        }

        if (item.Item.IsCatchUp)
        {
            _hasChanged = true;
            _missed.Add(entry);

            // 從第一則漏掉的開始算，不等第一個補完的：補到一半就斷線的連線不會說它補完了
            if (_catchUpWait is null)
            {
                Countdown? wait = null;
                wait = Later(CatchUpWait, () =>
                {
                    if (_catchUpWait == wait) Announce();
                });
                _catchUpWait = wait;
            }
        }
        else if (!TryHold(entry, item.VisibleAt))
        {
            Appear(entry);
        }
    }

    private Entry Remember(StoredItem item)
    {
        var entry = new Entry(item.ConnectionId, item.Item) { Stored = item };
        _entries.Add(item.Item, entry);
        return entry;
    }

    // VisibleAt 只在這裡看一次，之後用倒數的。使用者把時鐘往回調，VisibleAt 又會變成未來
    private bool TryHold(Entry entry, DateTimeOffset visibleAt)
    {
        var wait = visibleAt - _time.GetUtcNow();
        if (wait <= TimeSpan.Zero) return false;

        entry.IsHeld = true;
        entry.Hold = Later(wait < LongestHold ? wait : LongestHold, () =>
        {
            if (!entry.IsHeld) return;
            entry.IsHeld = false;
            Appear(entry);
        });
        return true;
    }

    // 倒數可能晚一點才到，所以也看時間
    private bool IsPaused => _pausedUntil is { } until && _time.GetUtcNow() < until;

    // 看跳出來那一刻的時間，延後出現和補漏的通知可能已經到了下班時間
    private bool MayShow(Entry entry) => !IsPaused && !_muted.Contains(entry.ConnectionId) && _rules.Allows(entry.Item.Title, entry.Item.Body, _time.GetLocalNow());

    private void EndPause()
    {
        _pauseEnd?.Stop();
        _pauseEnd = null;
        _pausedUntil = null;
        Raise(PauseChanged, handler => handler());
    }

    private void Appear(Entry entry)
    {
        _hasChanged = true;
        if (!MayShow(entry)) return;

        var connection = ConnectionOf(entry.ConnectionId);
        connection.Recent.RemoveAll(r => !IsWithin(r.ShownAt, BurstWindow));
        if (connection.Recent.Count == 0) connection.IsMerging = false;
        connection.Recent.Add((entry, _time.GetTimestamp()));

        if (!connection.IsMerging && connection.Recent.Count <= MaxSeparateToasts)
        {
            ShowItem(entry);
            return;
        }

        var toastId = $"burst|{entry.ConnectionId}";
        HashSet<Entry> merged = connection.IsMerging
            ? [.. _shown.GetValueOrDefault(toastId)?.Entries ?? []]
            : [.. connection.Recent.Select(r => r.Entry).Where(e => e.IsUnread && _entries.ContainsKey(e.Item))];
        merged.Add(entry);

        // 前面的都讀掉或收回了，跳「有 1 則新通知」不如直接跳這一則
        if (merged.Count == 1)
        {
            connection.IsMerging = false;
            ShowItem(entry);
            return;
        }

        connection.IsMerging = true;
        Show(new Toast(toastId, connection.Title, $"有 {merged.Count} 則新通知"), hasContent: false, merged);
    }

    private void Announce()
    {
        _catchUpWait?.Stop();
        _catchUpWait = null;
        List<Entry> missed = [.. _missed.Where(MayShow)];
        _missed.Clear();

        if (missed.Count == 1)
        {
            ShowItem(missed[0]);
        }
        else if (missed.Count > 1)
        {
            // 先照插件第一次出現的順序排，再把同一種加起來
            var kinds = missed.GroupBy(e => e.ConnectionId).SelectMany(c => c).GroupBy(e => e.Item.Kind);
            var text = string.Join('、', kinds.Select(k => Count(k.Count(), k.Key)));
            Show(new Toast(CatchUpToastId, AppName, $"你不在時有 {text}"), hasContent: false, [.. missed]);
        }
    }

    private static string Count(int count, NotificationKind kind) => $"{count} {kind.Unit}{kind.Name}";

    private void ShowItem(Entry entry)
    {
        var (id, item, connection) = (ItemToastId(entry.ConnectionId, entry.Item.Id), entry.Item, ConnectionOf(entry.ConnectionId));
        var toast = _hideContent
            ? new Toast(id, connection.Title, Count(1, item.Kind))
            : new Toast(id, connection.Name.Length > 0 ? $"{connection.Name}：{item.Title}" : item.Title, item.Body);

        // 網址不能安全打開的話，按了也只會打開清單，所以不放這個按鈕
        ToastButton[] buttons = SafeAddress(item.OpenUri) is null ? [ReadButton, SnoozeButton] : [OpenButton, ReadButton, SnoozeButton];
        Show(toast with { Buttons = buttons }, hasContent: !_hideContent, [entry]);
    }

    // 倒數到最早的提醒時間。已經在倒數、而且會更早到的，就不換
    private void PlanReminder()
    {
        if (!_remindersStarted || _isDisposed || ReferenceEquals(_remindPlannedFor, _followed)) return;
        _remindPlannedFor = _followed;

        DateTimeOffset? earliest = null;
        foreach (var item in _followed)
        {
            if (item.RemindAt is { } at && (earliest is null || at < earliest)) earliest = at;
        }

        if (earliest is not { } next)
        {
            _remindWait?.Stop();
            _remindWait = null;
            return;
        }

        var now = _time.GetUtcNow();
        var wait = next - now;
        wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait < LongestRemindWait ? wait : LongestRemindWait;
        if (_remindWait is not null && _remindWaitEnd <= now + wait) return;

        _remindWait?.Stop();
        Countdown? countdown = null;
        countdown = new Countdown(wait, () => CheckReminders(countdown));
        _newCountdowns.Add(countdown);
        _remindWait = countdown;
        _remindWaitEnd = now + wait;
    }

    // 也在 timer 的執行緒上執行，那裡沒有人可以接例外，丟出去程式會當掉
    private void CheckReminders(Countdown? fired)
    {
        if (_isDisposed) return;

        try
        {
            IReadOnlyList<StoredItem> due = [];
            ChangeList(() => due = _store.RemindDue(), () =>
            {
                // 停掉的倒數可能剛好到時間，這時候不能把現在的倒數當成已經到了
                if (fired is not null && _remindWait == fired)
                {
                    _remindWait = null;
                    _remindPlannedFor = null;
                }

                Remind(due);
            });
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private void Remind(IReadOnlyList<StoredItem> due)
    {
        if (IsPaused) return;

        // 到時間之後、決定之前，可能已經被別的執行緒讀掉或刪掉
        List<Entry> entries = [.. due.Select(i => _entries.GetValueOrDefault(i.Item)).OfType<Entry>().Where(e => e.IsUnread)];
        if (entries.Count == 1)
            ShowItem(entries[0]);
        else if (entries.Count > 1)
            Show(new Toast(RemindToastId, AppName, $"有 {entries.Count} 則稍後提醒的通知"), hasContent: false, [.. entries]);
    }

    private void Show(Toast toast, bool hasContent, HashSet<Entry> entries)
    {
        // 同一個 Id 會直接換掉，不用先收回
        if (_shown.Remove(toast.Id, out var replaced))
        {
            foreach (var entry in replaced.Entries) entry.Toast = null;
        }

        var shown = new ShownToast(toast.Id, hasContent, entries);
        foreach (var entry in entries)
        {
            TakeOffScreen(entry);
            entry.Toast = shown;
        }

        _shown.Add(toast.Id, shown);
        _outputs.Add(() => _toasts.Show(toast));
    }

    // 通知裡還有別則沒讀的話留著
    private void TakeOffScreen(Entry entry)
    {
        if (entry.Toast is not { } toast) return;

        entry.Toast = null;
        toast.Entries.Remove(entry);
        if (toast.Entries.Count > 0) return;

        _shown.Remove(toast.Id);
        _outputs.Add(() => _toasts.Withdraw(toast.Id));
    }

    private void Forget(Entry entry)
    {
        if (!entry.IsHeld) _hasChanged = true;
        _entries.Remove(entry.Item);
        _vanished.Add((entry.ConnectionId, entry.Item.Id));
        Withdraw(entry);
    }

    // 不再等、不再補漏，已經跳出去的收回
    private void Withdraw(Entry entry)
    {
        entry.IsHeld = false;
        entry.Hold?.Stop();
        _missed.Remove(entry);
        TakeOffScreen(entry);
    }

    private Connection ConnectionOf(string connectionId)
    {
        if (!_connections.TryGetValue(connectionId, out var connection)) _connections[connectionId] = connection = new Connection();
        return connection;
    }

    private Countdown Later(TimeSpan length, Action decide)
    {
        var countdown = new Countdown(length, () => Decide(decide));
        _newCountdowns.Add(countdown);
        return countdown;
    }

    // 往回跳的當成很久以前，不然會一直合併下去
    private bool IsWithin(long timestamp, TimeSpan length) => _time.GetElapsedTime(timestamp) is var ago && ago >= TimeSpan.Zero && ago < length;

    // 清單裡的一則，已讀和在回收桶的也有，變回未讀時才認得出來不是新的
    private sealed class Entry(string connectionId, NotificationItem item)
    {
        public string ConnectionId => connectionId;

        public NotificationItem Item => item;

        // 上次比對時清單裡的樣子
        public required StoredItem Stored { get; set; }

        // 等稍後提醒的存成未讀，但使用者看不到，不算
        public bool IsUnread => Stored is { IsRead: false, IsInTrash: false, IsSnoozed: false };

        public bool IsHeld { get; set; }

        public Countdown? Hold { get; set; }

        // 畫面上哪一則通知包含這一則
        public ShownToast? Toast { get; set; }
    }

    private sealed class Connection
    {
        // 空的代表還不知道，或插件沒有取名稱
        public string Name { get; set; } = "";

        public string Title => Name.Length > 0 ? Name : AppName;

        // 10 秒內出現的，讀過的也算，不然邊讀邊來的話會一直跳
        public List<(Entry Entry, long ShownAt)> Recent { get; } = [];

        public bool IsMerging { get; set; }
    }

    // Entries 是裡面還沒讀的
    private sealed class ShownToast(string id, bool hasContent, HashSet<Entry> entries)
    {
        public string Id => id;

        public bool HasContent => hasContent;

        public HashSet<Entry> Entries => entries;
    }

    // 倒數一次。停掉的時候可能還沒開始，或剛好時間到，所以時間到了要自己檢查還算不算數
    private sealed class Countdown(TimeSpan length, Action onEnd)
    {
        private ITimer? _timer;

        public void Start(TimeProvider time) => _timer = time.CreateTimer(_ => onEnd(), null, length, Timeout.InfiniteTimeSpan);

        public void Stop() => _timer?.Dispose();
    }
}
