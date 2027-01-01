using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class RecordingContextTests
{
    private static readonly FieldValues Values = new(new Dictionary<string, string>(), _ => null);

    [Fact]
    public void MarkDeleted_IsRecorded()
    {
        var context = new RecordingContext(Values);

        context.MarkDeleted("mail-1");

        Assert.Equal(["MarkDeleted mail-1"], context.Calls);
    }

    [Fact]
    public void MarkDeleted_Null_Throws()
    {
        var context = new RecordingContext(Values);

        Assert.Throws<ArgumentNullException>(() => context.MarkDeleted(null!));
    }

    // 舊的測試替身只實作 0.1.0 就有的成員，MarkDeleted 要退回 MarkRead
    [Fact]
    public void OldContext_MarkDeleted_FallsBackToMarkRead()
    {
        var old = new OldContext();

        ((IPluginContext)old).MarkDeleted("1");

        Assert.Equal(["1"], old.Read);
    }

    // 舊的測試替身沒有 ReadChanges 和 TrashChanges，讀到的是已經結束的空通道
    [Fact]
    public void OldContext_Changes_AreEnded()
    {
        var changes = ((IPluginContext)new OldContext()).ReadChanges;

        Assert.False(changes.TryRead(out _));
        Assert.True(changes.Completion.IsCompleted);
        Assert.True(((IPluginContext)new OldContext()).TrashChanges.Completion.IsCompleted);
        Assert.True(((IPluginContext)new OldContext()).RefreshRequests.Completion.IsCompleted);
        ((IPluginContext)new OldContext()).RefreshFinished();
    }

    [Fact]
    public async Task AddReadChange_ShowsUpInReadChanges()
    {
        var context = new RecordingContext(Values);

        context.AddReadChange(new ReadChange("a", true));

        Assert.Equal(new ReadChange("a", true), await context.ReadChanges.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddTrashChange_ShowsUpInTrashChanges()
    {
        var context = new RecordingContext(Values);

        context.AddTrashChange(new TrashChange("a", true));

        Assert.Equal(new TrashChange("a", true), await context.TrashChanges.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddRefreshRequest_ShowsUpInRefreshRequests()
    {
        var context = new RecordingContext(Values);

        context.AddRefreshRequest();
        await context.RefreshRequests.ReadAsync(TestContext.Current.CancellationToken);
        context.RefreshFinished();

        Assert.Equal(["RefreshFinished"], context.Calls);
    }

    private sealed class OldContext : IPluginContext
    {
        public List<string> Read { get; } = [];

        public FieldValues Values => RecordingContextTests.Values;

        public string? LoadCheckpoint() => null;

        public void SaveCheckpoint(string value)
        {
        }

        public void ReportConnected()
        {
        }

        public void Publish(NotificationItem item)
        {
        }

        public void MarkRead(string itemId) => Read.Add(itemId);

        public void CatchUpFinished()
        {
        }

        public void Log(string message)
        {
        }
    }
}
