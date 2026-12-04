namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 照加入的順序執行，一次只執行一個。在鎖裡面 <see cref="Add"/>，出了鎖再 <see cref="Run"/>，就能在鎖外面執行，順序又和鎖裡面決定的一樣。
/// 可以從多個執行緒使用，也可以在執行到一半的時候呼叫。
/// </summary>
/// <param name="onFailure">
/// 有一個動作丟了例外，在執行那個動作的執行緒上馬上呼叫，之後接著做下一個。不能丟例外，丟了的話佇列會停住，之後加入的都不會執行。
/// </param>
internal sealed class ActionQueue(Action<Exception> onFailure)
{
    private readonly object _gate = new();
    private readonly Queue<Action> _actions = new();
    private bool _isRunning;
    private bool _isClosed;

    /// <summary>排到最後面，還不會執行。<see cref="Close"/> 之後沒有作用。</summary>
    public void Add(Action action)
    {
        lock (_gate)
        {
            if (!_isClosed) _actions.Enqueue(action);
        }
    }

    /// <summary>
    /// 執行到沒有東西為止，包含別的執行緒剛加入的。已經有人在執行的話馬上返回，由那個人做完。動作丟的例外交給 onFailure，不會丟出來。
    /// </summary>
    public void Run()
    {
        lock (_gate)
        {
            if (_isRunning) return;
            _isRunning = true;
        }

        // 執行的人不一定是加入動作的人，可能是 timer 或畫面執行緒，丟出去沒有人接得住
        while (TakeNext() is { } action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                onFailure(ex);
            }
        }
    }

    /// <summary>丟掉還沒執行的，之後也不再收。不等正在執行的那一個。</summary>
    public void Close()
    {
        lock (_gate)
        {
            _isClosed = true;
            _actions.Clear();
        }
    }

    private Action? TakeNext()
    {
        lock (_gate)
        {
            if (_actions.TryDequeue(out var action)) return action;

            // 和「沒有東西了」在同一個鎖裡面，不然剛好在這時候加入的沒有人執行
            _isRunning = false;
            return null;
        }
    }
}
