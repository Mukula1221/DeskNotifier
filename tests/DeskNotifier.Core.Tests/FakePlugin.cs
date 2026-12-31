using System.Threading.Channels;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

/// <summary>假的插件。每次執行都交給測試決定做什麼、什麼時候結束、怎麼結束。</summary>
internal sealed class FakePlugin : INotifierPlugin
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Channel<FakeRun> _started = Channel.CreateUnbounded<FakeRun>();
    private int _runs;
    private int _active;
    private int _mostAtOnce;

    public PluginInfo Info { get; init; } = new("fake", "假插件", "測試用", new Version(1, 0), new Version(1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");

    public IReadOnlyList<SettingField> Fields { get; init; } = [];

    /// <summary>「測試連線」時做的事。</summary>
    public Func<FieldValues, CancellationToken, Task> Test { get; set; } = (_, _) => Task.CompletedTask;

    /// <summary>「載入清單」時做的事。</summary>
    public Func<string, FieldValues, CancellationToken, Task<IReadOnlyList<FieldChoice>>> Choices { get; set; } =
        (_, _, _) => Task.FromResult<IReadOnlyList<FieldChoice>>([]);

    /// <summary>下載檔案時做的事：代號、設定、寫到哪裡。</summary>
    public Func<string, FieldValues, Stream, CancellationToken, Task<bool>> File { get; set; } = (_, _, _, _) => Task.FromResult(false);

    /// <summary>true 的話，之後的執行都不理會取消，要等到被放棄。</summary>
    public bool IgnoresCancellation { get; set; }

    /// <summary>開始執行時馬上丟這個例外。null 就等測試決定。</summary>
    public Func<int, Exception?> FailsAtOnce { get; set; } = _ => null;

    /// <summary>總共執行過幾次。</summary>
    public int Runs => Volatile.Read(ref _runs);

    /// <summary>最多同時有幾次在執行。</summary>
    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => Test(values, ct);

    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        Choices(fieldKey, values, ct);

    public Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct) => File(reference, values, destination, ct);

    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        var number = Interlocked.Increment(ref _runs);
        InterlockedMax(ref _mostAtOnce, Interlocked.Increment(ref _active));
        try
        {
            var run = new FakeRun(number, context, ct, IgnoresCancellation);
            _started.Writer.TryWrite(run);
            if (FailsAtOnce(number) is { } error) throw error;
            await run.Ended;
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }

    /// <summary>等下一次執行開始。</summary>
    public async Task<FakeRun> NextRunAsync() =>
        await _started.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience, TestContext.Current.CancellationToken);

    /// <summary>
    /// 確認沒有新的執行。沒有事件可以等，只能等一小段真的時間；程式寫錯時，通常在這段時間內就會開始執行。
    /// </summary>
    public async Task ExpectNoNewRunAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        Assert.False(_started.Reader.TryRead(out var run), $"不該有第 {run?.Number} 次執行。");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}

/// <summary>假插件的一次執行。</summary>
internal sealed class FakeRun
{
    // 在 thread pool 上結束，Supervisor 的處理才不會跑在測試的執行緒上
    private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeRun(int number, IPluginContext context, CancellationToken token, bool ignoresCancellation)
    {
        Number = number;
        Context = context;
        Token = token;
        if (!ignoresCancellation) token.Register(() => _end.TrySetCanceled(token));
    }

    /// <summary>第幾次執行，從 1 開始。</summary>
    public int Number { get; }

    public IPluginContext Context { get; }

    public CancellationToken Token { get; }

    public Task Ended => _end.Task;

    public void Fail(Exception error) => _end.TrySetException(error);
}
