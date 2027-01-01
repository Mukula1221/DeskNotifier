using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using DeskKit.Core.Messaging;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins.Remote;

internal sealed partial class RemotePlugin
{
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

        /// <param name="receive">「完成」之前送來的圖片或檔案的一段，照順序交給它。</param>
        public async Task<Done> CallAsync(Func<long, MainMessage> create, IPluginContext? context, Action<HostMessage>? receive, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var bytes = Protocol.Write(create(id));
            var pending = new Pending(context, receive);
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
            var forwarding = context is null
                ? Task.CompletedTask
                : Task.WhenAll(
                    ForwardAsync(context.ReadChanges, changes => new ReadChangesRequest(id, changes), stopForwarding.Token),
                    ForwardAsync(context.TrashChanges, changes => new TrashChangesRequest(id, changes), stopForwarding.Token),
                    ForwardAsync(context.RefreshRequests, _ => new RefreshNowRequest(id), stopForwarding.Token),
                    context is PluginContext { Secrets: { } secrets }
                        ? ForwardAsync(secrets.Replaced, renewed => new SecretsRequest(id, renewed[^1]), stopForwarding.Token)
                        : Task.CompletedTask);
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

        // 執行期間把使用者標的已讀、移到回收桶的、「重新整理」，以及換新的密碼轉給插件執行程式，一次送通道裡現有的全部
        private async Task ForwardAsync<T>(ChannelReader<T> reader, Func<IReadOnlyList<T>, MainMessage> toMessage, CancellationToken ct)
        {
            try
            {
                while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    var changes = new List<T>();
                    while (reader.TryRead(out var change)) changes.Add(change);
                    await _channel.SendAsync(Protocol.Write(toMessage(changes)), CancellationToken.None).ConfigureAwait(false);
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
                case ImageLoaded m:
                    Receive(m.RequestId, m);
                    break;
                case FileChunk m:
                    Receive(m.RequestId, m);
                    break;
                case Loaded or LoadFailed or InfoFailed:
                    throw new InvalidDataException("插件執行程式又送了一次介紹。");
                default:
                    // 執行已經結束的回報不轉，才不會套到下一次執行
                    if (_pending.TryGetValue(RunIdOf(message), out var run) && run.Context is { } context) Forward(context, message);
                    break;
            }
        }

        // 已經放棄的要求，後來才到的不理
        private void Receive(long requestId, HostMessage part)
        {
            if (_pending.TryGetValue(requestId, out var pending)) pending.Receive?.Invoke(part);
        }

        private static long RunIdOf(HostMessage report) => report switch
        {
            CheckpointSaved m => m.RunId,
            Connected m => m.RunId,
            Published m => m.RunId,
            MarkedRead m => m.RunId,
            MarkedDeleted m => m.RunId,
            CaughtUp m => m.RunId,
            Refreshed m => m.RunId,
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
                case Refreshed:
                    context.RefreshFinished();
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

    private sealed class Pending(IPluginContext? context, Action<HostMessage>? receive)
    {
        public IPluginContext? Context { get; } = context;

        public Action<HostMessage>? Receive { get; } = receive;

        // 收訊息的迴圈不能跑到等回答的人的程式裡
        public TaskCompletionSource<Done> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
