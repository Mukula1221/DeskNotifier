using System.Runtime.ExceptionServices;

namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 照加入的順序執行，一次只執行一個。在鎖裡面 <see cref="Add"/>，出了鎖再 <see cref="Run"/>，就能在鎖外面執行，順序又和鎖裡面決定的一樣。
/// 可以從多個執行緒使用，也可以在執行到一半的時候呼叫。
/// </summary>
internal sealed class ActionQueue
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
    /// 執行到沒有東西為止，包含別的執行緒剛加入的。已經有人在執行的話馬上返回，由那個人做完。
    /// </summary>
    /// <exception cref="AggregateException">有兩個以上的動作丟例外。只有一個的話，原樣丟出來。不管哪一種，其他的動作都先做完了。</exception>
    public void Run()
    {
        lock (_gate)
        {
            if (_isRunning) return;
            _isRunning = true;
        }

        var errors = new List<Exception>();
        while (TakeNext() is { } action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        if (errors.Count == 1) ExceptionDispatchInfo.Throw(errors[0]);
        if (errors.Count > 1) throw new AggregateException(errors);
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
