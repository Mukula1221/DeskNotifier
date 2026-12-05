using DeskKit.Core.Text;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 插件出問題時跳通知。系統可能把常駐圖示收起來，所以不能只靠圖示。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>連不上滿 10 分鐘跳一次，同一次斷線只跳一次。重試時短暫變成連線中不算恢復，要變成正常或停用才算。設定可以關掉。</item>
/// <item>需要重新登入、出錯已停止馬上跳，設定關掉也跳，因為不處理就再也收不到通知。</item>
/// <item>變成正常或停用時，收回跳過的那則。</item>
/// </list>
/// <para>每組連線最多一則，新的換掉舊的。所有成員都可以從多個執行緒呼叫。</para>
/// </remarks>
public sealed class StatusAlerts : IDisposable
{
    private const int MaxNameLength = 50;

    private static readonly TimeSpan AlertAfter = TimeSpan.FromMinutes(10);

    private readonly NotificationCenter _center;
    private readonly Func<bool> _alertWhenDisconnected;
    private readonly TimeProvider _time;

    // 鎖裡面不建立 timer、不跳通知：時間到的 timer 可能當場執行 callback，跳通知會執行別人的 handler
    private readonly object _gate = new();
    private readonly Dictionary<string, Connection> _connections = [];
    private bool _isDisposed;

    /// <summary>準備好提醒，還沒有任何連線。</summary>
    /// <param name="center">跳通知的地方。</param>
    /// <param name="alertWhenDisconnected">連不上滿 10 分鐘時要不要跳，時間到才問。</param>
    /// <param name="time">計時用。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public StatusAlerts(NotificationCenter center, Func<bool> alertWhenDisconnected, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(alertWhenDisconnected);
        ArgumentNullException.ThrowIfNull(time);

        _center = center;
        _alertWhenDisconnected = alertWhenDisconnected;
        _time = time;
    }

    /// <summary>一組連線的狀態變了。一樣的狀態再傳一次不會再跳。</summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="plugin">哪個插件，名稱會顯示在通知上。</param>
    /// <param name="state">新的狀態。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionId"/> 是空字串。</exception>
    public void Update(string connectionId, PluginInfo plugin, PluginState state)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(state);

        var name = DisplayText.Clean(plugin.Name ?? "", MaxNameLength) is { Length: > 0 } cleaned ? cleaned : "插件";
        string? title = null;
        var withdraws = false;
        Disconnection? started = null;
        Connection connection;

        lock (_gate)
        {
            if (_isDisposed) return;

            if (!_connections.TryGetValue(connectionId, out connection!)) _connections[connectionId] = connection = new Connection();
            var isNew = connection.Condition != state.Condition;
            connection.Condition = state.Condition;
            connection.Name = name;

            switch (state.Condition)
            {
                case PluginCondition.Unreachable:
                    // 只在這裡記：重試時短暫的連線中沒有原因，時間剛好到的話，提醒的內文會是空的
                    connection.Reason = state.Reason ?? "";
                    if (connection.Disconnection is null) started = connection.Disconnection = new Disconnection();
                    break;
                case PluginCondition.Connecting:
                    break;
                case PluginCondition.SignInNeeded:
                    connection.EndDisconnection();
                    if (isNew) title = $"{name} 需要重新登入";
                    break;
                case PluginCondition.Stopped:
                    connection.EndDisconnection();
                    if (isNew) title = $"{name} 出錯，已經停止";
                    break;
                default:
                    // 正常或停用，之前的提醒已經不對了
                    connection.EndDisconnection();
                    withdraws = connection.HasAlert;
                    connection.HasAlert = false;
                    break;
            }

            if (title is not null) connection.HasAlert = true;
        }

        if (started is not null) StartTimer(connectionId, connection, started);
        if (title is not null) _center.ShowStatus(connectionId, title, state.Reason ?? "");
        if (withdraws) _center.WithdrawStatus(connectionId);
    }

    /// <summary>不再跳任何通知。已經跳出來的不會收回。可以重複呼叫。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _isDisposed = true;
            foreach (var connection in _connections.Values) connection.EndDisconnection();
        }
    }

    private void StartTimer(string connectionId, Connection connection, Disconnection disconnection)
    {
        var timer = _time.CreateTimer(_ => OnDisconnectedTooLong(connectionId, connection, disconnection), null, AlertAfter, Timeout.InfiniteTimeSpan);
        lock (_gate)
        {
            // 建立 timer 的時候可能已經恢復了
            if (connection.Disconnection == disconnection && !_isDisposed) disconnection.Timer = timer;
            else timer.Dispose();
        }
    }

    private void OnDisconnectedTooLong(string connectionId, Connection connection, Disconnection disconnection)
    {
        string name, reason;
        lock (_gate)
        {
            if (_isDisposed || connection.Disconnection != disconnection || disconnection.TimeIsUp) return;

            // 不管有沒有跳，這一次斷線都不再跳
            disconnection.TimeIsUp = true;
            (name, reason) = (connection.Name, connection.Reason);
        }

        if (!_alertWhenDisconnected()) return;

        lock (_gate)
        {
            // 問設定的時候可能剛好恢復了
            if (_isDisposed || connection.Disconnection != disconnection) return;
            connection.HasAlert = true;
        }

        _center.ShowStatus(connectionId, $"{name} 已經 10 分鐘連不上", reason);
    }

    private sealed class Connection
    {
        public PluginCondition? Condition { get; set; }

        public string Name { get; set; } = "";

        // 最近一次連不上的原因，跳斷線提醒時用
        public string Reason { get; set; } = "";

        // 連不上之後到恢復之前都是同一個，恢復時是 null
        public Disconnection? Disconnection { get; set; }

        // 跳過提醒還沒收回，恢復時要收
        public bool HasAlert { get; set; }

        public void EndDisconnection()
        {
            Disconnection?.Timer?.Dispose();
            Disconnection = null;
        }
    }

    private sealed class Disconnection
    {
        public ITimer? Timer { get; set; }

        public bool TimeIsUp { get; set; }
    }
}
