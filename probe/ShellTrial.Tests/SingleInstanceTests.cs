namespace DeskNotifier.Trial.Tests;

public class SingleInstanceTests
{
    [Fact]
    public async Task StartingAgain_TellsTheRunningOne_InsteadOfOpeningAnother()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 的 .app 由系統保證只開一個");
        var name = Guid.NewGuid().ToString("N");
        var startedAgain = new TaskCompletionSource();

        using var first = SingleInstance.TryStart(name, startedAgain.SetResult);
        using var second = SingleInstance.TryStart(name, () => { });

        Assert.NotNull(first);
        Assert.Null(second);
        await startedAgain.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }
}
