using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

public sealed class MissingPluginsTests : IDisposable
{
    private readonly UpdatesHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private bool IsStaged(string id) => _harness.Installer!.Pending.Any(p => p.Id == id);

    private MissingPlugins Create(PluginUpdates updates) => new(updates, _harness.Installer!, _harness.ChangeLock);

    private async Task<(PluginUpdates Updates, MissingPlugins Missing)> CheckedAsync()
    {
        var updates = await _harness.CreateCheckedAsync();
        return (updates, Create(updates));
    }

    [Fact]
    public async Task Find_TellsOfficialPluginsFromOthers()
    {
        _harness.Install("broken", "0.1.0");
        _harness.Publish(5, _harness.Plugin(5, "jira", "1.0.0"), _harness.Plugin(5, "future", "1.0.0", minimumHostVersion: "9.0.0"), _harness.Plugin(5, "broken", "0.1.0"));
        var (_, missing) = await CheckedAsync();

        Assert.Equal(new MissingPlugin("jira", "jira", MissingState.CanInstall, null, null), missing.Find("jira"));
        Assert.Equal(new MissingPlugin("mine", null, MissingState.NotOfficial, null, null), missing.Find("mine"));
        Assert.Equal(MissingState.NeedsNewerHost, missing.Find("future").State);

        // 裝著卻沒有載入
        Assert.Equal(MissingState.Unusable, missing.Find("broken").State);
    }

    [Fact]
    public async Task Find_BrokenPluginWithAnUpdate_IsStillUnusable()
    {
        _harness.Install("broken", "0.1.0");
        _harness.Publish(5, ("broken", "0.2.0"));
        var (_, missing) = await CheckedAsync();

        Assert.Equal(MissingState.Unusable, missing.Find("broken").State);
    }

    [Fact]
    public async Task ReadAsync_WithoutAnIndex_ReadsIt()
    {
        _harness.Publish(5, ("jira", "1.0.0"));
        var missing = Create(_harness.Create());
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = 0;
        missing.Changed += () => Interlocked.Increment(ref changes);

        var reading = missing.ReadAsync();
        Assert.Equal(MissingState.Reading, missing.Find("jira").State);
        Assert.Equal(MissingState.Reading, missing.Find("mine").State);

        _harness.Releases.Hold.SetResult();
        await Eventually.Done(reading);
        Assert.Equal(MissingState.CanInstall, missing.Find("jira").State);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task ReadAsync_Offline_SaysWhy_AndCanTryAgain()
    {
        var missing = Create(_harness.Create());

        await Eventually.Done(missing.ReadAsync());
        var unreadable = missing.Find("jira");
        Assert.Equal(MissingState.Unreadable, unreadable.State);
        Assert.False(string.IsNullOrEmpty(unreadable.Problem));

        _harness.Publish(5, ("jira", "1.0.0"));
        await Eventually.Done(missing.ReadAsync());
        Assert.Equal(MissingState.CanInstall, missing.Find("jira").State);
    }

    [Fact]
    public async Task ReadAsync_WithAnIndex_DoesNotReadAgain()
    {
        _harness.Publish(5, ("jira", "1.0.0"));
        var (_, missing) = await CheckedAsync();
        var requests = _harness.Releases.Requests.Count;

        await missing.ReadAsync();

        Assert.Equal(requests, _harness.Releases.Requests.Count);
    }

    [Fact]
    public async Task Install_DownloadsEachOne()
    {
        _harness.Publish(5, ("jira", "1.0.0"), ("github", "1.0.0"), ("gitlab", "1.0.0"));
        var (updates, missing) = await CheckedAsync();

        missing.Install(["jira", "github"]);
        await Eventually.Done(updates.LastWork);

        Assert.Equal((MissingState.Ready, MissingState.Ready, MissingState.CanInstall), (missing.Find("jira").State, missing.Find("github").State, missing.Find("gitlab").State));
        Assert.True(IsStaged("jira") && IsStaged("github") && !IsStaged("gitlab"));
    }

    [Fact]
    public async Task OneFails_TheOthersAreReady_AndItCanBeTriedAgain()
    {
        var good = PluginInstallerTests.PackageBytes("1.0.0", "jira");
        _harness.Publish(5, _harness.Plugin(5, "jira", "1.0.0", content: [1, 2, 3], listed: good), _harness.Plugin(5, "github", "1.0.0"));
        var (updates, missing) = await CheckedAsync();

        missing.Install(["jira", "github"]);
        await Eventually.Done(updates.LastWork);

        var failed = missing.Find("jira");
        Assert.Equal(MissingState.Failed, failed.State);
        Assert.False(string.IsNullOrEmpty(failed.Problem));
        Assert.Equal(MissingState.Ready, missing.Find("github").State);

        _harness.Publish(5, _harness.Plugin(5, "jira", "1.0.0"), _harness.Plugin(5, "github", "1.0.0"));
        missing.Install(["jira", "github"]);
        await Eventually.Done(updates.LastWork);
        Assert.Equal(MissingState.Ready, missing.Find("jira").State);
    }

    // 上次在「可安裝插件」裝到一半失敗的，這次還沒開始，不能一打開視窗就寫失敗
    [Fact]
    public async Task FailureFromBefore_CanBeInstalled()
    {
        _harness.Publish(5, _harness.Plugin(5, "jira", "1.0.0", content: [1, 2, 3], listed: PluginInstallerTests.PackageBytes("1.0.0", "jira")));
        var (updates, missing) = await CheckedAsync();
        updates.Download("jira");
        await Eventually.Done(updates.LastWork);

        Assert.Equal(new MissingPlugin("jira", "jira", MissingState.CanInstall, null, null), missing.Find("jira"));
    }

    [Fact]
    public async Task Cancel_TakesBackWhatThisOneStarted_AndKeepsTheRest()
    {
        _harness.Install("before", null, pending: "1.0.0");
        _harness.Publish(5, ("before", "1.0.0"), ("jira", "1.0.0"), ("github", "1.0.0"));
        var (updates, missing) = await CheckedAsync();
        Assert.Equal(MissingState.Ready, missing.Find("before").State);

        missing.Install(["jira", "before"]);
        await Eventually.Done(updates.LastWork);
        Assert.True(IsStaged("jira"));

        // github 下載到一半
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        missing.Install(["github"]);
        Assert.Contains(missing.Find("github").State, new[] { MissingState.Waiting, MissingState.Downloading });

        await Eventually.Done(missing.CancelAsync());
        _harness.Releases.Hold.TrySetResult();
        await Eventually.Done(updates.LastWork);

        Assert.True(IsStaged("before"));
        Assert.False(IsStaged("jira"));
        Assert.False(IsStaged("github"));
        Assert.Empty(updates.State.Jobs);
        Assert.Equal(MissingState.CanInstall, missing.Find("jira").State);
    }

    [Fact]
    public async Task Dispose_StopsTelling()
    {
        _harness.Publish(5, ("jira", "1.0.0"));
        var (updates, missing) = await CheckedAsync();
        var changes = 0;
        missing.Changed += () => changes++;

        missing.Dispose();
        updates.Download("jira");
        await Eventually.Done(updates.LastWork);

        Assert.Equal(0, changes);
    }
}
