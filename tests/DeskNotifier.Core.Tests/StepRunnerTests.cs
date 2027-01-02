using DeskKit.Core.Updates;
using DeskNotifier.Release;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class StepRunnerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-steps-");
    private readonly StringWriter _screen = new();
    private readonly StringWriter _log = new();
    private readonly FakeTimeProvider _time = new();
    private readonly List<string> _ran = [];
    private readonly Dictionary<string, Queue<Exception?>> _results = [];
    private ReleaseProgress _progress = new() { AutoRetry = true };

    private string[] Lines => _screen.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    public void Dispose()
    {
        _screen.Dispose();
        _log.Dispose();
        _root.Delete(recursive: true);
    }

    // 防毒和索引會短暫開著剛寫好的檔案。發布做到一半不能因為這樣停下來
    [Fact]
    public void Progress_IsSaved_EvenWhenTheFileIsBrieflyInUse()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而換不掉");
        _progress.Save(_root.FullName);
        _progress.Tag = "v9.9.9";

        using (var held = new FileStream(Path.Combine(_root.FullName, ReleaseProgress.FileName), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // 新的內容寫在旁邊的檔案，接著要換掉開著的那一個。這時候才放開
            var release = new Thread(() =>
            {
                while (Directory.GetFiles(_root.FullName).Length < 2) Thread.Yield();
                held.Dispose();
            });
            release.Start();
            _progress.Save(_root.FullName);
            release.Join();
        }

        Assert.Equal("v9.9.9", ReleaseProgress.Read(_root.FullName)!.Tag);
        Assert.Equal([ReleaseProgress.FileName], Directory.GetFiles(_root.FullName).Select(Path.GetFileName));
    }

    [Fact]
    public async Task EveryStep_IsOneLine_WithItsTime()
    {
        await RunAsync();

        Assert.Equal(
            [
                "  1/3  檢查環境          完成     0:05",
                "  2/3  執行測試          完成     0:05",
                "  3/3  上傳檔案          完成     0:05",
            ],
            Lines);
        Assert.Equal(["check", "test", "upload"], _progress.Done);
    }

    [Fact]
    public async Task FailedStep_IsRetriedOnce_ThenGoesOn()
    {
        Fail("test", new InvalidOperationException("第一次沒過"), null);
        Fail("upload", new InvalidOperationException("斷線"), null);

        await RunAsync();

        // 每一步分開算，前一步用掉了，這一步還有一次
        Assert.Equal(["check", "clean test", "test", "clean test", "test", "upload", "upload"], _ran);
        Assert.Equal(
            [
                "  1/3  檢查環境          完成     0:05",
                "  2/3  執行測試          失敗     0:05",
                "       自動重試          完成     0:05",
                "  3/3  上傳檔案          失敗     0:05",
                "       自動重試          完成     0:05",
            ],
            Lines);
        Assert.Null(_progress.Failure);
    }

    [Fact]
    public async Task StillFailing_Stops_AndSaysWhy()
    {
        Fail("upload", new ReleaseProblem("連線中斷", details: "一長串輸出"), new ReleaseProblem("連線中斷", "確認網路。", "一長串輸出"));

        await Assert.ThrowsAsync<ReleaseProblem>(() => RunAsync());

        Assert.Equal(new StepFailure("upload", 3, 3, "上傳檔案", "連線中斷", 1, "草稿未完成", "確認網路。"), _progress.Failure);
        Assert.Equal(["       原因      連線中斷", "       處理方式  確認網路。"], Lines[^2..]);

        // 輸出只進紀錄檔
        Assert.DoesNotContain("一長串輸出", _screen.ToString());
        Assert.Contains("一長串輸出", _log.ToString());
    }

    [Fact]
    public async Task WithoutAutoRetry_StopsAtTheFirstFailure()
    {
        _progress.AutoRetry = false;
        Fail("test", new InvalidOperationException("沒過"), null);

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());

        Assert.Equal(["check", "clean test", "test"], _ran);
        Assert.Equal(0, _progress.Failure!.Retries);
        Assert.Equal("看紀錄檔。", _progress.Failure.Help);
    }

    // 沒有登入這種要先處理，馬上重跑一定還是失敗。斷線的話值得再試
    [Fact]
    public async Task CheckStep_IsRetriedOnlyForTemporaryProblems()
    {
        Fail("check", new InvalidOperationException("沒有登入"), null);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());
        Assert.Equal(["check"], _ran);

        foreach (var temporary in new Exception[] { new ReleaseProblem("連不上", isTemporary: true), new InvalidOperationException("抓不到", new DownloadException(DownloadFailure.Network, "逾時")) })
        {
            _ran.Clear();
            _progress = new() { AutoRetry = true };
            Fail("check", temporary, null);
            await RunAsync();
            Assert.Equal(["check", "check", "clean test", "test", "upload"], _ran);
        }
    }

    // 視窗關掉之後再打開：前面做好的不重來，檢查環境要再做一次
    [Fact]
    public async Task Resume_SkipsWhatIsDone()
    {
        Fail("upload", new InvalidOperationException("斷線"), new InvalidOperationException("斷線"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());
        Start();

        await RunAsync(ReleaseStart.Resume);

        Assert.Equal(["check", "upload"], _ran);
        Assert.Equal(["  1/3  檢查環境          完成     0:05", "  2/3  執行測試          已完成", "  3/3  上傳檔案          完成     0:05"], Lines);
    }

    [Fact]
    public async Task Again_ShowsOnlyTheStepThatFailed_AndAsksAgainInsteadOfRetryingByItself()
    {
        var down = new InvalidOperationException("斷線");
        Fail("upload", down, down, down, null);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());
        Start();

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync(ReleaseStart.Again));

        Assert.Equal(["check", "upload"], _ran);
        Assert.Equal("       重試              失敗     0:05", Lines[0]);
        Assert.Equal(2, _progress.Failure!.Retries);
        Start();

        await RunAsync(ReleaseStart.Again);

        Assert.Equal(["       重試              完成     0:05"], Lines);
        Assert.Null(_progress.Failure);
    }

    [Fact]
    public async Task Again_ShowsTheCheck_WhenItFails()
    {
        Fail("upload", new InvalidOperationException("斷線"), new InvalidOperationException("斷線"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());
        Start();
        Fail("check", new InvalidOperationException("沒有登入"));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync(ReleaseStart.Again));

        Assert.StartsWith("  1/3  檢查環境          失敗", Lines[0]);
        Assert.Equal("檢查環境", _progress.Failure!.Name);
        Assert.Equal(["check"], _ran);
    }

    [Fact]
    public async Task FailedTests_AreRemembered()
    {
        Fail("test", new ReleaseProblem("2 個測試沒過", failedTests: ["A.One", "A.Two"]), new ReleaseProblem("1 個測試沒過", failedTests: ["A.Two"]));

        await Assert.ThrowsAsync<ReleaseProblem>(() => RunAsync());

        Assert.Equal(["A.One", "A.Two"], _progress.FailedTests);
        Assert.Equal("                 A.Two", Lines[^2]);
    }

    [Fact]
    public async Task Summary_HasTheFiveLinesInOrder()
    {
        Fail("upload", new InvalidOperationException("連線中斷"), new InvalidOperationException("連線中斷"));
        _progress.Log = @"artifacts\releases\logs\host-0102-1530.log";
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => RunAsync());
        using var summary = new StringWriter();

        StepRunner.Summarize(ReleaseProgress.Read(_root.FullName)!, summary);

        Assert.Equal(
            [
                "發布未完成",
                "失敗步驟  3/3 上傳檔案",
                "原因      連線中斷（已重試 1 次）",
                "目前狀態  草稿未完成",
                "處理方式  看紀錄檔。",
                "          重新執行 release.bat，選擇「接著做」。",
                @"紀錄檔    artifacts\releases\logs\host-0102-1530.log",
            ],
            summary.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    // 正在做的那一行每秒更新。做完的瞬間計時器又響的話，不能蓋掉結果
    [Fact]
    public void RunningStep_ShowsTheElapsedTime()
    {
        var board = new StepBoard(_screen, _time, isLive: true);

        var row = board.Start(3, 11, "執行測試");
        _time.Advance(TimeSpan.FromSeconds(1));
        _time.Advance(TimeSpan.FromSeconds(61));
        row.Done();
        _time.Advance(TimeSpan.FromSeconds(5));

        var shown = _screen.ToString().Split('\r');
        Assert.Equal(" 3/11  執行測試          執行中   0:00", shown[1]);
        Assert.Equal(" 3/11  執行測試          執行中   0:01", shown[2]);
        Assert.Equal(" 3/11  執行測試          完成     1:02" + Environment.NewLine, string.Join('\r', shown[^(Environment.NewLine.Length == 2 ? 2 : 1)..]));
    }

    private void Fail(string step, params Exception?[] results) => _results[step] = new(results);

    // 像重新打開一次：只剩存下來的進度
    private void Start()
    {
        _progress = ReleaseProgress.Read(_root.FullName)!;
        _ran.Clear();
        _screen.GetStringBuilder().Clear();
    }

    private Task RunAsync(ReleaseStart start = ReleaseStart.New) => new StepRunner(new StepBoard(_screen, _time, isLive: false), _log, _progress, _root.FullName).RunAsync(
        [
            Step("check", "檢查環境") with { Retry = StepRetry.OnlyTemporary, AlwaysRuns = true },
            Step("test", "執行測試") with { CleanUp = () => _ran.Add("clean test") },
            Step("upload", "上傳檔案"),
        ],
        start,
        () => "草稿未完成");

    private ReleaseStep Step(string id, string name) => new(id, name, "看紀錄檔。", () =>
    {
        _ran.Add(id);
        _time.Advance(TimeSpan.FromSeconds(5));
        return _results.TryGetValue(id, out var results) && results.TryDequeue(out var result) && result is not null ? Task.FromException(result) : Task.CompletedTask;
    });
}
