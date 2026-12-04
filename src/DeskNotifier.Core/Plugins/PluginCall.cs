using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>替使用者按的「測試連線」「載入清單」呼叫插件：最多等 30 秒，失敗的原因翻成給使用者看的話。</summary>
internal static class PluginCall
{
    public const string Crashed = "插件發生錯誤，詳細內容在 log";

    private const int MaxReasonLength = 200;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>成功時 Problem 是 null。使用者取消就丟 <see cref="OperationCanceledException"/>。</summary>
    public static async Task<(T? Result, string? Problem)> RunAsync<T>(
        Func<CancellationToken, Task<T>> call, TimeProvider time, FileLog log, string logSource, CancellationToken cancelled)
    {
        using var timeout = new CancellationTokenSource(Timeout, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancelled, timeout.Token);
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
            return (default, "等太久沒有回應");
        }
        // 只有約定裡的兩種例外會讀訊息。這兩種是 sealed，讀 Message 不會執行插件的程式
        catch (PluginUnreachableException ex)
        {
            return (default, ReasonOf(ex, "連不到服務"));
        }
        catch (PluginSignInException ex)
        {
            return (default, ReasonOf(ex, "帳號或密碼錯誤"));
        }
        catch (Exception ex)
        {
            // 插件呼叫的 PollRequest.Log 只會到 Trace，所以主程式要自己記下來，使用者才找得到原因
            log.Write(logSource, ex);
            return (default, Crashed);
        }
    }

    private static string ReasonOf(Exception error, string fallback) =>
        DisplayText.Clean(error.Message, MaxReasonLength) is { Length: > 0 } reason ? reason : fallback;

    // 不等了之後才失敗的，沒有人看的例外會觸發 TaskScheduler.UnobservedTaskException
    private static void IgnoreLateError(Task task) => task.ContinueWith(
        static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}
