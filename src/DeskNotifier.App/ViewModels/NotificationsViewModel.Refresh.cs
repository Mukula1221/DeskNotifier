using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

// 「重新整理」：請插件現在就檢查有沒有新的
public sealed partial class NotificationsViewModel
{
    // 看得完一句話的時間
    private static readonly TimeSpan NothingNewStays = TimeSpan.FromSeconds(4);

    private bool _isRefreshing;
    private string? _refreshText;
    private IReadOnlyList<RefreshResult> _notRefreshed = [];
    private ITimer? _refreshTextTimer;

    // 換地方或又按了一次之後，前一次的結果就不算數了
    private int _refreshRound;

    /// <summary>按了 <see cref="RefreshProblem"/>，要到這組連線的設定。</summary>
    public event Action<string>? SettingsRequested;

    /// <summary>有「重新整理」的按鈕：在「所有通知」、一個插件或群組。回收桶這些地方沒有東西可以檢查。</summary>
    public bool CanRefresh => _place is { Kind: ListKind.All or ListKind.Group } or { Kind: ListKind.Plugin, ConnectionId: not null };

    /// <summary>正在檢查，按鈕換成轉圈的圖示。這時候再按沒有作用。</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>檢查完沒有新的時候，按鈕旁邊的「沒有新通知」，過幾秒自己消失。其他時候是 null。</summary>
    public string? RefreshText
    {
        get => _refreshText;
        private set => SetProperty(ref _refreshText, value);
    }

    /// <summary>有插件沒有檢查到，例如「Outlook 沒有檢查：需要重新登入」。都檢查過了是 null。</summary>
    public string? RefreshProblem => _notRefreshed switch
    {
        [] => null,
        [var one] => $"{one.Plugin.DisplayName} 沒有檢查：{one.Problem}",
        var many => $"{string.Join('、', many.Select(r => r.Plugin.DisplayName))} 沒有檢查",
    };

    /// <summary>每個沒有檢查到的插件和原因，一行一個。</summary>
    public string? RefreshProblemTip => _notRefreshed.Count == 0 ? null : string.Join('\n', _notRefreshed.Select(r => $"{r.Plugin.DisplayName}：{r.Problem}"));

    /// <summary>「重新整理」：檢查現在看的這個地方。正在檢查，或這裡沒有東西可以檢查的話什麼都不做。</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>按了 <see cref="RefreshProblem"/>：到第一個沒有檢查到的插件的設定。</summary>
    public IRelayCommand ShowRefreshProblemCommand { get; }

    private async Task RefreshHereAsync()
    {
        if (IsRefreshing || !CanRefresh) return;

        EndRefresh();
        var round = _refreshRound;
        var place = _place;
        var before = _center.Inbox.Select(i => i.Key).ToHashSet();
        IsRefreshing = true;
        IReadOnlyCollection<string>? connections = place.Kind == ListKind.All ? null : place.Kind == ListKind.Group ? place.Connections : [place.ConnectionId!];
        var results = await _plugins.RefreshAsync(connections);
        if (_isDisposed || round != _refreshRound) return;

        IsRefreshing = false;

        // 好幾個插件一起檢查時，使用者自己停用的不用講
        var wanted = place.Kind == ListKind.Plugin ? results : [.. results.Where(r => r.Plugin.State.Condition != PluginCondition.Disabled)];
        ShowNotRefreshed([.. wanted.Where(r => r.Problem is not null)]);
        var checkedNow = results.Select(r => r.Plugin.ConnectionId).ToHashSet();
        var hasNew = _center.Inbox.Any(i => checkedNow.Contains(i.ConnectionId) && !before.Contains(i.Key));
        if (hasNew || _notRefreshed.Count > 0) return;

        RefreshText = wanted.Count == 0 ? "沒有啟用的插件" : "沒有新通知";
        _refreshTextTimer = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() =>
        {
            if (round == _refreshRound) RefreshText = null;
        }), null, NothingNewStays, Timeout.InfiniteTimeSpan);
    }

    // 上一次的結果收掉，還在檢查的不等了
    private void EndRefresh()
    {
        _refreshRound++;
        _refreshTextTimer?.Dispose();
        _refreshTextTimer = null;
        IsRefreshing = false;
        RefreshText = null;
        ShowNotRefreshed([]);
    }

    private void ShowNotRefreshed(IReadOnlyList<RefreshResult> results)
    {
        if (_notRefreshed.Count == 0 && results.Count == 0) return;
        _notRefreshed = results;
        OnPropertyChanged(nameof(RefreshProblem));
        OnPropertyChanged(nameof(RefreshProblemTip));
    }

    // 使用者照說明重新登入，或插件自己連上了，就不用再講
    private void HideSolvedProblems() => ShowNotRefreshed([.. _notRefreshed.Where(r => r.Plugin.State.Label == r.Problem)]);
}
