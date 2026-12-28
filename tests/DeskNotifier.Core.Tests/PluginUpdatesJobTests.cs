using System.Net;
using DeskKit.Updates;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

public sealed class PluginUpdatesJobTests : IDisposable
{
    private const string Mismatch = "下載的插件檔不完整或被改過，沒有使用";

    private readonly UpdatesHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private PluginOffer OfferOf(PluginUpdates updates, string id = "mattermost") => updates.Offers().Single(o => o.Latest.Id == id);

    private DownloadJob? JobOf(PluginUpdates updates, string id = "mattermost") => updates.State.Jobs.SingleOrDefault(j => j.Id == id);

    private bool IsStaged(string id, string version) =>
        _harness.Installer!.Pending.Any(p => p.Id == id && p.Version == Version.Parse(version));

    private string[] Downloads() =>
        Directory.Exists(_harness.DownloadsFolder) ? [.. Directory.EnumerateFiles(_harness.DownloadsFolder).Select(Path.GetFileName).OfType<string>()] : [];

    private async Task<PluginUpdates> UpdatableAsync()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        return await _harness.CreateCheckedAsync();
    }

    private int FileRequests(long serial = 5, string version = "0.2.0") =>
        _harness.Releases.Requests.Count(uri => uri.AbsoluteUri.EndsWith($"{FakeReleases.TagOf(serial)}/mattermost-{version}.dnplugin", StringComparison.Ordinal));

    // 主程式關好之後，背景的下載不能再寫檔
    [Fact]
    public async Task Stop_WaitsForTheDownloadInProgress()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _harness.Releases.HoldIgnoresCancel = true;
        updates.Download("mattermost");
        Assert.True(SpinWait.SpinUntil(() => FileRequests() > 0, TimeSpan.FromSeconds(30)), "沒有開始下載");

        var stopping = updates.StopAsync();
        _harness.Releases.Hold.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(updates.LastWork.IsCompleted, "StopAsync 完成時，背景的下載還沒做完");
    }

    [Fact]
    public async Task Download_StagesTheNewVersion_AndCleansUp()
    {
        var updates = await UpdatableAsync();
        var seen = new List<(OfferState State, int? Percent)>();
        updates.Changed += () =>
        {
            if (updates.Offers().SingleOrDefault() is { } offer) seen.Add((offer.State, offer.Percent));
        };

        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        Assert.True(IsStaged("mattermost", "0.2.0"));
        Assert.Null(JobOf(updates));
        Assert.Empty(Downloads());
        Assert.Contains((OfferState.Downloading, 100), seen);
        Assert.Contains((OfferState.Installing, null), seen);
        // 排好之後，同版不再顯示「更新」
        Assert.Empty(updates.Offers());
    }

    [Fact]
    public async Task Download_InstallsAPluginThatIsNotInstalled()
    {
        _harness.Publish(5, ("mail2000", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        updates.Download("mail2000");
        await Eventually.Done(updates.LastWork);

        Assert.Contains(_harness.Installer!.Pending, p => p is { Id: "mail2000", IsNew: true });
    }

    [Fact]
    public async Task Download_IsSavedBeforeItStarts()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        updates.Download("mattermost");

        var job = JobOf(updates)!;
        Assert.Equal(new DownloadJob("mattermost", JobKind.Update, new Version(0, 2, 0), FakeReleases.TagOf(5), "mattermost-0.2.0.dnplugin",
            job.Size, job.Sha256, 0, null), job);
        _harness.Releases.Hold.SetResult();
        await Eventually.Done(updates.LastWork);
    }

    [Fact]
    public async Task Download_IgnoresWhatCannotBeDownloaded()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, _harness.Plugin(5, "mattermost", "0.3.0", minimumHostVersion: "0.5.0"));
        var updates = await _harness.CreateCheckedAsync();

        updates.Download("mattermost");
        updates.Download("not-in-the-index");
        await Eventually.Done(updates.LastWork);

        Assert.Empty(updates.State.Jobs);
        Assert.Equal(0, FileRequests(version: "0.3.0"));
    }

    // 畫面處理狀態時出錯，不能讓下載停在一半，之後按「更新」也不會開始
    [Fact]
    public async Task BrokenHandler_DoesNotStopTheDownloads()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Install("mail2000", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"), ("mail2000", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();
        var told = 0;
        updates.Changed += () => throw new InvalidOperationException("broken handler");
        updates.Changed += () => Interlocked.Increment(ref told);

        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        updates.Download("mail2000");
        await Eventually.Done(updates.LastWork);

        Assert.True(IsStaged("mattermost", "0.2.0"));
        Assert.True(IsStaged("mail2000", "0.2.0"));
        Assert.True(told > 0, "一個 handler 壞掉，其他的也收不到");
        Assert.Contains("broken handler", _harness.LogText());
    }

    public static TheoryData<string> Failures() => ["503", "雜湊不對", "不是插件檔", "識別碼不一樣", "版本不一樣", "存不進硬碟"];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailedStep_LeavesTheCurrentVersionAlone(string failure)
    {
        _harness.Install("mattermost", "0.1.0");
        var good = PluginInstallerTests.PackageBytes("0.2.0", "mattermost");
        var plugin = failure switch
        {
            "雜湊不對" => _harness.Plugin(5, "mattermost", "0.2.0", content: PluginInstallerTests.PackageBytes("0.2.0", "mattermost", name: "改過的"), listed: good),
            "不是插件檔" => _harness.Plugin(5, "mattermost", "0.2.0", content: "not a zip"u8.ToArray()),
            "識別碼不一樣" => _harness.Plugin(5, "mattermost", "0.2.0", content: PluginInstallerTests.PackageBytes("0.2.0", "someone-else")),
            "版本不一樣" => _harness.Plugin(5, "mattermost", "0.2.0", content: PluginInstallerTests.PackageBytes("0.1.0", "mattermost")),
            _ => _harness.Plugin(5, "mattermost", "0.2.0"),
        };
        _harness.Publish(5, plugin);
        if (failure == "503") _harness.Releases.Fail(UpdatesHarness.FileAddress(5, plugin), HttpStatusCode.ServiceUnavailable);
        var updates = await _harness.CreateCheckedAsync();
        if (failure == "存不進硬碟")
        {
            Directory.Delete(_harness.PluginsFolder, recursive: true);
            File.WriteAllText(_harness.PluginsFolder, "不是資料夾");
        }

        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        var installed = Assert.Single(_harness.Installer!.Installed);
        Assert.Equal(new Version(0, 1, 0), installed.Current!.Version);
        Assert.Null(installed.Pending);
        var offer = OfferOf(updates);
        Assert.Equal(OfferState.Failed, offer.State);
        if (failure == "存不進硬碟") Assert.StartsWith("插件存不進去", offer.Problem);
        else Assert.Equal(failure switch { "503" => "GitHub 回應錯誤（503）", "不是插件檔" => PluginPackage.NotAPlugin, _ => Mismatch }, offer.Problem);
        Assert.Equal(0, JobOf(updates)!.Failures);
    }

    [Fact]
    public async Task TheJob_FollowsTheIndex_ToANewerVersion()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        _harness.Publish(6, ("mattermost", "0.3.0"));
        await updates.CheckAsync(byUser: false);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        Assert.True(IsStaged("mattermost", "0.3.0"));
        Assert.Null(JobOf(updates));
    }

    [Fact]
    public async Task TheJob_IsDropped_WhenThePluginLeavesTheIndex()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        _harness.Publish(6, Array.Empty<System.Text.Json.Nodes.JsonObject>());
        await updates.CheckAsync(byUser: false);

        updates.CameBack();
        await Eventually.Done(updates.LastWork);

        Assert.Null(JobOf(updates));
        Assert.Equal(1, FileRequests());
    }

    [Fact]
    public async Task TheJob_StartsOver_WhenTheSameVersionHasAnotherHash()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        Directory.CreateDirectory(_harness.DownloadsFolder);
        File.WriteAllBytes(Path.Combine(_harness.DownloadsFolder, "mattermost-0.2.0.dnplugin.part"), [1, 2, 3]);

        _harness.Publish(6, _harness.Plugin(6, "mattermost", "0.2.0", content: PluginInstallerTests.PackageBytes("0.2.0", "mattermost", name: "重新打包")));
        await updates.CheckAsync(byUser: false);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        Assert.True(IsStaged("mattermost", "0.2.0"));
    }

    [Fact]
    public async Task UsersAttempts_DoNotCountTowardsTheLimit()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);

        for (var i = 0; i < 4; i++)
        {
            updates.Download("mattermost");
            await Eventually.Done(updates.LastWork);
        }

        Assert.Equal(0, JobOf(updates)!.Failures);
        Assert.Equal(OfferState.Failed, OfferOf(updates).State);
    }

    [Fact]
    public async Task AutomaticRetries_StopAfterThreeOrdinaryFailures()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        for (var i = 1; i <= 2; i++)
        {
            updates.CameBack();
            await Eventually.Done(updates.LastWork);
            Assert.Equal(i, JobOf(updates)!.Failures);
            Assert.Equal(OfferState.Failed, OfferOf(updates).State);
        }

        updates.CameBack();
        await Eventually.Done(updates.LastWork);
        Assert.Equal(3, JobOf(updates)!.Failures);
        Assert.Equal(OfferState.StoppedRetrying, OfferOf(updates).State);
        Assert.Equal("GitHub 回應錯誤（503）", OfferOf(updates).Problem);

        updates.CameBack();
        await Eventually.Done(updates.LastWork);
        Assert.Equal(4, FileRequests());

        // 使用者再試一次又失敗，還是停止自動再試
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        Assert.Equal(5, FileRequests());
        Assert.Equal(3, JobOf(updates)!.Failures);
        Assert.Equal(OfferState.StoppedRetrying, OfferOf(updates).State);
    }

    [Fact]
    public async Task NetworkFailures_NeverCount()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Throw(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), new HttpRequestException("連不上"));
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        for (var i = 0; i < 4; i++)
        {
            updates.CameBack();
            await Eventually.Done(updates.LastWork);
        }

        Assert.Equal(0, JobOf(updates)!.Failures);
        Assert.Equal(OfferState.Failed, OfferOf(updates).State);
        Assert.Equal(UpdateErrors.Unreachable, OfferOf(updates).Problem);
    }

    [Fact]
    public async Task ASuccess_RemovesTheJob_EvenAfterItStoppedRetrying()
    {
        var updates = await UpdatableAsync();
        var plugin = FakeReleases.Plugin("mattermost", "0.2.0");
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, plugin), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        for (var i = 0; i < 3; i++)
        {
            updates.CameBack();
            await Eventually.Done(updates.LastWork);
        }

        _harness.Publish(5, ("mattermost", "0.2.0"));
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        Assert.Null(JobOf(updates));
        Assert.True(IsStaged("mattermost", "0.2.0"));
    }

    [Fact]
    public async Task ASavedJob_ResumesTwoMinutesAfterStart()
    {
        var first = await UpdatableAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Download("mattermost");
        first.Dispose();
        _harness.Releases.Hold.SetResult();
        await Eventually.Done(first.LastWork);
        _harness.Releases.Hold = null;

        var restarted = _harness.Create();
        restarted.Start();
        Assert.NotNull(JobOf(restarted));
        _harness.Time.Advance(TimeSpan.FromMinutes(2));
        await Eventually.Done(restarted.LastWork);

        Assert.True(IsStaged("mattermost", "0.2.0"));
    }

    [Fact]
    public async Task AutomaticRetries_OnlyHappenAtStartAndWhenComingBack()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);
        updates.Start();

        _harness.Time.Advance(TimeSpan.FromMinutes(2));
        await Eventually.Done(updates.LastWork);
        Assert.Equal(2, FileRequests());

        _harness.Time.Advance(TimeSpan.FromHours(3));
        await Eventually.Done(updates.LastWork);
        Assert.Equal(2, FileRequests());
    }

    [Fact]
    public async Task AJobAlreadyStaged_IsDroppedWithoutDownloading()
    {
        var first = await UpdatableAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Download("mattermost");
        first.Dispose();
        _harness.Releases.Hold.SetResult();
        await Eventually.Done(first.LastWork);
        _harness.Releases.Hold = null;
        // 上次 Stage 寫好了 plugins.json，工作紀錄還沒拿掉就關掉了
        _harness.Installer!.Stage(PluginPackage.Read(PluginInstallerTests.PackageBytes("0.2.0", "mattermost"), UpdatesHarness.Host));
        var requests = FileRequests();

        var restarted = _harness.Create();
        restarted.Start();
        _harness.Time.Advance(TimeSpan.FromMinutes(2));
        await Eventually.Done(restarted.LastWork);

        Assert.Null(JobOf(restarted));
        Assert.Equal(requests, FileRequests());
    }

    [Fact]
    public async Task Start_DeletesDownloadsThatNoJobOwns()
    {
        var first = await UpdatableAsync();
        _harness.Releases.Fail(UpdatesHarness.FileAddress(5, FakeReleases.Plugin("mattermost", "0.2.0")), HttpStatusCode.ServiceUnavailable);
        first.Download("mattermost");
        await Eventually.Done(first.LastWork);
        Directory.CreateDirectory(_harness.DownloadsFolder);
        File.WriteAllBytes(Path.Combine(_harness.DownloadsFolder, "mattermost-0.2.0.dnplugin.part"), [1]);
        File.WriteAllBytes(Path.Combine(_harness.DownloadsFolder, "mail2000-0.1.0.dnplugin.part"), [1]);
        File.WriteAllBytes(Path.Combine(_harness.DownloadsFolder, "mail2000-0.1.0.dnplugin"), [1]);

        _harness.Create().Start();

        Assert.Equal(["mattermost-0.2.0.dnplugin.part"], Downloads());
    }

    [Fact]
    public void Start_NeverTouchesHostDownloads()
    {
        var host = Path.Combine(_harness.DataFolder, HostDownloads.FolderName);
        Directory.CreateDirectory(host);
        File.WriteAllBytes(Path.Combine(host, "DeskNotifierApp-0.5.1-full.nupkg.part"), [1]);
        File.WriteAllBytes(Path.Combine(host, "DeskNotifierApp-0.5.1-full.nupkg"), [1]);

        _harness.Create().Start();

        Assert.Equal(2, Directory.EnumerateFiles(host).Count());
    }

    [Fact]
    public async Task Forget_DuringADownload_KeepsThePluginFromBeingStaged()
    {
        var updates = await UpdatableAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Download("mattermost");
        await Eventually.Until(() => FileRequests() > 0);

        using (await _harness.ChangeLock.EnterAsync(TestContext.Current.CancellationToken))
            updates.Forget("mattermost");
        _harness.Releases.Hold.SetResult();
        await Eventually.Done(updates.LastWork);

        Assert.Null(JobOf(updates));
        Assert.Empty(_harness.Installer!.Pending);
        Assert.Empty(Downloads());
    }

    [Fact]
    public async Task Jobs_RunOneAtATime_AndOthersWait()
    {
        _harness.Install("mattermost", "0.1.0");
        string[] ids = ["mattermost", "mail2000", "gitlab", "jira"];
        _harness.Publish(5, [.. ids.Select(id => (id, "0.2.0"))]);
        var updates = await _harness.CreateCheckedAsync();
        _harness.Releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        foreach (var id in ids) updates.Download(id);

        Assert.All(ids[1..], id => Assert.Equal(OfferState.Waiting, OfferOf(updates, id).State));

        // 還沒輪到就移除了，其他的照樣下載
        using (await _harness.ChangeLock.EnterAsync(TestContext.Current.CancellationToken))
            updates.Forget("gitlab");
        _harness.Releases.Hold.SetResult();
        await Eventually.Done(updates.LastWork);
        Assert.Equal(["jira", "mail2000", "mattermost"], _harness.Installer!.Pending.Select(p => p.Id).Order());
    }
}
