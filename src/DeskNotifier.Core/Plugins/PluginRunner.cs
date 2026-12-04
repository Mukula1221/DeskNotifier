using System.Runtime.ExceptionServices;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Core.Work;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 讓一組連線的插件一直執行，並把 <see cref="Supervisor"/> 的狀態翻成插件的狀態。重試、當掉次數、停止逾時都由 <see cref="Supervisor"/> 負責。
/// </summary>
/// <remarks>
/// <para>
/// 每次執行都呼叫 createContext 拿新的 <see cref="PluginContext"/>，那一次結束或被放棄時關掉。
/// 共用一個的話，不理會停止的舊執行之後還能送通知進來。
/// </para>
/// <para>
/// 每次開始執行都告訴通知中心開始補漏。需要重新登入、出錯已停止、停用時告訴它不會再補了，別的連線才不用白等。
/// 連不上、正在重試的不算補完。
/// </para>
/// <para>
/// 登入失敗不會自己重試，<see cref="Reconnect"/> 也不會，要呼叫 <see cref="Start"/>。所有成員都可以從多個執行緒呼叫。
/// </para>
/// </remarks>
public sealed class PluginRunner : IAsyncDisposable
{
    private const string LogSource = "插件";
    private const int MaxReasonLength = 200;

    private static readonly SupervisorOptions Defaults = new();

    private readonly INotifierPlugin _plugin;
    private readonly Func<IWorkSignal, PluginContext> _createContext;
    private readonly FileLog _log;
    private readonly Supervisor _supervisor;

    // 鎖裡面只呼叫 Supervisor 會馬上返回的方法，不執行插件和事件的 handler
    private readonly object _gate = new();
    private readonly List<Run> _runs = [];
    private PluginState _state = new(PluginCondition.Disabled);
    private PluginContext? _lastContext;
    private bool _isDisposed;

    // 插件說登入失敗之後，直到使用者呼叫 Start 之前都不再執行插件。
    // Reconnect 剛好碰上登入失敗時，Supervisor 不算那一次的結果，只靠 GaveUp 擋不住
    private ExceptionDispatchInfo? _signInProblem;

    /// <summary>準備好執行插件，但還不會開始，要呼叫 <see cref="Start"/>。</summary>
    /// <param name="plugin">要執行的插件。</param>
    /// <param name="createContext">每次執行開始時呼叫，參數是那一次的 <see cref="IWorkSignal"/>。</param>
    /// <param name="log">記錄插件丟的例外。</param>
    /// <param name="time">重試和停止的時限都用這個時間。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public PluginRunner(INotifierPlugin plugin, Func<IWorkSignal, PluginContext> createContext, FileLog log, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(createContext);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);

        _plugin = plugin;
        _createContext = createContext;
        _log = log;
        _supervisor = new Supervisor(RunOnceAsync, Defaults with { Classify = Classify, HandlerFailed = error => _log.Write(Source, error) }, time);
        _supervisor.StateChanged += OnWorkStateChanged;
    }

    /// <summary>目前的狀態。<see cref="StateChanged"/> 觸發之前就已經是新的。</summary>
    public PluginState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    /// <summary>
    /// 狀態可能變了，讀 <see cref="State"/>。在背景執行緒上一個一個觸發，要更新畫面的話自己切換到畫面執行緒，而且不要同步等。
    /// handler 丟的例外記到 log。
    /// </summary>
    public event Action<PluginRunner>? StateChanged;

    private string Source => $"{LogSource} {Volatile.Read(ref _lastContext)?.ConnectionId}";

    /// <summary>開始執行，馬上返回。正在執行時不做任何事。需要重新登入、出錯已停止的，從頭開始重新算。</summary>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _signInProblem = null;
            _supervisor.Start();
        }
    }

    /// <summary>
    /// 電腦醒來或網路恢復時呼叫。在等重試的馬上重試，正在執行的停掉再開始，因為連線可能已經斷了但插件不知道。
    /// 需要重新登入、出錯已停止、已停用的不動。
    /// </summary>
    /// <returns>
    /// 會開始新的一次執行就是 true：原本在等重試，或正在執行而被停掉再開始。
    /// 需要重新登入、出錯已停止、已停用、還沒開始或已經 <see cref="DisposeAsync"/> 的，什麼都沒做，是 false。
    /// 回傳 true 的連線會重新補漏。好幾組一起重新連線時，要替這些連線呼叫 <c>NotificationCenter.CatchUpStarted</c>，
    /// 補漏才會合併成一則。
    /// </returns>
    public bool Reconnect()
    {
        lock (_gate)
        {
            if (_isDisposed) return false;

            switch (_supervisor.State.Condition)
            {
                case WorkCondition.Waiting:
                    _supervisor.RetryNow();
                    return true;
                case WorkCondition.Starting or WorkCondition.Running:
                    // Supervisor 會等舊的那一次結束或被放棄，才開始新的，所以同時只會有一次在執行
                    _ = StopRunsAsync();
                    _supervisor.Start();
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// 停止執行，狀態變成已停用。完成的時候，插件已經結束，或等滿 10 秒被放棄，之後它送什麼都不理會。插件丟的例外不會從這裡丟出來。
    /// </summary>
    /// <returns>停止完成時完成的 task。</returns>
    public async Task StopAsync()
    {
        Task stopped;
        lock (_gate) stopped = StopRunsAsync();
        await stopped.ConfigureAwait(false);

        PluginContext? last;
        lock (_gate)
        {
            // 停止中又呼叫了 Start，新的那一次會自己更新狀態
            if (_supervisor.State.Condition != WorkCondition.Stopped) return;

            _state = new PluginState(PluginCondition.Disabled);
            last = _lastContext;
        }

        // 停止的通知可能因為逾時沒送出來，所以這裡自己做一次
        last?.FinishCatchUp();
        RaiseStateChanged();
    }

    /// <summary>和 <see cref="StopAsync"/> 一樣，之後不能再呼叫 <see cref="Start"/>。可以重複呼叫。</summary>
    /// <returns>停止完成時完成的 task。</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_gate) _isDisposed = true;
        await StopAsync().ConfigureAwait(false);
        await _supervisor.DisposeAsync().ConfigureAwait(false);
    }

    private static FailureKind Classify(Exception error) => error switch
    {
        PluginUnreachableException => FailureKind.Retry,
        PluginSignInException => FailureKind.GiveUp,
        _ => FailureKind.Crash,
    };

    private static PluginState Translate(WorkState work) => work.Condition switch
    {
        WorkCondition.Starting => new PluginState(PluginCondition.Connecting),
        WorkCondition.Running => new PluginState(PluginCondition.Ok),
        WorkCondition.Waiting when work.Error is PluginUnreachableException unreachable =>
            new PluginState(PluginCondition.Unreachable, ReasonOf(unreachable, "連不到服務")),
        // 當掉之後也在等重試，但不能顯示例外的訊息，那是寫給找問題的人看的
        WorkCondition.Waiting => new PluginState(PluginCondition.Unreachable, "插件發生錯誤，等一下再試"),
        WorkCondition.GaveUp => new PluginState(PluginCondition.SignInNeeded, ReasonOf(work.Error, "帳號或密碼錯誤")),
        WorkCondition.Crashed => new PluginState(PluginCondition.Stopped, $"插件發生錯誤，已經試了 {Defaults.MaxCrashes} 次"),
        _ => new PluginState(PluginCondition.Disabled),
    };

    // 只有約定裡的兩種例外會讀訊息。這兩種是 sealed，讀 Message 不會執行插件的程式
    private static string ReasonOf(Exception? error, string fallback) =>
        error is PluginUnreachableException or PluginSignInException && DisplayText.Clean(error.Message, MaxReasonLength) is { Length: > 0 } reason
            ? reason
            : fallback;

    // 只能在鎖裡面呼叫。停止要求之後才登記的執行看得到 token 已經取消，自己不會開始，所以這裡不會漏掉
    private Task StopRunsAsync()
    {
        var stopping = _supervisor.StopAsync();
        List<PluginContext> stopped = [.. _runs.Where(r => r.Stopping.IsCancellationRequested).Select(r => r.Context)];
        return CloseWhenStoppedAsync(stopping, stopped);
    }

    // 停止完成時還沒結束的，就是被放棄的
    private static async Task CloseWhenStoppedAsync(Task stopping, List<PluginContext> contexts)
    {
        await stopping.ConfigureAwait(false);
        foreach (var context in contexts) context.Close();
    }

    private async Task RunOnceAsync(IWorkSignal signal, CancellationToken stopping)
    {
        PluginContext context;
        try
        {
            context = _createContext(signal);
        }
        catch (Exception ex)
        {
            _log.Write(Source, ex);
            throw;
        }

        var run = new Run(context, stopping);
        List<PluginContext> abandoned;
        lock (_gate)
        {
            if (stopping.IsCancellationRequested)
            {
                context.Close();
                throw new OperationCanceledException(stopping);
            }

            Volatile.Write(ref _lastContext, context);
            if (_signInProblem is { } problem)
            {
                context.Close();
                problem.Throw();
            }

            // Supervisor 等停止完成才開始新的一次，所以這時還沒結束、已經取消的都是被放棄的。
            // CloseWhenStoppedAsync 也會關，但不保證在新的一次開始之前
            abandoned = [.. _runs.Where(r => r.Stopping.IsCancellationRequested).Select(r => r.Context)];
            _runs.Add(run);
        }

        foreach (var old in abandoned) old.Close();

        var source = $"{LogSource} {context.ConnectionId}";
        try
        {
            context.StartCatchUp();
            await _plugin.RunAsync(context, stopping).ConfigureAwait(false);
            if (!stopping.IsCancellationRequested) _log.Write(source, "沒有人要求停止，插件卻自己結束了");
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 被放棄的那一次很久以後才說登入失敗的話，那時候可能已經換了密碼，不能拿來擋新的執行
            if (ex is PluginSignInException && !context.IsClosed)
            {
                lock (_gate) _signInProblem = ExceptionDispatchInfo.Capture(ex);
            }

            _log.Write(source, ex);
            throw;
        }
        finally
        {
            lock (_gate) _runs.Remove(run);
            context.Close();
        }
    }

    private void OnWorkStateChanged(WorkState work)
    {
        var translated = Translate(work);
        if (work.Condition is WorkCondition.GaveUp or WorkCondition.Crashed) Volatile.Read(ref _lastContext)?.FinishCatchUp();

        lock (_gate)
        {
            var current = _supervisor.State.Condition;

            // Reconnect 停掉再開始時的 Stopped，接著就會有新的狀態
            if (work.Condition == WorkCondition.Stopped && current != WorkCondition.Stopped) return;

            // 已經要求停止的話，還沒送完的舊狀態不能蓋掉已停用
            _state = current == WorkCondition.Stopped ? new PluginState(PluginCondition.Disabled) : translated;
        }

        RaiseStateChanged();
    }

    // 每個 handler 分開呼叫，一個壞掉時其他的還是收得到
    private void RaiseStateChanged()
    {
        foreach (var handler in Delegate.EnumerateInvocationList(StateChanged))
        {
            try
            {
                handler(this);
            }
            catch (Exception ex)
            {
                _log.Write(Source, ex);
            }
        }
    }

    private sealed class Run(PluginContext context, CancellationToken stopping)
    {
        public PluginContext Context => context;

        public CancellationToken Stopping => stopping;
    }
}
