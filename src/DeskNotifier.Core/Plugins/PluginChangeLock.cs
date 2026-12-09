namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 同一時間只有一件事在改已安裝的插件：從檔案安裝、移除、新增或移除一組連線、匯入設定、下載好的插件交給安裝流程。
/// 下載插件在沒有開視窗時也會跑，所以不能只靠「插件」畫面把按鈕擋住。可以從多個執行緒同時呼叫。
/// </summary>
public sealed class PluginChangeLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>等到輪到自己。做完要 Dispose 回傳的物件，Dispose 兩次也只放開一次。</summary>
    /// <param name="cancel">取消等待。</param>
    /// <returns>拿到鎖時完成，Dispose 就放開。</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> 取消了。</exception>
    public async Task<IDisposable> EnterAsync(CancellationToken cancel = default)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        return new Held(_gate);
    }

    private sealed class Held(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}
