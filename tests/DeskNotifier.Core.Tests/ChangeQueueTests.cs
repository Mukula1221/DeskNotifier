using System.Threading.Channels;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public sealed class ChangeQueueTests
{
    [Fact]
    public void BeforeAttach_KeepsThem_ThenGivesThemAll()
    {
        var queue = new ChangeQueue<ReadChange>(c => c.ItemId);
        queue.Add([new("a", true), new("b", true)]);
        queue.Add([new("a", false)]);
        var target = Channel.CreateUnbounded<ReadChange>();

        queue.Attach(target.Writer);
        queue.Add([new("c", true)]);

        Assert.Equal([new("b", true), new("a", false), new("c", true)], Drain(target));
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public void AfterDetach_KeepsThemAgain()
    {
        var queue = new ChangeQueue<ReadChange>(c => c.ItemId);
        var first = Channel.CreateUnbounded<ReadChange>();
        var second = Channel.CreateUnbounded<ReadChange>();
        queue.Attach(first.Writer);
        queue.Attach(second.Writer);

        // 舊的那一次結束得比較晚，不能把新的拿掉
        queue.Detach(first.Writer);
        queue.Add([new("a", true)]);
        queue.Detach(second.Writer);
        queue.Add([new("b", true)]);

        Assert.Equal([new("a", true)], Drain(second));
        Assert.Equal([new("b", true)], queue.Pending);
    }

    [Fact]
    public void KeepsAtMost1000_DropsTheOldest()
    {
        var queue = new ChangeQueue<ReadChange>(c => c.ItemId);

        queue.Add([.. Enumerable.Range(1, 1001).Select(n => new ReadChange($"{n}", true))]);

        Assert.Equal(1000, queue.Pending.Count);
        Assert.Equal("2", queue.Pending[0].ItemId);
    }

    private static List<ReadChange> Drain(Channel<ReadChange> channel)
    {
        var changes = new List<ReadChange>();
        while (channel.Reader.TryRead(out var change)) changes.Add(change);
        return changes;
    }
}
