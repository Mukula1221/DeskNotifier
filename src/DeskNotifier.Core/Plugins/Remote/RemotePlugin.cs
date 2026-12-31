using System.Runtime.ExceptionServices;
using DeskKit.Core.Plugins;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins.Remote;

/// <summary>
/// 主程式這邊的插件：每個呼叫都轉給插件執行程式，再把結果還原成插件原本會丟的例外。
/// 沒有開著的插件執行程式就重開一支，沒有進行中的呼叫超過 30 秒就關掉。
/// </summary>
internal sealed partial class RemotePlugin : INotifierPlugin, IImageLoader, IAsyncDisposable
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

    public async Task<LoadedImage?> LoadImageAsync(string reference, FieldValues values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var (texts, secrets) = Split(values);
        ImageLoaded? image = null;
        var done = await CallAsync(id => new ImageRequest(id, reference, texts, secrets), null, ct, part => image = part as ImageLoaded).ConfigureAwait(false);
        ThrowIfFailed(done, ct);
        return done.IsMissing || image is null ? null : new LoadedImage(image.Image, image.Extension is "png" or "jpg" or "gif" or "webp" ? image.Extension : "");
    }

    public async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(destination);
        var (texts, secrets) = Split(values);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ExceptionDispatchInfo? problem = null;
        Done done;
        try
        {
            done = await CallAsync(id => new FileRequest(id, reference, texts, secrets), null, stop.Token, Write).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (problem is not null)
        {
            problem.Throw();
            throw;
        }

        problem?.Throw();
        ThrowIfFailed(done, ct);
        return !done.IsMissing;

        // 寫不進去（例如磁碟滿了）是這邊的問題，不能讓整條連線停掉。請插件停下來，再告訴呼叫的人
        void Write(HostMessage part)
        {
            if (problem is not null || part is not FileChunk chunk) return;
            try
            {
                destination.Write(chunk.Bytes);
            }
            catch (Exception ex)
            {
                problem = ExceptionDispatchInfo.Capture(ex);
                stop.Cancel();
            }
        }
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

    private async Task<Done> CallAsync(Func<long, MainMessage> create, IPluginContext? context, CancellationToken ct, Action<HostMessage>? receive = null)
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
            return await connection.CallAsync(create, context, receive, ct).ConfigureAwait(false);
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
}
