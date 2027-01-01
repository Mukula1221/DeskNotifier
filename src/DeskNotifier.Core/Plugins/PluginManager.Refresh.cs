using System.Runtime.CompilerServices;

namespace DeskNotifier.Core.Plugins;

/// <summary>「重新整理」一組連線的結果。</summary>
/// <param name="Plugin">哪一組連線。</param>
/// <param name="Problem">沒有檢查的原因，例如「需要重新登入」。檢查過了是 null。</param>
public sealed record RefreshResult(PluginEntry Plugin, string? Problem);

public sealed partial class PluginManager
{
    // 有的服務要好幾秒才回答。再久的話使用者早就不等了
    private static readonly TimeSpan RefreshPatience = TimeSpan.FromMinutes(1);

    // 連按好幾次時，不會一直打別人的伺服器
    private static readonly TimeSpan RefreshGap = TimeSpan.FromSeconds(5);

    // 用執行的那一份來記：存了新的設定會換一份，舊的結果就不算數了
    private readonly ConditionalWeakTable<PluginRunner, Task<(string? Problem, DateTimeOffset At)>> _refreshes = [];

    /// <summary>
    /// 請插件現在就檢查有沒有新的，不用斷線重連。完成時新的通知已經放進收件夾了。連不上、正在等重試的馬上重試。
    /// 上一次還沒檢查完的一起等，檢查完不到 5 秒的直接用上一次的結果。最多等 1 分鐘。
    /// </summary>
    /// <param name="connectionIds">哪幾組連線，null 是全部。沒有的略過。</param>
    /// <returns>每一組的結果。停用的也在裡面。</returns>
    public async Task<IReadOnlyList<RefreshResult>> RefreshAsync(IReadOnlyCollection<string>? connectionIds = null)
    {
        if (_isDisposed) return [];
        var asked = _plugins.Where(p => connectionIds is null || connectionIds.Contains(p.ConnectionId)).ToList();
        return await Task.WhenAll(asked.Select(async p => new RefreshResult(p, await RefreshOneAsync(p).ConfigureAwait(false)))).ConfigureAwait(false);
    }

    private async Task<string?> RefreshOneAsync(PluginEntry entry)
    {
        // 這幾種不會自己重試，也不能用上一次的結果：可能剛檢查完就停用了
        var state = entry.State;
        if (entry.Runner is not { } runner || state.Condition is not (PluginCondition.Ok or PluginCondition.Connecting or PluginCondition.Unreachable)) return state.Label;

        Task<(string? Problem, DateTimeOffset At)> check;
        lock (_refreshes)
        {
            var hasLast = _refreshes.TryGetValue(runner, out var last) && (!last.IsCompleted || (last.IsCompletedSuccessfully && _time.GetUtcNow() - last.Result.At < RefreshGap));
            check = hasLast ? last! : CheckNowAsync(runner, entry.LogSource);
            _refreshes.AddOrUpdate(runner, check);
        }

        return (await check.ConfigureAwait(false)).Problem;
    }

    private async Task<(string? Problem, DateTimeOffset At)> CheckNowAsync(PluginRunner runner, string logSource)
    {
        string? problem;
        try
        {
            problem = (await runner.RefreshAsync().WaitAsync(RefreshPatience, _time).ConfigureAwait(false))?.Label;
        }
        catch (TimeoutException)
        {
            _log.Write(logSource, $"重新整理等了 {RefreshPatience.TotalSeconds:0} 秒沒有回應");
            problem = "還沒有回應";
        }

        return (problem, _time.GetUtcNow());
    }
}
