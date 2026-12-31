using DeskKit.Core.Storage;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>替使用者按的「測試連線」「載入清單」呼叫插件：最多等 30 秒，失敗的原因翻成給使用者看的話。</summary>
internal static class PluginCall
{
    public const string Crashed = "插件發生錯誤，詳細內容在 log";

    public const string TooSlow = "等太久沒有回應";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>成功時 Problem 是 null。使用者取消就丟 <see cref="OperationCanceledException"/>。</summary>
    public static async Task<(T? Result, string? Problem)> RunAsync<T>(
        Func<CancellationToken, Task<T>> call, TimeProvider time, FileLog log, string logSource, CancellationToken cancelled)
    {
        using var timeout = new CancellationTokenSource(Timeout, time);
        return await RunAsync(call, timeout.Token, log, logSource, cancelled).ConfigureAwait(false);
    }

    /// <summary>和上面一樣，什麼時候算等太久由 <paramref name="timeout"/> 決定。</summary>
    public static async Task<(T? Result, string? Problem)> RunAsync<T>(
        Func<CancellationToken, Task<T>> call, CancellationToken timeout, FileLog log, string logSource, CancellationToken cancelled)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancelled, timeout);
        try
        {
            // 插件在第一個 await 之前就同步卡住的話，直接呼叫會連 WaitAsync 都走不到，呼叫的畫面執行緒也跟著卡住
            var task = Task.Run(() => call(both.Token) ?? throw new InvalidOperationException("插件回傳的 Task 是 null。"), CancellationToken.None);
            IgnoreLateError(task);

            // 時間到就不等了，插件不理會取消也一樣
            return (await task.WaitAsync(both.Token).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return (default, TooSlow);
        }
        catch (PluginUnreachableException ex)
        {
            return (default, PluginReasons.Unreachable(ex));
        }
        catch (PluginSignInException ex)
        {
            return (default, PluginReasons.SignIn(ex));
        }
        catch (Exception ex)
        {
            // 插件呼叫的 PollRequest.Log 只會到 Trace，所以主程式要自己記下來，使用者才找得到原因
            log.Write(logSource, ex);
            return (default, Crashed);
        }
    }

    // 不等了之後才失敗的，沒有人看的例外會觸發 TaskScheduler.UnobservedTaskException
    private static void IgnoreLateError(Task task) => task.ContinueWith(
        static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}
