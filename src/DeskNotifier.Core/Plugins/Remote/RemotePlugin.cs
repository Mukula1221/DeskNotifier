using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using DeskKit.Core.Messaging;
using DeskKit.Core.Plugins;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins.Remote;

/// <summary>
/// 主程式這邊的插件：每個呼叫都轉給插件執行程式，再把結果還原成插件原本會丟的例外。
/// 沒有開著的插件執行程式就重開一支，沒有進行中的呼叫超過 30 秒就關掉。
/// </summary>
internal sealed class RemotePlugin : INotifierPlugin, IAsyncDisposable
{
    private static readonly TimeSpan IntroPatience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CancelPatience = TimeSpan.FromSeconds(10);

    // 啟動時啟用的插件，載入完馬上就要執行。這段時間不關，同一個插件才不會開兩次
    private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);

    private readonly IPluginProcessLauncher _launcher;
    private readonly PluginHostRequest _request;
    private readonly TimeProvider _time;
    private readonly PluginInfo? _info;
    private readonly IReadOnlyList<SettingField>? _fields;
    private readonly RemoteError? _infoError;
    private readonly object _gate = new();
    private Task<Connection>? _connection;
    private int _busy;
    private ITimer? _idle;
    private bool _isDisposed;

    private RemotePlugin(
        IPluginProcessLauncher launcher, PluginHostRequest request, TimeProvider time, Loaded? intro, RemoteError? infoError, Connection? connection)
    {
        _launcher = launcher;
        _request = request;
        _time = time;
        _info = intro?.Info;
        _fields = intro?.Fields;
        _infoError = infoError;
        if (connection is null) return;
        _connection = Task.FromResult(connection);
        StartIdleTimer();
    }

    public PluginInfo Info => _infoError is { } error ? throw new RemotePluginException(error) : _info!;

    public IReadOnlyList<SettingField> Fields => _infoError is { } error ? throw new RemotePluginException(error) : _fields!;

    /// <summary>開一支插件執行程式，讀插件的介紹。</summary>
    /// <returns>
    /// 沙箱開不起來的話，<see cref="LoadedPlugin{T}.Error"/> 是 <see cref="PluginSandboxException"/>。
    /// 插件載入不了的話，和在主程式裡用 <see cref="PluginLoader{T}"/> 載入時是同一種例外，訊息一樣。
    /// </returns>
    internal static async Task<LoadedPlugin<INotifierPlugin>> LoadAsync(
        IPluginProcessLauncher launcher, PluginHostRequest request, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(time);

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(request.Folder));
        Connection connection;
        HostMessage intro;
        try
        {
            (connection, intro) = await Connection.OpenAsync(launcher, request, time, ct).ConfigureAwait(false);
        }
        catch (PluginSandboxException ex)
        {
            return new(folderName, null, ex);
        }

        if (intro is Loaded loaded) return new(folderName, new RemotePlugin(launcher, request, time, loaded, null, connection), null);

        // 插件執行程式送完載入失敗或讀不出介紹，就自己結束了
        await connection.DisposeAsync().ConfigureAwait(false);
        return intro is InfoFailed failed
            ? new(folderName, new RemotePlugin(launcher, request, time, null, failed.Error, null), null)
            : new(folderName, null, LoadException(folderName, ((LoadFailed)intro).Error));
    }

    public async Task TestConnectionAsync(FieldValues values, CancellationToken ct)
    {
        var (texts, secrets) = Split(values);
        ThrowIfFailed(await CallAsync(id => new TestRequest(id, texts, secrets), null, ct).ConfigureAwait(false), ct);
    }

    public async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        var (texts, secrets) = Split(values);
        var done = await CallAsync(id => new ChoicesRequest(id, fieldKey, texts, secrets), null, ct).ConfigureAwait(false);
        ThrowIfFailed(done, ct);

        // 插件回傳 null 的話原樣交給主程式，和插件在主程式裡跑時一樣
        return done.Choices!;
    }

    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (texts, secrets) = Split(context.Values);
        ThrowIfFailed(await CallAsync(id => new RunRequest(id, texts, secrets, context.LoadCheckpoint()), context, ct).ConfigureAwait(false), ct);
    }

    public async ValueTask DisposeAsync()
    {
        Task<Connection>? connection;
        lock (_gate)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            StopIdleTimer();
            (connection, _connection) = (_connection, null);
        }

        if (connection is null) return;
        await ((Task)connection).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (connection.IsCompletedSuccessfully) await connection.Result.DisposeAsync().ConfigureAwait(false);
    }

    private static Exception LoadException(string folderName, LoadError error)
    {
        var inner = new RemotePluginException(error.Message, null, error.Details, error.UsesNewerContract);
        var shown = PluginInspection.ShownFolder(folderName);
        return error.Kind switch
        {
            LoadErrorKind.PluginLoad => new PluginLoadException(folderName, error.Reason, error.Detail, error.ThrownByPlugin, inner),
            LoadErrorKind.BadMainName => new InvalidOperationException($"插件資料夾「{shown}」沒有載入：主檔名稱只能是檔名，不能有路徑。", inner),
            _ => new InvalidOperationException($"插件資料夾「{shown}」沒有載入：插件執行程式發生錯誤，詳細內容在 log。", inner),
        };
    }

    private static void ThrowIfFailed(Done done, CancellationToken ct)
    {
        if (done.Error is not { } error) return;
        throw error switch
        {
            { Kind: ErrorKind.Unreachable } => new PluginUnreachableException(error.Message),
            { Kind: ErrorKind.SignIn } => new PluginSignInException(error.Message),
            // 主程式靠這種例外分辨「是要求停下來才結束的」，所以還原成同一種
            { TypeName: "System.OperationCanceledException" or "System.Threading.Tasks.TaskCanceledException" } when ct.IsCancellationRequested =>
                new OperationCanceledException(error.Message, new RemotePluginException(error), ct),
            _ => new RemotePluginException(error),
        };
    }

    // 只送這個插件自己的欄位，密碼也只送這個插件的密碼欄位
    private (Dictionary<string, string> Texts, Dictionary<string, string> Secrets) Split(FieldValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in _fields ?? [])
        {
            if (field?.Key is not { } key) continue;
            texts[key] = values.Text(key);
            if (field.Kind == FieldKind.Secret && values.Secret(key) is { } secret) secrets[key] = secret;
        }

        return (texts, secrets);
    }

    private async Task<Done> CallAsync(Func<long, MainMessage> create, IPluginContext? context, CancellationToken ct)
    {
        Task<Connection> connecting;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_connection is { IsCompleted: true } previous && (!previous.IsCompletedSuccessfully || previous.Result.IsEnded)) _connection = null;

            // 重開由所有呼叫共用，不跟著某一個呼叫取消
            connecting = _connection ??= Task.Run(ReconnectAsync, CancellationToken.None);
            _busy++;
            StopIdleTimer();
        }

        try
        {
            var connection = await connecting.WaitAsync(ct).ConfigureAwait(false);
            return await connection.CallAsync(create, context, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (--_busy == 0 && !_isDisposed) StartIdleTimer();
            }
        }
    }

    private async Task<Connection> ReconnectAsync()
    {
        var (connection, intro) = await Connection.OpenAsync(_launcher, _request, _time, CancellationToken.None).ConfigureAwait(false);
        if (intro is Loaded { Info: var info } && info?.Id == _info?.Id && info?.Version == _info?.Version && _infoError is null) return connection;

        await connection.DisposeAsync().ConfigureAwait(false);
        throw new RemotePluginException("插件執行程式重開之後，載入的插件和原本的不一樣，可能是插件資料夾被換掉了。");
    }

    private void StartIdleTimer() => _idle = _time.CreateTimer(_ => _ = CloseIfIdleAsync(), null, IdleTime, Timeout.InfiniteTimeSpan);

    private void StopIdleTimer()
    {
        _idle?.Dispose();
        _idle = null;
    }

    private async Task CloseIfIdleAsync()
    {
        Task<Connection>? idle;
        lock (_gate)
        {
            // 計時器的回呼可能在新的呼叫開始之後才跑到這裡
            if (_busy > 0 || _isDisposed) return;
            (idle, _connection) = (_connection, null);
            StopIdleTimer();
        }

        if (idle is { IsCompletedSuccessfully: true }) await idle.Result.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>和一支插件執行程式的連線。程式結束或送來看不懂的訊息之後就不能用了，要開新的。</summary>
    private sealed class Connection : IAsyncDisposable
    {
        // 斷線之後等程式結束，拿結束代碼寫進錯誤訊息。程式不結束的話就結束它
        private static readonly TimeSpan ExitPatience = TimeSpan.FromSeconds(5);

        private readonly IPluginProcess _process;
        private readonly MessageChannel _channel;
        private readonly TimeProvider _time;
        private readonly ConcurrentDictionary<long, Pending> _pending = new();
        private readonly object _gate = new();
        private Task _receiving = Task.CompletedTask;
        private Exception? _ended;
        private long _nextId;
        private int _killed;

        private Connection(IPluginProcess process, TimeProvider time)
        {
            _process = process;
            _time = time;
            _channel = new MessageChannel(process.Stream, Protocol.MaxMessageBytes);
        }

        public bool IsEnded
        {
            get
            {
                lock (_gate) return _ended is not null;
            }
        }

        /// <summary>開插件執行程式，等它送出介紹。介紹一定是 <see cref="Loaded"/>、<see cref="LoadFailed"/> 或 <see cref="InfoFailed"/>。</summary>
        /// <exception cref="PluginSandboxException">開不起來，或 10 秒內沒有送出介紹。</exception>
        public static async Task<(Connection Connection, HostMessage Intro)> OpenAsync(
            IPluginProcessLauncher launcher, PluginHostRequest request, TimeProvider time, CancellationToken ct)
        {
            var process = await launcher.StartAsync(request, ct).ConfigureAwait(false);
            var connection = new Connection(process, time);
            HostMessage intro;
            try
            {
                intro = await connection.ReadIntroAsync(ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            connection._receiving = Task.Run(connection.ReceiveAllAsync, CancellationToken.None);
            return (connection, intro);
        }

        public async Task<Done> CallAsync(Func<long, MainMessage> create, IPluginContext? context, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var bytes = Protocol.Write(create(id));
            var pending = new Pending(context);
            lock (_gate)
            {
                if (_ended is { } ended) throw ended;
                _pending[id] = pending;
            }

            try
            {
                await _channel.SendAsync(bytes, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 斷線了。結束程式之後，收訊息那邊會讓這個呼叫失敗
                Kill();
            }
            catch (Exception)
            {
                _pending.TryRemove(id, out _);
                throw;
            }

            using var stopForwarding = new CancellationTokenSource();
            var forwarding = context is null ? Task.CompletedTask : ForwardReadChangesAsync(id, context.ReadChanges, stopForwarding.Token);
            try
            {
                return await pending.Answer.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return await CancelAsync(id, pending, ct).ConfigureAwait(false);
            }
            finally
            {
                await stopForwarding.CancelAsync().ConfigureAwait(false);
                await forwarding.ConfigureAwait(false);
            }
        }

        // 執行期間把使用者標的已讀、未讀轉給插件執行程式，一次送通道裡現有的全部
        private async Task ForwardReadChangesAsync(long runId, ChannelReader<ReadChange> reader, CancellationToken ct)
        {
            try
            {
                while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    var changes = new List<ReadChange>();
                    while (reader.TryRead(out var change)) changes.Add(change);
                    await _channel.SendAsync(Protocol.Write(new ReadChangesRequest(runId, changes)), CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 這一次執行結束了
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 斷線了，收訊息那邊會讓這一次執行失敗
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_process.Exited.IsCompleted) Kill();
            await _process.Exited.ConfigureAwait(false);
            await _channel.DisposeAsync().ConfigureAwait(false);
            await _receiving.ConfigureAwait(false);
            await _process.DisposeAsync().ConfigureAwait(false);
        }

        // 請插件執行程式取消，等它回「完成」。等 10 秒還沒回就結束它
        private async Task<Done> CancelAsync(long id, Pending pending, CancellationToken ct)
        {
            using var stopWaiting = new CancellationTokenSource();
            var giveUp = Task.Delay(CancelPatience, _time, stopWaiting.Token);
            try
            {
                await _channel.SendAsync(Protocol.Write(new CancelRequest(id)), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                Kill();
            }

            if (await Task.WhenAny(pending.Answer.Task, giveUp).ConfigureAwait(false) == giveUp)
            {
                _pending.TryRemove(id, out _);
                Kill();
                throw new OperationCanceledException(ct);
            }

            await stopWaiting.CancelAsync().ConfigureAwait(false);
            try
            {
                return await pending.Answer.Task.ConfigureAwait(false);
            }
            catch (RemotePluginException ex)
            {
                // 已經要求停下來了，插件執行程式剛好結束，主程式要看到的是停止
                throw new OperationCanceledException(ex.Message, ex, ct);
            }
        }

        private async Task<HostMessage> ReadIntroAsync(CancellationToken ct)
        {
            using var timeout = new CancellationTokenSource(IntroPatience, _time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            Exception problem;
            try
            {
                if (await _channel.ReceiveAsync(both.Token).ConfigureAwait(false) is not { } bytes)
                {
                    problem = new IOException("插件執行程式還沒送出介紹就斷線了。");
                }
                else
                {
                    var message = Protocol.ReadHost(bytes);
                    if (message is Loaded or LoadFailed or InfoFailed) return message;
                    problem = new InvalidDataException($"插件執行程式的第一則訊息不是介紹，是 {message.GetType().Name}。");
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                problem = new TimeoutException($"插件執行程式開起來之後 {IntroPatience.TotalSeconds:0} 秒沒有送出介紹。");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                problem = ex;
            }

            Kill();
            var code = await _process.Exited.ConfigureAwait(false);
            throw new PluginSandboxException(SandboxProblem.HostFailed, new RemotePluginException($"{problem.Message}結束代碼 {code}。", problem));
        }

        private async Task ReceiveAllAsync()
        {
            try
            {
                while (await _channel.ReceiveAsync(CancellationToken.None).ConfigureAwait(false) is { } bytes)
                {
                    Handle(Protocol.ReadHost(bytes));
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 斷線，和程式關掉連線一樣處理
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                Kill();
                End(new RemotePluginException("插件執行程式送來看不懂的訊息，已經結束它。", ex));
                return;
            }
            catch (Exception ex)
            {
                // 主程式的 context 不會丟例外。真的丟了的話不知道插件執行程式那邊變成怎樣，結束它重來
                Kill();
                End(new RemotePluginException("主程式處理插件的回報時發生錯誤，已經結束插件執行程式。", ex));
                return;
            }

            int code;
            try
            {
                code = await _process.Exited.WaitAsync(ExitPatience, _time).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Kill();
                code = await _process.Exited.ConfigureAwait(false);
            }

            End(new RemotePluginException($"插件執行程式結束了，結束代碼 {code}。"));
        }

        private void Handle(HostMessage message)
        {
            switch (message)
            {
                case Done done:
                    if (!_pending.TryRemove(done.RequestId, out var asked))
                        throw new InvalidDataException($"插件執行程式回答了不認得的要求 {done.RequestId}。");
                    asked.Answer.TrySetResult(done);
                    break;
                case Loaded or LoadFailed or InfoFailed:
                    throw new InvalidDataException("插件執行程式又送了一次介紹。");
                default:
                    // 執行已經結束的回報不轉，才不會套到下一次執行
                    if (_pending.TryGetValue(RunIdOf(message), out var run) && run.Context is { } context) Forward(context, message);
                    break;
            }
        }

        private static long RunIdOf(HostMessage report) => report switch
        {
            CheckpointSaved m => m.RunId,
            Connected m => m.RunId,
            Published m => m.RunId,
            MarkedRead m => m.RunId,
            MarkedDeleted m => m.RunId,
            CaughtUp m => m.RunId,
            Logged m => m.RunId,
            _ => throw new InvalidDataException($"不認得的訊息：{report.GetType().Name}。"),
        };

        // 插件給的 null 原樣交給主程式，主程式原本的檢查會處理
        private static void Forward(IPluginContext context, HostMessage report)
        {
            switch (report)
            {
                case CheckpointSaved m:
                    context.SaveCheckpoint(m.Value!);
                    break;
                case Connected:
                    context.ReportConnected();
                    break;
                case Published m:
                    context.Publish(m.Item!);
                    break;
                case MarkedRead m:
                    context.MarkRead(m.ItemId!);
                    break;
                case MarkedDeleted m:
                    context.MarkDeleted(m.ItemId!);
                    break;
                case CaughtUp:
                    context.CatchUpFinished();
                    break;
                case Logged m:
                    context.Log(m.Message!);
                    break;
            }
        }

        private void Kill()
        {
            if (Interlocked.Exchange(ref _killed, 1) == 0) _process.Kill();
        }

        private void End(Exception error)
        {
            lock (_gate)
            {
                if (_ended is not null) return;
                _ended = error;
            }

            foreach (var id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out var pending)) pending.Answer.TrySetException(error);
            }
        }
    }

    private sealed class Pending(IPluginContext? context)
    {
        public IPluginContext? Context { get; } = context;

        // 收訊息的迴圈不能跑到等回答的人的程式裡
        public TaskCompletionSource<Done> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
