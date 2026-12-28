using Avalonia.Threading;

namespace DeskNotifier.App.Tests;

public class QueuedUpdateTests
{
    [Fact]
    public Task SeveralRequests_UpdateOnce() => HeadlessApp.RunAsync(() =>
    {
        var count = 0;
        var update = new QueuedUpdate(() => count++);

        update.Request();
        update.Request();
        update.Request();

        // 呼叫的人可能在別的執行緒上，不能當場更新
        Assert.Equal(0, count);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, count);
        return Task.CompletedTask;
    });

    // 更新到一半，前面讀過的又變了。這時候的要求省掉的話，畫面會停在舊的
    [Fact]
    public Task RequestDuringTheUpdate_UpdatesAgain() => HeadlessApp.RunAsync(() =>
    {
        var count = 0;
        QueuedUpdate? update = null;
        update = new QueuedUpdate(() =>
        {
            if (++count == 1) update!.Request();
        });

        update.Request();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FailedUpdate_DoesNotStopTheNextOne() => HeadlessApp.RunAsync(() =>
    {
        var count = 0;
        var update = new QueuedUpdate(() =>
        {
            if (++count == 1) throw new InvalidOperationException("broken update");
        });

        update.Request();
        Assert.Throws<InvalidOperationException>(() => Dispatcher.UIThread.RunJobs());
        update.Request();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, count);
        return Task.CompletedTask;
    });
}
