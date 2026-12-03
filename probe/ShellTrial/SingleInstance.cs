namespace DeskNotifier.Trial;

// 重複執行時，通知已經在執行的那一個，而不是再開一個
public sealed class SingleInstance : IDisposable
{
    private readonly EventWaitHandle? _startedAgain;
    private readonly RegisteredWaitHandle? _registration;

    private SingleInstance(EventWaitHandle? startedAgain, Action onStartedAgain)
    {
        _startedAgain = startedAgain;
        _registration = startedAgain is null
            ? null
            : ThreadPool.RegisterWaitForSingleObject(startedAgain, (_, _) => onStartedAgain(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public static SingleInstance? TryStart(string name, Action onStartedAgain)
    {
        // macOS 的 .app 由系統保證只開一個，而且不支援有名稱的 EventWaitHandle
        if (!OperatingSystem.IsWindows())
        {
            return new SingleInstance(null, onStartedAgain);
        }

        var startedAgain = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var isFirst);
        if (isFirst)
        {
            return new SingleInstance(startedAgain, onStartedAgain);
        }

        startedAgain.Set();
        startedAgain.Dispose();
        return null;
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _startedAgain?.Dispose();
    }
}
