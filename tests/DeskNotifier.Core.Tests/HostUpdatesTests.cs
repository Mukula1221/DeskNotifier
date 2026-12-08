using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class HostUpdatesTests : IDisposable
{
    private static readonly Uri Source = HostDownloadsTests.Source;
    private static readonly Version Current = new(0, 5, 0);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeReleases _releases = new();
    private readonly List<IDisposable> _created = [];
    private readonly FileLog _log;
    private readonly FakeInstaller _installer;
    private bool _autoDownload = true;

    public HostUpdatesTests()
    {
        _log = new FileLog(Path.Combine(_data.FullName, "logs"), _time);
        _installer = new FakeInstaller(this);
    }

    public void Dispose()
    {
        // 背景的下載收尾之後才刪資料夾，不然它會把資料夾建回來
        foreach (var created in Enumerable.Reverse(_created))
        {
            if (created is HostUpdates updates) updates.StopAsync().GetAwaiter().GetResult();
            created.Dispose();
        }

        _data.Delete(recursive: true);
    }

    private HostUpdates? Latest { get; set; }

    private string HostFolder => Path.Combine(_data.FullName, HostDownloads.FolderName);

    private static string FileOf(string version) => $"DeskNotifierApp-{version}-full.nupkg";

    private static byte[] PackageBytes(string version) => Encoding.UTF8.GetBytes($"套件 {version} " + new string('x', 2000));

    private static Uri PackageAddress(string version) => HostReleases.FileAddress(Source, $"v{version}", FileOf(version));

    private int PackageRequests(string version) => _releases.Requests.Count(uri => uri == PackageAddress(version));

    private void Publish(long serial, string version, int format = 1)
    {
        var content = PackageBytes(version);
        var tag = $"v{version}";
        var index = new JsonObject
        {
            ["format"] = format,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["version"] = version,
            ["notes"] = new JsonArray($"第 {version} 版"),
            ["packages"] = new JsonArray(new JsonObject
            {
                ["kind"] = "full",
                ["file"] = FileOf(version),
                ["size"] = content.Length,
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content)),
            }),
        };
        var json = Encoding.UTF8.GetBytes(index.ToJsonString());
        _releases.Serve(HostReleases.IndexAddress(Source), json);
        _releases.Serve(HostReleases.SignatureAddress(Source, tag), _releases.Sign(json));
        _releases.Serve(PackageAddress(version), content);
    }

    private HostUpdates Create(Version? current = null)
    {
        var downloader = new Downloader(_time, "DeskNotifier/test", _releases);
        var updates = new HostUpdates(_data.FullName, Source, _releases.Keys, current ?? Current, downloader, _installer, () => _autoDownload, _log, _time);
        _created.Add(downloader);
        _created.Add(updates);
        Latest = updates;
        return updates;
    }

    private async Task<HostUpdates> CheckedAsync(bool byUser = false)
    {
        var updates = Create();
        await updates.CheckAsync(byUser);
        await updates.LastWork;
        return updates;
    }

    // 讓下載工作失敗一次，工作留下來給後面的測試接著做
    private async Task<HostUpdates> FailedOnceAsync(HttpStatusCode status = HttpStatusCode.ServiceUnavailable)
    {
        Publish(2, "0.5.1");
        _releases.Fail(PackageAddress("0.5.1"), status);
        var updates = await CheckedAsync();
        Assert.Equal(HostJobStage.Failed, updates.Status.Job);
        Publish(2, "0.5.1");
        return updates;
    }

    private async Task CameBackAsync(HostUpdates updates)
    {
        updates.CameBack();
        await updates.LastWork;
    }

    [Fact]
    public async Task Check_FindsANewerVersion_DownloadsIt_AndEmptiesItsFolder()
    {
        Publish(2, "0.5.1");

        var updates = await CheckedAsync();

        Assert.Equal([new Version(0, 5, 1)], _installer.Prepared);
        Assert.Null(updates.State.Job);
        Assert.Equal(new Version(0, 5, 1), updates.Status.Ready);
        Assert.Equal(HostJobStage.None, updates.Status.Job);
        Assert.Equal(["第 0.5.1 版"], updates.Status.Notes);
        Assert.Empty(Directory.EnumerateFiles(HostFolder));
        Assert.True(File.Exists(Path.Combine(_data.FullName, HostReleases.IndexFileName)));
        Assert.True(File.Exists(Path.Combine(_data.FullName, HostReleases.SignatureFileName)));
    }

    [Fact]
    public async Task Check_WithAutoDownloadOff_OnlyShowsTheNewVersion()
    {
        _autoDownload = false;
        Publish(2, "0.5.1");

        var updates = await CheckedAsync();

        Assert.Empty(_installer.Prepared);
        Assert.Null(updates.State.Job);
        Assert.Equal(new Version(0, 5, 1), updates.Status.Latest);
        Assert.Null(updates.Status.Ready);
        Assert.Equal(0, PackageRequests("0.5.1"));
    }

    [Fact]
    public async Task Download_ByTheUser_DownloadsTheNewVersion()
    {
        _autoDownload = false;
        Publish(2, "0.5.1");
        var updates = await CheckedAsync();

        updates.Download();
        await updates.LastWork;

        Assert.Equal([new Version(0, 5, 1)], _installer.Prepared);
        Assert.Equal(new Version(0, 5, 1), updates.Status.Ready);
    }

    [Fact]
    public async Task Check_FindingNothingNewer_DoesNotDownload()
    {
        Publish(2, "0.5.0");

        var updates = await CheckedAsync(byUser: true);

        Assert.Empty(_installer.Prepared);
        Assert.Null(updates.Status.Latest);
        Assert.True(updates.Status.FoundNothing);
        Assert.Empty(updates.Status.Notes);

        updates.ClearFoundNothing();

        Assert.False(updates.Status.FoundNothing);
    }

    [Fact]
    public async Task Job_IsDropped_WhenTheIndexIsNoLongerNewer()
    {
        await FailedOnceAsync();

        var updated = Create(new Version(0, 5, 1));
        updated.Start();
        _time.Advance(TimeSpan.FromMinutes(2));
        await updated.LastWork;

        Assert.Null(updated.State.Job);
        Assert.Empty(_installer.Prepared);
    }

    [Fact]
    public async Task Job_IsDropped_WhenVelopackAlreadyHasThatVersion()
    {
        var updates = await FailedOnceAsync();
        var requests = PackageRequests("0.5.1");
        _installer.Pending = new Version(0, 5, 1);

        await CameBackAsync(updates);

        Assert.Null(updates.State.Job);
        Assert.Empty(_installer.Prepared);
        Assert.Equal(requests, PackageRequests("0.5.1"));
    }

    [Fact]
    public async Task Check_DoesNotStartAJob_WhenVelopackAlreadyHasThatVersion()
    {
        _installer.Pending = new Version(0, 5, 1);
        Publish(2, "0.5.1");

        var updates = await CheckedAsync();

        Assert.Null(updates.State.Job);
        Assert.Equal(0, PackageRequests("0.5.1"));
        Assert.Equal(new Version(0, 5, 1), updates.Status.Ready);
    }

    [Fact]
    public async Task ANewerVersion_ReplacesTheJob_AndDeletesTheOldDownload()
    {
        var updates = await FailedOnceAsync(HttpStatusCode.NotFound);
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, FileOf("0.5.1") + ".part"), [1]);
        Publish(3, "0.5.2");

        await updates.CheckAsync(byUser: false);
        await updates.LastWork;

        Assert.Equal([new Version(0, 5, 2)], _installer.Prepared);
        Assert.Null(updates.State.Job);
        Assert.False(File.Exists(Path.Combine(HostFolder, FileOf("0.5.1") + ".part")));
    }

    [Fact]
    public async Task ANewerVersionDuringADownload_IsDownloadedNext()
    {
        Publish(2, "0.5.1");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installer.BeforeFetch = _ => release.Task;
        var updates = Create();
        await updates.CheckAsync(byUser: false);
        while (updates.Status.Job != HostJobStage.Downloading) await Task.Delay(10, TestContext.Current.CancellationToken);

        Publish(3, "0.5.2");
        await updates.CheckAsync(byUser: false);
        release.SetResult();
        await WaitForWorkAsync(updates);

        Assert.Equal([new Version(0, 5, 1), new Version(0, 5, 2)], _installer.Prepared);
        Assert.Null(updates.State.Job);
        Assert.Equal(new Version(0, 5, 2), updates.Status.Ready);
    }

    [Fact]
    public async Task TurningAutoDownloadOff_DuringADownload_FinishesIt()
    {
        Publish(2, "0.5.1");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installer.BeforeFetch = _ => release.Task;
        var updates = Create();
        await updates.CheckAsync(byUser: false);
        while (updates.Status.Job != HostJobStage.Downloading) await Task.Delay(10, TestContext.Current.CancellationToken);

        _autoDownload = false;
        release.SetResult();
        await WaitForWorkAsync(updates);

        Assert.Equal(new Version(0, 5, 1), updates.Status.Ready);
    }

    [Fact]
    public async Task Status_SaysPreparing_AfterTheDownloadUntilVelopackIsDone()
    {
        Publish(2, "0.5.1");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installer.AfterFetch = _ => release.Task;
        var updates = Create();

        await updates.CheckAsync(byUser: false);
        while (updates.Status.Job != HostJobStage.Preparing) await Task.Delay(10, TestContext.Current.CancellationToken);

        Assert.Equal(PackageBytes("0.5.1").Length, updates.Status.Received);
        Assert.Equal(PackageBytes("0.5.1").Length, updates.Status.Total);
        release.SetResult();
        await WaitForWorkAsync(updates);
        Assert.Equal(HostJobStage.None, updates.Status.Job);
    }

    [Fact]
    public async Task NetworkFailures_DoNotCount()
    {
        var updates = await FailedOnceAsync();
        _releases.Throw(PackageAddress("0.5.1"), new HttpRequestException("連不上"));

        for (var i = 0; i < 4; i++) await CameBackAsync(updates);

        Assert.Equal(0, updates.State.Job!.Failures);
        Assert.Equal(HostJobStage.Failed, updates.Status.Job);
        Assert.Equal("連不到 GitHub，請確認網路", updates.Status.Problem);
    }

    [Fact]
    public async Task TheFirstAttempt_CountsAsTheUsers()
    {
        var updates = await FailedOnceAsync();

        Assert.Equal(0, updates.State.Job!.Failures);
        Assert.Equal("GitHub 回應錯誤（503）", updates.Status.Problem);
    }

    [Fact]
    public async Task ThreeAutomaticFailures_StopRetrying()
    {
        var updates = await FailedOnceAsync();
        _releases.Fail(PackageAddress("0.5.1"), HttpStatusCode.ServiceUnavailable);

        for (var i = 0; i < 3; i++) await CameBackAsync(updates);
        var requests = PackageRequests("0.5.1");
        await CameBackAsync(updates);

        Assert.Equal(3, updates.State.Job!.Failures);
        Assert.Equal(HostJobStage.StoppedRetrying, updates.Status.Job);
        Assert.Equal(requests, PackageRequests("0.5.1"));
    }

    [Fact]
    public async Task TryAgain_AfterStoppingRetrying_StillWorks()
    {
        var updates = await FailedOnceAsync();
        _releases.Fail(PackageAddress("0.5.1"), HttpStatusCode.ServiceUnavailable);
        for (var i = 0; i < 3; i++) await CameBackAsync(updates);
        Publish(2, "0.5.1");

        updates.Download();
        await updates.LastWork;

        Assert.Null(updates.State.Job);
        Assert.Equal(new Version(0, 5, 1), updates.Status.Ready);
    }

    [Fact]
    public async Task ASavedJob_ResumesTwoMinutesAfterStart()
    {
        await FailedOnceAsync();
        var restarted = Create();
        restarted.Start();

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(_installer.Prepared);
        _time.Advance(TimeSpan.FromMinutes(1));
        await restarted.LastWork;

        Assert.Equal([new Version(0, 5, 1)], _installer.Prepared);
        Assert.Null(restarted.State.Job);
    }

    [Fact]
    public async Task ASmallerSerial_IsIgnored()
    {
        _autoDownload = false;
        Publish(3, "0.5.2");
        var updates = await CheckedAsync();

        Publish(2, "0.5.3");
        await updates.CheckAsync(byUser: true);

        Assert.Equal(new Version(0, 5, 2), updates.Index!.Version);
        Assert.Null(updates.Status.CheckProblem);
    }

    [Fact]
    public async Task ASavedIndex_IsReadAgainAtStart()
    {
        _autoDownload = false;
        Publish(2, "0.5.1");
        await CheckedAsync();

        var restarted = Create();

        Assert.Equal(new Version(0, 5, 1), restarted.Index!.Version);
        Assert.Equal(new Version(0, 5, 1), restarted.Status.Latest);
    }

    [Fact]
    public async Task ANewerFormat_SaysSo_AndDoesNotDownload()
    {
        Publish(2, "0.6.0", format: 2);

        var updates = await CheckedAsync(byUser: true);

        Assert.True(updates.Status.NewerFormat);
        Assert.Null(updates.Status.CheckProblem);
        Assert.False(updates.Status.FoundNothing);
        Assert.Null(updates.State.Job);
        Assert.Empty(_installer.Prepared);
    }

    [Fact]
    public async Task ACheckProblem_IsClearedByTheNextSuccess()
    {
        var updates = await CheckedAsync(byUser: true);
        Assert.Equal("GitHub 上找不到主程式的更新資料", updates.Status.CheckProblem);

        _autoDownload = false;
        Publish(2, "0.5.1");
        await updates.CheckAsync(byUser: true);

        Assert.Null(updates.Status.CheckProblem);
    }

    [Fact]
    public async Task ACheck_DoesNotFetchThePluginIndex()
    {
        Publish(2, "0.5.0");

        await CheckedAsync(byUser: true);

        Assert.DoesNotContain(_releases.Requests, uri => uri.AbsoluteUri.Contains("plugin-index", StringComparison.Ordinal));
    }

    [Fact]
    public void IsFirstStartOfNewVersion_OnlyTheFirstTimeEachVersionStarts()
    {
        Assert.True(Create().IsFirstStartOfNewVersion);
        Assert.False(Create().IsFirstStartOfNewVersion);
        Assert.True(Create(new Version(0, 5, 1)).IsFirstStartOfNewVersion);
        Assert.False(Create(new Version(0, 5, 1, 0)).IsFirstStartOfNewVersion);
    }

    [Fact]
    public async Task Start_KeepsOnlyTheJobsFiles_AndNeverTouchesPluginDownloads()
    {
        await FailedOnceAsync();
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, FileOf("0.5.1") + ".part"), [1]);
        File.WriteAllBytes(Path.Combine(HostFolder, FileOf("0.4.9") + ".part"), [1]);
        var plugins = Path.Combine(_data.FullName, "downloads");
        Directory.CreateDirectory(plugins);
        File.WriteAllBytes(Path.Combine(plugins, "mattermost-0.2.0.dnplugin.part"), [1]);

        Create().Start();

        Assert.Equal([FileOf("0.5.1") + ".part"], Directory.EnumerateFiles(HostFolder).Select(Path.GetFileName));
        Assert.Single(Directory.EnumerateFiles(plugins));
    }

    [Fact]
    public async Task Start_WithoutAJob_DeletesEveryHostDownload()
    {
        _autoDownload = false;
        Publish(2, "0.5.1");
        await CheckedAsync();
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, FileOf("0.5.1") + ".part"), [1]);

        Create().Start();

        Assert.Empty(Directory.EnumerateFiles(HostFolder));
    }

    [Fact]
    public async Task Stop_WaitsForTheDownloadInProgress()
    {
        Publish(2, "0.5.1");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _installer.BeforeFetch = cancel => release.Task.WaitAsync(cancel);
        var updates = Create();
        await updates.CheckAsync(byUser: false);
        while (updates.Status.Job != HostJobStage.Downloading) await Task.Delay(10, TestContext.Current.CancellationToken);

        await updates.StopAsync();

        Assert.True(updates.LastWork.IsCompleted);
        Assert.NotNull(updates.State.Job);
        Assert.Null(updates.State.Job!.Problem);
    }

    [Fact]
    public async Task ApplyFailure_ComesFromTheSavedRecord()
    {
        var store = new JsonStore<HostUpdateState>(Path.Combine(_data.FullName, HostUpdates.StateFileName), HostUpdateState.Empty);
        var failure = new HostApply(new Version(0, 5, 1), 3, "新版換不上去，詳細內容在 log", false);
        store.Update(state => state with { Apply = failure });

        Assert.Equal(failure, Create().Status.ApplyFailure);
    }

    [Fact]
    public void Status_ShowsTheCurrentVersionInThreeParts()
    {
        Assert.Equal(new Version(0, 5, 0), Create(new Version(0, 5, 0, 0)).Status.Current);
    }

    private static async Task WaitForWorkAsync(HostUpdates updates)
    {
        // 做完一個版本後，可能接著做更新的版本，LastWork 會換成新的
        for (var i = 0; i < 100; i++)
        {
            var work = updates.LastWork;
            await work;
            if (ReferenceEquals(work, updates.LastWork) && updates.Status.Job == HostJobStage.None) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>假的 Velopack：照主程式索引下載完整版到自己的資料夾，做完就把那一版當成下載好，記在 Prepared。</summary>
    private sealed class FakeInstaller(HostUpdatesTests test) : IHostInstaller
    {
        private readonly List<Version> _prepared = [];

        public Version? Pending { get; set; }

        public Version? LatestLocalFull => Pending;

        public IReadOnlyList<Version> Prepared
        {
            get
            {
                lock (_prepared) return [.. _prepared];
            }
        }

        public Func<CancellationToken, Task>? BeforeFetch { get; set; }

        public Func<CancellationToken, Task>? AfterFetch { get; set; }

        public async Task PrepareAsync(Version target, CancellationToken cancel)
        {
            var updates = test.Latest!;
            var index = updates.Index!;
            Assert.Equal(target, index.Version);

            if (BeforeFetch is { } before)
            {
                BeforeFetch = null;
                await before(cancel);
            }

            var folder = Path.Combine(test._data.FullName, "velopack");
            Directory.CreateDirectory(folder);
            foreach (var package in HostDownloads.Offer(index, LatestLocalFull))
                await updates.Downloads.FetchAsync(index, package.File, Path.Combine(folder, package.File), updates.DownloadProgress, cancel);

            if (AfterFetch is { } after)
            {
                AfterFetch = null;
                await after(cancel);
            }

            Pending = target;
            lock (_prepared) _prepared.Add(target);
        }
    }
}
