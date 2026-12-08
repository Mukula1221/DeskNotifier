using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

public sealed class HostApplyLogTests : IDisposable
{
    private const string NotApplied = "新版換不上去，詳細內容在 log";

    private static readonly Version Old = new(0, 5, 0);
    private static readonly Version New = new(0, 5, 1);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");

    public void Dispose() => _data.Delete(recursive: true);

    private HostApplyLog Open() => HostApplyLog.Open(_data.FullName);

    // 每次啟動都重新打開，像 Program.Main 一樣
    private HostApplyLog FailOnce()
    {
        Open().MarkApplying(New);
        var log = Open();
        log.RecordStart(Old);
        return log;
    }

    [Fact]
    public void RecordStart_ClearsTheRecord_WhenTheNewVersionIsRunning()
    {
        Open().MarkApplying(New);

        var log = Open();
        log.RecordStart(New);

        Assert.Null(log.Apply);
        Assert.Null(Open().Apply);
    }

    // 每次啟動都會呼叫，第一次安裝時資料資料夾還不存在，不能在 AppServices 之前建立任何檔案
    [Fact]
    public void RecordStart_WithNothingRecorded_WritesNothing()
    {
        var missing = Path.Combine(_data.FullName, "not-yet");

        HostApplyLog.Open(missing).RecordStart(Old);
        Open().RecordStart(Old);

        Assert.False(Directory.Exists(missing));
        Assert.False(File.Exists(Path.Combine(_data.FullName, HostUpdates.StateFileName)));
    }

    [Fact]
    public void RecordStart_CountsAFailure_WhenTheOldVersionIsStillRunning()
    {
        var log = FailOnce();

        Assert.Equal(new HostApply(New, 1, NotApplied, InProgress: false), log.Apply);
    }

    [Fact]
    public void RecordStart_DoesNothing_WhenNothingWasBeingApplied()
    {
        var log = Open();

        log.RecordStart(Old);

        Assert.Null(log.Apply);
    }

    [Fact]
    public void RecordStart_ClearsAnOldFailure_OnceThatVersionRuns()
    {
        FailOnce();

        var log = Open();
        log.RecordStart(New);

        Assert.Null(log.Apply);
    }

    [Fact]
    public void ThreeFailures_StopAutomaticApplying_ButNotTheUsers()
    {
        for (var i = 0; i < 3; i++) FailOnce();

        var log = Open();

        Assert.Equal(3, log.Apply!.Failures);
        Assert.False(log.MayApply(New, byUser: false));
        Assert.True(log.MayApply(New, byUser: true));
    }

    [Fact]
    public void TwoFailures_StillApplyAutomatically()
    {
        FailOnce();
        FailOnce();

        Assert.True(Open().MayApply(New, byUser: false));
    }

    [Fact]
    public void AnotherVersion_StartsCountingAgain()
    {
        for (var i = 0; i < 3; i++) FailOnce();

        Assert.True(Open().MayApply(new Version(0, 5, 2), byUser: false));
    }

    [Fact]
    public void MarkApplying_KeepsTheFailuresOfTheSameVersion()
    {
        FailOnce();

        var log = Open();
        log.MarkApplying(New);

        Assert.Equal(new HostApply(New, 1, NotApplied, InProgress: true), log.Apply);
    }

    [Fact]
    public void RecordFailure_OnlyCountsWhenAsked()
    {
        var log = Open();

        log.RecordFailure(New, "資料備份不了：磁碟空間不夠", counts: false);
        Assert.Equal(new HostApply(New, 0, "資料備份不了：磁碟空間不夠", InProgress: false), log.Apply);

        log.RecordFailure(New, "資料備份不了：磁碟空間不夠", counts: true);
        Assert.Equal(1, Open().Apply!.Failures);
    }

    [Fact]
    public void TheRecord_SharesTheFileWithHostUpdates()
    {
        Open().MarkApplying(New);

        var state = new DeskKit.Core.Storage.JsonStore<HostUpdateState>(Path.Combine(_data.FullName, HostUpdates.StateFileName), HostUpdateState.Empty);

        Assert.Equal(New, state.Current.Apply!.Target);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), "資料備份不了：磁碟空間不夠")]
    [InlineData(0, "資料備份不了，詳細內容在 log")]
    public void BackupProblem_ExplainsTheDiskError(int hResult, string problem)
    {
        Assert.Equal(problem, HostApplyLog.BackupProblem(new IOException("x", hResult)));
    }
}
