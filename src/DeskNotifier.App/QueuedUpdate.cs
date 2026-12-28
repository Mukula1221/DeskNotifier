using Avalonia.Threading;

namespace DeskNotifier.App;

/// <summary>
/// 把更新畫面的工作排進畫面執行緒。還沒輪到之前要求幾次都只做一次：補漏一次送來上百則時，每一則都會要求，而更新一次就會讀到全部。
/// </summary>
/// <param name="update">更新畫面。在畫面執行緒上執行，自己讀最新的資料。</param>
internal sealed class QueuedUpdate(Action update)
{
    private int _isQueued;

    /// <summary>要求更新，馬上返回。可以從任何執行緒呼叫，所以可以直接接在事件上。</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _isQueued, 1) == 1) return;

        // 用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
        Dispatcher.UIThread.Post(() =>
        {
            // 先放開再更新，更新到一半又有變化的話會再排一次
            Interlocked.Exchange(ref _isQueued, 0);
            update();
        });
    }
}
