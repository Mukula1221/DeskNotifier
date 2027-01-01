using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using DeskKit.Core.Messaging;
using DeskKit.Core.Plugins;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginHost;

/// <summary>插件執行程式的結束代碼。主程式看這個寫 log。</summary>
public static class HostExitCodes
{
    /// <summary>主程式關掉了連線。</summary>
    public const int Normal = 0;

    /// <summary>參數不對。</summary>
    public const int BadArguments = 2;

    /// <summary>插件載入不了，或讀不出介紹。原因已經送給主程式。</summary>
    public const int PluginNotLoaded = 3;

    /// <summary>主程式送來看不懂的訊息。</summary>
    public const int ProtocolError = 4;

    /// <summary>連不上主程式的 named pipe。</summary>
    public const int CannotConnect = 5;
}

/// <summary>插件執行程式的主體：載入一個插件，照主程式送來的要求呼叫它，把結果和插件的回報送回去。</summary>
public static class HostSession
{
    // 主程式關掉連線後，給插件結束的時間。主程式那邊也是等 10 秒就結束這支程式
    private static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(10);

    /// <summary>跑到主程式關掉連線、送來看不懂的訊息，或插件載入不了為止。</summary>
    /// <param name="stream">連到主程式的資料流。結束時關掉。</param>
    /// <param name="pluginFolder">插件資料夾的完整路徑。</param>
    /// <param name="mainName">主檔名稱，不含 <c>.dll</c>。</param>
    /// <param name="ct">取消的話，當成主程式關掉連線。</param>
    /// <returns><see cref="HostExitCodes"/> 的其中一個。</returns>
    public static async Task<int> RunAsync(Stream stream, string pluginFolder, string mainName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);

        await using var channel = new MessageChannel(stream, Protocol.MaxMessageBytes);
        var outbox = Channel.CreateUnbounded<HostMessage>(new UnboundedChannelOptions { SingleReader = true });
        using var files = new FileSending(outbox.Writer);
        var sender = SendAllAsync(channel, outbox.Reader, files);

        var (plugin, intro) = Load(pluginFolder, mainName);
        outbox.Writer.TryWrite(intro);
        if (plugin is null)
        {
            outbox.Writer.TryComplete();
            await FinishSendingAsync(sender).ConfigureAwait(false);
            return HostExitCodes.PluginNotLoaded;
        }

        var requests = new ConcurrentDictionary<long, CancellationTokenSource>();
        var runs = new ConcurrentDictionary<long, HostContext>();
        var calls = new ConcurrentBag<Task>();
        var result = await ReceiveAllAsync(channel, plugin, outbox.Writer, files, requests, runs, calls, ct).ConfigureAwait(false);

        foreach (var request in requests.Values) request.Cancel();
        try
        {
            await Task.WhenAll(calls).WaitAsync(StopPatience, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 插件不理會取消。這支程式接著就結束，插件的執行緒跟著結束
        }

        outbox.Writer.TryComplete();
        return await FinishSendingAsync(sender).ConfigureAwait(false) ? result : HostExitCodes.ProtocolError;
    }

    private static async Task<int> ReceiveAllAsync(
        MessageChannel channel, INotifierPlugin plugin, ChannelWriter<HostMessage> outbox, FileSending files,
        ConcurrentDictionary<long, CancellationTokenSource> requests, ConcurrentDictionary<long, HostContext> runs, ConcurrentBag<Task> calls,
        CancellationToken ct)
    {
        while (true)
        {
            MainMessage message;
            try
            {
                if (await channel.ReceiveAsync(ct).ConfigureAwait(false) is not { } bytes) return HostExitCodes.Normal;
                message = Protocol.ReadMain(bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                return HostExitCodes.ProtocolError;
            }
            // 主程式當掉或被結束時，pipe 是斷掉，不是正常關閉
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                return HostExitCodes.Normal;
            }

            if (message is CancelRequest cancel)
            {
                if (requests.TryGetValue(cancel.Id, out var running)) running.Cancel();
                continue;
            }

            if (message is ReadChangesRequest read)
            {
                if (runs.TryGetValue(read.RunId, out var run)) run.Deliver(read.Changes);
                continue;
            }

            if (message is TrashChangesRequest trash)
            {
                if (runs.TryGetValue(trash.RunId, out var run)) run.Deliver(trash.Changes);
                continue;
            }

            if (message is SecretsRequest renewed)
            {
                if (runs.TryGetValue(renewed.RunId, out var run)) run.Replace(renewed.Secrets);
                continue;
            }

            if (message is RefreshNowRequest refresh)
            {
                if (runs.TryGetValue(refresh.RunId, out var run)) run.Refresh();
                continue;
            }

            var (id, call) = Describe(message, plugin, outbox, files, runs);
            var source = new CancellationTokenSource();
            if (!requests.TryAdd(id, source))
            {
                source.Dispose();
                return HostExitCodes.ProtocolError;
            }

            calls.Add(Task.Run(() => AnswerAsync(id, call, source, requests, outbox), CancellationToken.None));
        }
    }

    // 回傳要求的編號，和真正呼叫插件的動作。動作結束時的「完成」也由它決定，丟例外的除外
    private static (long Id, Func<CancellationToken, Task<Done>> Call) Describe(
        MainMessage message, INotifierPlugin plugin, ChannelWriter<HostMessage> outbox, FileSending files, ConcurrentDictionary<long, HostContext> runs) => message switch
    {
        TestRequest test => (test.Id, async token =>
        {
            await plugin.TestConnectionAsync(Values(test.Values, test.Secrets), token).ConfigureAwait(false);
            return new Done(test.Id, null, null);
        }),
        ChoicesRequest choices => (choices.Id, async token => new Done(
            choices.Id, await plugin.LoadChoicesAsync(choices.FieldKey, Values(choices.Values, choices.Secrets), token).ConfigureAwait(false), null)),
        ImageRequest image => (image.Id, async token => new Done(image.Id, null, null)
        {
            IsMissing = !await files.SendImageAsync(image.Id, to => plugin.LoadFileAsync(image.Reference, Values(image.Values, image.Secrets), to, token), token).ConfigureAwait(false),
        }),
        FileRequest file => (file.Id, async token => new Done(file.Id, null, null)
        {
            IsMissing = !await files.SendFileAsync(file.Id, to => plugin.LoadFileAsync(file.Reference, Values(file.Values, file.Secrets), to, token), token).ConfigureAwait(false),
        }),
        RunRequest run => (run.Id, async token =>
        {
            var context = new HostContext(run.Id, run.Values, new LatestSecrets(run.Secrets), run.Checkpoint, outbox);
            runs[run.Id] = context;
            try
            {
                await plugin.RunAsync(context, token).ConfigureAwait(false);
            }
            finally
            {
                runs.TryRemove(run.Id, out _);
                context.Close();
            }

            return new Done(run.Id, null, null);
        }),
        _ => throw new JsonException($"不認得的要求：{message.GetType().Name}"),
    };

    private static async Task AnswerAsync(
        long id, Func<CancellationToken, Task<Done>> call, CancellationTokenSource source,
        ConcurrentDictionary<long, CancellationTokenSource> requests, ChannelWriter<HostMessage> outbox)
    {
        HostMessage done;
        try
        {
            done = await call(source.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            done = new Done(id, null, RemoteError.From(ex));
        }
        finally
        {
            // 不 Dispose：收訊息的迴圈可能剛拿到它要取消。沒有計時器的 CancellationTokenSource 不用 Dispose
            requests.TryRemove(id, out _);
        }

        outbox.TryWrite(done);
    }

    private static FieldValues Values(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets) =>
        new(values, key => secrets.GetValueOrDefault(key));

    private static (INotifierPlugin? Plugin, HostMessage Intro) Load(string folder, string mainName)
    {
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        LoadedPlugin<INotifierPlugin> loaded;
        try
        {
            loaded = new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly).Load(folder, mainName);
        }
        catch (ArgumentException ex)
        {
            return (null, new LoadFailed(Error(LoadErrorKind.BadMainName, folderName, ex)));
        }
        catch (Exception ex)
        {
            return (null, new LoadFailed(Error(LoadErrorKind.Other, folderName, ex)));
        }

        if (loaded.Plugin is not { } plugin)
        {
            return (null, new LoadFailed(loaded.Error is PluginLoadException failed
                ? Error(LoadErrorKind.PluginLoad, failed.FolderName, failed, failed.Reason, failed.Detail, failed.ThrownByPlugin)
                : Error(LoadErrorKind.Other, folderName, loaded.Error!)));
        }

        try
        {
            var intro = new Loaded(plugin.Info, [.. plugin.Fields]);
            Serialize(intro);
            return (plugin, intro);
        }
        catch (Exception ex)
        {
            return (null, new InfoFailed(RemoteError.From(ex)));
        }
    }

    // 例外的訊息用 RemoteError.From 讀，插件的例外讀訊息時又丟例外也不會停下來
    private static LoadError Error(
        LoadErrorKind kind, string folderName, Exception error, string? reason = null, string? detail = null, bool thrownByPlugin = false)
    {
        var remote = RemoteError.From(error);
        return new LoadError(kind, folderName, reason ?? remote.Message, detail, thrownByPlugin, remote.Message, remote.Details, remote.UsesNewerContract);
    }

    // 回傳 false 代表有訊息送不出去，又不是因為主程式關掉了連線
    private static async Task<bool> SendAllAsync(MessageChannel channel, ChannelReader<HostMessage> outbox, FileSending files)
    {
        try
        {
            await foreach (var message in outbox.ReadAllAsync().ConfigureAwait(false))
            {
                await channel.SendAsync(SerializeOrReplace(message), CancellationToken.None).ConfigureAwait(false);
                if (message is FileChunk) files.ChunkSent();
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return true;
        }
        catch (Exception)
        {
            // 關掉資料流，等主程式訊息的迴圈才會結束
            await channel.DisposeAsync().ConfigureAwait(false);
            return false;
        }
    }

    private static async Task<bool> FinishSendingAsync(Task<bool> sender)
    {
        try
        {
            return await sender.WaitAsync(StopPatience, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 主程式不讀了。這支程式接著結束，資料流跟著關掉
            return true;
        }
    }

    private static byte[] SerializeOrReplace(HostMessage message)
    {
        try
        {
            return Serialize(message);
        }
        catch (Exception ex)
        {
            return Serialize(Replacement(message, ex));
        }
    }

    // 送之前先讀回來一次。有些網址 .NET 寫得出來卻讀不回來，主程式讀不懂的話會把整條連線當成壞掉
    private static byte[] Serialize(HostMessage message)
    {
        var bytes = Protocol.Write(message);
        if (bytes.Length > Protocol.MaxMessageBytes)
            throw new InvalidDataException($"訊息有 {bytes.Length} 個 byte，超過上限 {Protocol.MaxMessageBytes}。");
        Protocol.ReadHost(bytes);
        return bytes;
    }

    // 插件給的內容送不出去時，改送一則小的，讓主程式知道略過了什麼
    private static HostMessage Replacement(HostMessage message, Exception error) => message switch
    {
        Published published => new Logged(published.RunId, $"略過一則通知：插件執行程式沒辦法傳送（{error.GetType().Name}）。"),
        Done done => new Done(done.RequestId, null, new RemoteError(
            ErrorKind.Other, "插件的回覆沒辦法傳回主程式。", error.GetType().FullName ?? error.GetType().Name, error.ToString(), false)),
        CheckpointSaved saved => new Logged(saved.RunId, $"略過一次 checkpoint：插件執行程式沒辦法傳送（{error.GetType().Name}）。"),
        MarkedRead read => new Logged(read.RunId, $"略過 MarkRead：插件執行程式沒辦法傳送（{error.GetType().Name}）。"),
        MarkedDeleted deleted => new Logged(deleted.RunId, $"略過 MarkDeleted：插件執行程式沒辦法傳送（{error.GetType().Name}）。"),
        Logged logged => new Logged(logged.RunId, $"略過一則 log：插件執行程式沒辦法傳送（{error.GetType().Name}）。"),
        _ => throw new InvalidOperationException($"插件執行程式沒辦法傳送 {message.GetType().Name}。", error),
    };
}
