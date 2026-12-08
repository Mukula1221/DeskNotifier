using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Tests;

public sealed class PluginChangeLockTests
{
    [Fact]
    public async Task SecondEnter_WaitsUntilTheFirstIsReleased()
    {
        var gate = new PluginChangeLock();
        var first = await gate.EnterAsync(TestContext.Current.CancellationToken);

        var second = gate.EnterAsync(TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);

        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public async Task ReleasingTwice_LetsOnlyOneIn()
    {
        var gate = new PluginChangeLock();
        var first = await gate.EnterAsync(TestContext.Current.CancellationToken);
        first.Dispose();
        first.Dispose();

        using var a = await gate.EnterAsync(TestContext.Current.CancellationToken);
        var b = gate.EnterAsync(TestContext.Current.CancellationToken);

        Assert.False(b.IsCompleted);
    }
}
