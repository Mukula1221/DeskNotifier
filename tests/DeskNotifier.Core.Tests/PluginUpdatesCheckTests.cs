using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;
using static DeskNotifier.Core.Tests.FakeReleases;

namespace DeskNotifier.Core.Tests;

public sealed class PluginUpdatesCheckTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeReleases _releases = new();
    private readonly List<IDisposable> _created = [];

    public void Dispose()
    {
        foreach (var created in _created) created.Dispose();
        _data.Delete(recursive: true);
    }

    private string IndexPath => Path.Combine(_data.FullName, PluginReleases.IndexFileName);

    private string StatePath => Path.Combine(_data.FullName, "plugin-updates.json");

    private PluginUpdates Create(TimeProvider? time = null)
    {
        time ??= _time;
        var log = new FileLog(Path.Combine(_data.FullName, "logs"), time);
        var downloader = new Downloader(time, "DeskNotifier/test", _releases);
        var plugins = Directory.CreateDirectory(Path.Combine(_data.FullName, "plugins")).FullName;
        var updates = new PluginUpdates(
            _data.FullName, Source, _releases.Keys, new Version(0, 4, 0), downloader,
            new PluginInstaller(_data.FullName, plugins, log), new PluginChangeLock(), log, time);
        _created.Add(downloader);
        _created.Add(updates);
        return updates;
    }

    private string LogText()
    {
        var folder = Path.Combine(_data.FullName, "logs");
        if (!Directory.Exists(folder)) return "";
        return string.Concat(Directory.EnumerateFiles(folder).Select(file =>
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }));
    }

    private async Task AdvanceAsync(PluginUpdates updates, TimeSpan by)
    {
        _time.Advance(by);
        await Eventually.Done(updates.LastCheck);
    }

    // 主程式關好之後，背景的檢查不能再寫檔
    [Fact]
    public async Task Stop_WaitsForTheCheckInProgress()
    {
        _releases.Publish(5, Plugin("mattermost"));
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _releases.HoldIgnoresCancel = true;
        var updates = Create();
        var checking = updates.CheckAsync(byUser: true);
        Assert.True(SpinWait.SpinUntil(() => _releases.Requests.Count > 0, TimeSpan.FromSeconds(30)), "檢查沒有開始下載");

        var stopping = updates.StopAsync();
        _releases.Hold.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(checking.IsCompleted, "StopAsync 完成時，背景的檢查還沒做完");
    }

    [Fact]
    public async Task Start_WaitsTwoMinutes_BeforeTheFirstCheck()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        updates.Start();

        await AdvanceAsync(updates, TimeSpan.FromSeconds(119));
        Assert.Equal(0, _releases.IndexRequests);

        await AdvanceAsync(updates, TimeSpan.FromSeconds(1));
        Assert.Equal(1, _releases.IndexRequests);
        Assert.Equal(5, updates.Index!.Serial);
    }

    [Fact]
    public async Task EveryHour_ChecksAgain_OnceADayHasPassedSinceTheLastAttempt()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        updates.Start();
        await AdvanceAsync(updates, TimeSpan.FromMinutes(2));

        await AdvanceAsync(updates, TimeSpan.FromHours(23));
        Assert.Equal(1, _releases.IndexRequests);

        await AdvanceAsync(updates, TimeSpan.FromHours(1));
        Assert.Equal(2, _releases.IndexRequests);
    }

    [Fact]
    public async Task AFailedAttempt_AlsoWaitsADay()
    {
        _releases.Fail(PluginReleases.IndexAddress(Source), HttpStatusCode.ServiceUnavailable);
        var updates = Create();
        updates.Start();
        await AdvanceAsync(updates, TimeSpan.FromMinutes(2));

        await AdvanceAsync(updates, TimeSpan.FromHours(23));

        Assert.Equal(1, _releases.IndexRequests);
    }

    [Fact]
    public async Task Start_RemembersTheLastAttempt_AcrossRestarts()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        _time.Advance(TimeSpan.FromHours(1));

        var restarted = Create();
        restarted.Start();
        await AdvanceAsync(restarted, TimeSpan.FromMinutes(2));
        await AdvanceAsync(restarted, TimeSpan.FromHours(22));
        Assert.Equal(1, _releases.IndexRequests);

        await AdvanceAsync(restarted, TimeSpan.FromHours(1));
        Assert.Equal(2, _releases.IndexRequests);
    }

    [Fact]
    public async Task PageOpened_Checks_WhenTheLastAttemptIsTenMinutesOld()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        await updates.CheckAsync(byUser: false);

        _time.Advance(TimeSpan.FromMinutes(9));
        updates.PageOpened();
        await Eventually.Done(updates.LastCheck);
        Assert.Equal(1, _releases.IndexRequests);

        _time.Advance(TimeSpan.FromMinutes(1));
        updates.PageOpened();
        await Eventually.Done(updates.LastCheck);
        Assert.Equal(2, _releases.IndexRequests);
    }

    [Fact]
    public async Task PageOpened_Checks_WhenNeverChecked()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();

        updates.PageOpened();
        await Eventually.Done(updates.LastCheck);

        Assert.Equal(1, _releases.IndexRequests);
    }

    [Fact]
    public async Task CheckAsync_ByUser_AlwaysChecks()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();

        await updates.CheckAsync(byUser: true);
        await updates.CheckAsync(byUser: true);

        Assert.Equal(2, _releases.IndexRequests);
    }

    [Fact]
    public async Task CameBack_Checks_WhenTheLastSuccessIsADayOld()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        await updates.CheckAsync(byUser: false);

        _time.Advance(TimeSpan.FromHours(23));
        updates.CameBack();
        await Eventually.Done(updates.LastCheck);
        Assert.Equal(1, _releases.IndexRequests);

        _time.Advance(TimeSpan.FromHours(1));
        updates.CameBack();
        await Eventually.Done(updates.LastCheck);
        Assert.Equal(2, _releases.IndexRequests);
    }

    // 網路斷掉時每天一次的檢查會失敗，網路恢復就要馬上補
    [Fact]
    public async Task CameBack_Checks_AfterAFailedAttempt()
    {
        _releases.Fail(PluginReleases.IndexAddress(Source), HttpStatusCode.ServiceUnavailable);
        var updates = Create();
        await updates.CheckAsync(byUser: false);
        _releases.Publish(5, Plugin("mattermost"));

        _time.Advance(TimeSpan.FromMinutes(1));
        updates.CameBack();
        await Eventually.Done(updates.LastCheck);

        Assert.Equal(5, updates.Index!.Serial);
    }

    [Fact]
    public async Task TimesLaterThanNow_CountAsNow()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        // 電腦時間往回調了五天
        var earlier = new FakeTimeProvider(Start - TimeSpan.FromDays(5));

        var restarted = Create(earlier);
        restarted.Start();
        restarted.CameBack();
        await Eventually.Done(restarted.LastCheck);
        earlier.Advance(TimeSpan.FromHours(23));
        await Eventually.Done(restarted.LastCheck);
        Assert.Equal(1, _releases.IndexRequests);

        earlier.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(2));
        await Eventually.Done(restarted.LastCheck);
        Assert.Equal(2, _releases.IndexRequests);
    }

    [Fact]
    public async Task TwoChecksAtOnce_DownloadOnce()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = updates.CheckAsync(byUser: false);
        var second = updates.CheckAsync(byUser: true);
        Assert.True(updates.IsChecking);
        _releases.Hold.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, _releases.IndexRequests);
        Assert.False(updates.IsChecking);
        Assert.True(updates.FoundNothing);
    }

    [Fact]
    public async Task ASmallerSerial_IsNotUsed()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        await updates.CheckAsync(byUser: false);

        _releases.Publish(4, Plugin("mattermost", version: "0.1.0"));
        await updates.CheckAsync(byUser: false);

        Assert.Equal(5, updates.Index!.Serial);
        Assert.Null(updates.CheckProblem);
        Assert.Contains("serial", LogText());
    }

    [Fact]
    public async Task TheSameSerialWithOtherContent_IsNotUsed()
    {
        var first = _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        await updates.CheckAsync(byUser: false);

        _releases.Publish(5, Plugin("mattermost", version: "0.3.0"));
        await updates.CheckAsync(byUser: false);

        Assert.Equal(new Version(0, 2, 0), updates.Index!.Plugins[0].Version);
        Assert.Equal(first, File.ReadAllBytes(IndexPath));
        Assert.Contains("serial", LogText());
    }

    [Fact]
    public async Task Start_ReadsTheSavedIndex_WithoutDownloading()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);

        var restarted = Create();
        restarted.Start();

        Assert.Equal(5, restarted.Index!.Serial);
        Assert.Equal(1, _releases.IndexRequests);
    }

    [Fact]
    public async Task Start_ChecksTheSavedSignatureAgain()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        File.WriteAllText(IndexPath, File.ReadAllText(IndexPath).Replace("0.2.0", "0.9.0"));

        var restarted = Create();
        restarted.Start();

        Assert.Null(restarted.Index);
        Assert.Contains("簽章", LogText());
    }

    [Fact]
    public async Task ABrokenStateFile_StillRemembersTheSerialOfTheSavedIndex()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        File.WriteAllText(StatePath, "{");

        var restarted = Create();
        restarted.Start();
        _releases.Publish(4, Plugin("mattermost", version: "0.1.0"));
        await restarted.CheckAsync(byUser: false);

        Assert.Equal(5, restarted.Index!.Serial);
    }

    [Fact]
    public async Task ADeletedStateFile_StillRemembersTheSerialOfTheSavedIndex()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        File.Delete(StatePath);

        var restarted = Create();
        restarted.Start();
        _releases.Publish(4, Plugin("mattermost", version: "0.1.0"));
        await restarted.CheckAsync(byUser: false);

        Assert.Equal(5, restarted.Index!.Serial);
    }

    [Fact]
    public async Task AFailedCheck_KeepsTheLastIndex_UntilACheckSucceeds()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        await updates.CheckAsync(byUser: false);

        _releases.Fail(PluginReleases.IndexAddress(Source), HttpStatusCode.ServiceUnavailable);
        await updates.CheckAsync(byUser: false);
        Assert.Equal("GitHub 回應錯誤（503）", updates.CheckProblem);
        Assert.Equal(5, updates.Index!.Serial);

        _releases.Publish(6, Plugin("mattermost", version: "0.3.0"));
        await updates.CheckAsync(byUser: false);
        Assert.Null(updates.CheckProblem);
        Assert.Equal(6, updates.Index.Serial);
    }

    [Fact]
    public async Task TheSignature_ComesFromTheReleaseTheIndexNames()
    {
        _releases.Publish(5, Plugin("mattermost"));

        await Create().CheckAsync(byUser: false);

        Assert.Equal(
            [PluginReleases.IndexAddress(Source), PluginReleases.SignatureAddress(Source, FakeReleases.TagOf(5))],
            _releases.Requests);
    }

    // 1.0.0 之前發布的 release-1，升級的電腦存的是這一份
    [Fact]
    public async Task TheTagUsedBefore100_IsStillRead()
    {
        _releases.PublishTagged(1, "release-1", Plugin("mattermost"));
        var updates = Create();

        await updates.CheckAsync(byUser: false);

        Assert.Null(updates.CheckProblem);
        Assert.Equal((1L, "release-1"), (updates.Index!.Serial, updates.Index.Tag));
    }

    [Fact]
    public async Task ATagThatIsNotARelease_IsNotFollowed()
    {
        var json = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = 1,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = 5,
            ["tag"] = "../../../evil",
            ["plugins"] = new JsonArray(),
        }.ToJsonString());
        _releases.Serve(PluginReleases.IndexAddress(Source), json);
        var updates = Create();

        await updates.CheckAsync(byUser: false);

        Assert.Equal("下載的資料沒有正確的簽章，沒有使用", updates.CheckProblem);
        Assert.Single(_releases.Requests);
    }

    [Fact]
    public async Task AnIndexSignedByAnotherKey_IsNotUsed()
    {
        var json = _releases.Publish(5, Plugin("mattermost"));
        _releases.Serve(PluginReleases.SignatureAddress(Source, FakeReleases.TagOf(5)), new FakeReleases().Sign(json));
        var updates = Create();

        await updates.CheckAsync(byUser: false);

        Assert.Null(updates.Index);
        Assert.Equal("下載的資料沒有正確的簽章，沒有使用", updates.CheckProblem);
        Assert.False(File.Exists(IndexPath));
    }

    [Fact]
    public async Task ANewerFormat_AsksForANewerApp()
    {
        var json = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = 2,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = 5,
            ["tag"] = FakeReleases.TagOf(5),
        }.ToJsonString());
        _releases.Serve(PluginReleases.IndexAddress(Source), json);
        _releases.Serve(PluginReleases.SignatureAddress(Source, FakeReleases.TagOf(5)), _releases.Sign(json));
        var updates = Create();

        await updates.CheckAsync(byUser: false);

        Assert.Equal("需要更新主程式才能檢查插件更新", updates.CheckProblem);
    }

    [Fact]
    public async Task AnIndexOver256KB_IsNotUsed()
    {
        _releases.Serve(PluginReleases.IndexAddress(Source), new byte[PluginIndex.MaxBytes + 1]);
        var updates = Create();

        await updates.CheckAsync(byUser: false);

        Assert.Equal("下載的資料沒有正確的簽章，沒有使用", updates.CheckProblem);
    }

    [Fact]
    public async Task FoundNothing_OnlyAfterTheUserAsked_AndTheCheckWorked()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();

        await updates.CheckAsync(byUser: false);
        Assert.False(updates.FoundNothing);

        await updates.CheckAsync(byUser: true);
        Assert.True(updates.FoundNothing);

        updates.ClearFoundNothing();
        Assert.False(updates.FoundNothing);

        _releases.Fail(PluginReleases.IndexAddress(Source), HttpStatusCode.ServiceUnavailable);
        await updates.CheckAsync(byUser: true);
        Assert.False(updates.FoundNothing);
    }

    [Fact]
    public async Task Changed_IsRaised_WhenACheckStartsAndEnds()
    {
        _releases.Publish(5, Plugin("mattermost"));
        var updates = Create();
        var seen = new List<bool>();
        updates.Changed += () => seen.Add(updates.IsChecking);

        await updates.CheckAsync(byUser: false);

        Assert.True(seen[0]);
        Assert.False(seen[^1]);
    }

    [Fact]
    public async Task TheTimes_AreSaved()
    {
        _releases.Publish(5, Plugin("mattermost"));
        await Create().CheckAsync(byUser: false);
        _time.Advance(TimeSpan.FromHours(1));
        _releases.Fail(PluginReleases.IndexAddress(Source), HttpStatusCode.ServiceUnavailable);
        await Create().CheckAsync(byUser: false);

        var saved = JsonNode.Parse(File.ReadAllText(StatePath))!;

        Assert.Equal(5, saved["HighestSerial"]!.GetValue<long>());
        Assert.Equal(Start + TimeSpan.FromHours(1), saved["LastCheckAttempt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(Start, saved["LastCheckSuccess"]!.GetValue<DateTimeOffset>());
    }

    public static TheoryData<string, string, bool> Errors() => new()
    {
        { "連不上", "連不到 GitHub，請確認網路", true },
        { "沒有進度", "連不到 GitHub，請確認網路", true },
        { "整次逾時", "連不到 GitHub，請確認網路", true },
        { "憑證", "GitHub 的憑證有問題，沒有連線", false },
        { "407", "公司的 proxy 擋住了連線", false },
        { "404", "GitHub 上找不到插件的資料", false },
        { "503", "GitHub 回應錯誤（503）", false },
        { "不是 https", "下載的網址不安全，沒有下載", false },
        { "簽章", "下載的資料沒有正確的簽章，沒有使用", false },
        { "新格式", "需要更新主程式才能檢查插件更新", false },
        { "太大", "下載的插件檔不完整或被改過，沒有使用", false },
        { "雜湊", "下載的插件檔不完整或被改過，沒有使用", false },
        { "插件檔", PluginPackage.NotAPlugin, false },
        { "壓縮資料壞了", PluginPackage.NotAPlugin, false },
        { "Stage", "插件存不進去：磁碟空間不夠", false },
        { "磁碟滿了", "插件存不進去：磁碟空間不夠", false },
        { "認不得的硬碟錯誤", "插件存不進去，詳細內容在 log", false },
        { "其他", "發生沒有預期的錯誤，詳細內容在 log", false },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void UpdateErrors_ExplainEachProblem(string what, string reason, bool isNetwork)
    {
        var diskFull = new IOException("磁碟滿了", unchecked((int)0x80070070));
        Exception error = what switch
        {
            "連不上" => new DownloadException(DownloadFailure.Network, "x", network: NetworkProblem.Unreachable),
            "沒有進度" => new DownloadException(DownloadFailure.Network, "x", network: NetworkProblem.Stalled),
            "整次逾時" => new DownloadException(DownloadFailure.Network, "x", network: NetworkProblem.TimedOut),
            "憑證" => new DownloadException(DownloadFailure.Certificate, "x"),
            "407" => new DownloadException(DownloadFailure.Http, "x", 407),
            "404" => new DownloadException(DownloadFailure.Http, "x", 404),
            "503" => new DownloadException(DownloadFailure.Http, "x", 503),
            "不是 https" => new DownloadException(DownloadFailure.UnsafeAddress, "x"),
            "簽章" => new PluginIndexException(IndexProblem.BadSignature, "x"),
            "新格式" => new PluginIndexException(IndexProblem.NewerFormat, "x"),
            "太大" => new DownloadException(DownloadFailure.TooLarge, "x"),
            "雜湊" => new DownloadException(DownloadFailure.HashMismatch, "x"),
            "插件檔" => new PluginPackageException(PluginPackage.NotAPlugin),
            "壓縮資料壞了" => new InvalidDataException("x"),
            "Stage" => new PluginInstallException("插件存不進去：磁碟空間不夠", diskFull),
            "磁碟滿了" => diskFull,
            "認不得的硬碟錯誤" => new IOException("x"),
            "其他" => new InvalidOperationException("x"),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, null),
        };

        Assert.Equal(reason, UpdateErrors.Reason(error));
        Assert.Equal(isNetwork, UpdateErrors.IsNetwork(error));
    }
}
