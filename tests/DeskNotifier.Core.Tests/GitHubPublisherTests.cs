using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

public sealed class GitHubPublisherTests : IDisposable
{
    private const string HostRepo = "owner/desk-notifier";
    private const string PluginsRepo = "owner/desk-notifier-plugins";
    private const string Head = "1111111111111111111111111111111111111111";
    private const string DeskKitHead = "3f2a9c1e00000000000000000000000000000000";
    private const string RunList = $"gh run list --repo {HostRepo} --workflow release-check.yml --limit 20 --json databaseId,headBranch,headSha,status,conclusion,url";
    private const string Publish = $"gh release edit v0.5.1 --repo {HostRepo} --draft=false --latest";
    private const string Rerun = $"gh run rerun 7 --repo {HostRepo} --failed";
    private const string CheckHost = "dotnet run --project src/DeskNotifier.Release -- check-published --host --expect v0.5.1";
    private const string CheckPlugins = "dotnet run --project src/DeskNotifier.Release -- check-published --expect 5";

    private static readonly string[] HostFiles = ["host-index.json", "host-index.json.sig", "DeskNotifierApp-win-Setup.exe"];
    private static readonly string[] PluginFiles = ["plugin-index.json", "plugin-index.json.sig", "Mattermost-0.4.1.dnplugin", "release-notes.md"];

    private const string MacRunList = $"gh run list --repo {HostRepo} --workflow package-macos.yml --limit 20 --json databaseId,headBranch,headSha,status,conclusion,url";

    private readonly ScriptedShell _shell = new();
    private readonly DirectoryInfo _downloads = Directory.CreateTempSubdirectory("desk-notifier-mac-");
    private readonly StringWriter _output = new();
    private readonly List<string> _questions = [];
    private readonly List<TimeSpan> _waits = [];
    private bool _answer = true;
    private int _checks;
    private TimeSpan _switchesAfter;

    public GitHubPublisherTests()
    {
        _shell.Respond(RunList, (0, "[]"));
    }

    private static string Local => Path.Combine(Path.GetTempPath(), "desk-notifier");

    private static string Released => Path.Combine(Local, "artifacts", "releases", "v0.5.1");

    private static string Notes => Path.Combine(Released, "release-notes.md");

    private TimeSpan Waited => _waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait);

    public void Dispose()
    {
        _output.Dispose();
        _downloads.Delete(recursive: true);
    }

    // 證明要對得上 repo、workflow、main 和這次發布的 commit，少一項別人打包的檔案就混得進來
    [Fact]
    public async Task DownloadMac_WaitsForThePackages_AndVerifiesWhereEachCameFrom()
    {
        File.WriteAllText(Path.Combine(_downloads.FullName, "a.pkg"), "a");
        File.WriteAllText(Path.Combine(_downloads.FullName, "b.zip"), "b");
        _shell.Respond(MacRunList, (0, Runs(Run(7, "in_progress", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, "in_progress", "")), (0, Run(7)));

        await Publisher().DownloadMacAsync(Mac("a.pkg", "b.zip"));

        Assert.Equal(
            [
                MacRunList,
                $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs",
                $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs",
                $"gh run download 7 --repo {HostRepo} --name macos-packages --dir {_downloads.FullName}",
                Verify("a.pkg"),
                Verify("b.zip"),
            ],
            _shell.Commands);
    }

    [Fact]
    public async Task DownloadMac_FromSomewhereElse_Stops()
    {
        File.WriteAllText(Path.Combine(_downloads.FullName, "a.pkg"), "a");
        _shell.Respond(MacRunList, (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));
        _shell.Respond("gh attestation verify", (1, "no attestations found"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Contains("a.pkg", error.Message);
        Assert.Contains("no attestations found", error.Message);
    }

    [Fact]
    public async Task DownloadMac_FileMissing_Stops()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        Assert.Contains("a.pkg", (await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")))).Message);
    }

    // 每次合併都會打包，只有別的 commit 的話，不能拿來用
    [Fact]
    public async Task DownloadMac_OnlyAnotherCommitWasPackaged_SaysHowToPackageThisOne()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7).Replace(Head, DeskKitHead, StringComparison.Ordinal))));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Contains("package-macos.yml", error.Message);
        Assert.Contains("--macos", error.Message);
        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh run download", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadMac_PackagingFailed_Stops_AndNoMachine_Reruns()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, Run(7, conclusion: "failure", attempt: 2)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Equal(1, _shell.Commands.Count(command => command == Rerun));
        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", error.Message);
        Assert.DoesNotContain("正式版", error.Message);
    }

    [Fact]
    public async Task PublishHost_RunsTheStepsInOrder_AndPublishesAfterTheCheckPasses()
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, "in_progress", "")), (0, Run(7)));

        await Publisher().PublishHostAsync(Host());

        Assert.Equal(
            [
                RunList,
                $"git tag -a v0.5.1 -m deskkit {DeskKitHead}",
                "git push origin v0.5.1",
                $"gh release create v0.5.1 --repo {HostRepo} --verify-tag --draft --title v0.5.1 --notes-file {Notes} {Uploaded(HostFiles)}",
                RunList,
                $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs",
                $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs",
                Publish,
            ],
            _shell.Commands);
        Assert.All(_shell.Folders, folder => Assert.Equal(Local, folder));
        Assert.Equal(1, _checks);
        var question = Assert.Single(_questions);
        Assert.Contains("v0.5.1", question);
        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", _output.ToString());
    }

    [Fact]
    public async Task PublishHost_IgnoresAnOlderCheckOnTheSameCommit()
    {
        var old = Run(5, conclusion: "failure");
        _shell.Respond(RunList, (0, Runs(old)), (0, Runs(old)), (0, Runs(Run(9, "queued", ""), old)));
        _shell.Respond("gh run view 9", (0, Run(9)));

        await Publisher().PublishHostAsync(Host());

        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh run view 5", StringComparison.Ordinal));
        Assert.Contains(Publish, _shell.Commands);
    }

    [Fact]
    public async Task PublishHost_CheckFails_DoesNotPublish_AndSaysHowToStartOver()
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, conclusion: "failure")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", error.Message);
        AssertStartOver(error.Message);
        Assert.DoesNotContain(Publish, _shell.Commands);
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task PublishHost_NoMachineForMacOS_RerunsIt_ThenPublishes()
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));

        // 剛要求重跑時，GitHub 會先回上一次的結果
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, NoMachine(1)), (0, Run(7, "in_progress", "", attempt: 2)), (0, Run(7, attempt: 2)));

        await Publisher().PublishHostAsync(Host());

        Assert.Equal(1, _shell.Commands.Count(command => command == Rerun));
        Assert.InRange(_shell.Commands.IndexOf(Rerun), 0, _shell.Commands.IndexOf(Publish));
        Assert.Contains("macos-latest", _output.ToString());
    }

    [Fact]
    public async Task PublishHost_StillNoMachineAfterThreeReruns_KeepsTheDraft_AndSaysHowToGoOn()
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, NoMachine(2)), (0, NoMachine(3)), (0, NoMachine(4)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Equal(3, _shell.Commands.Count(command => command == Rerun));
        Assert.Contains("macos-latest", error.Message);
        AssertGoOn(error.Message);
        Assert.DoesNotContain(Publish, _shell.Commands);
    }

    [Fact]
    public async Task PublishHost_CannotRerun_KeepsTheDraft_AndSaysHowToGoOn()
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)));
        _shell.Respond("gh run rerun 7", (1, "connection reset"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Contains("connection reset", error.Message);
        AssertGoOn(error.Message);
    }

    // 有一台真的沒過，或有人自己取消，都不是電腦不夠
    [Theory]
    [InlineData("failure", 15)]
    [InlineData("cancelled", 0)]
    public async Task PublishHost_CheckStopsForAnotherReason_DoesNotRerun(string conclusion, int steps)
    {
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, conclusion: conclusion, jobs: [Job("windows-latest", conclusion, steps), Job("macos-latest", "cancelled", 0)])));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        AssertStartOver(error.Message);
        Assert.DoesNotContain(Rerun, _shell.Commands);
    }

    [Fact]
    public async Task PublishHost_CheckNeverStarts_Stops()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Contains("Release check", error.Message);
        AssertStartOver(error.Message);
        Assert.Equal(31, _shell.Commands.Count(command => command == RunList));
        Assert.Equal(30, _waits.Count);
        Assert.DoesNotContain(Publish, _shell.Commands);
    }

    [Fact]
    public async Task PublishHost_CannotAskGitHubForAWhile_KeepsWaiting()
    {
        _shell.Respond(RunList, (0, "[]"), (1, "connection reset"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (1, "connection reset"), (0, Run(7)));

        await Publisher().PublishHostAsync(Host());

        Assert.Contains(Publish, _shell.Commands);
        Assert.Contains("connection reset", _output.ToString());
    }

    [Fact]
    public async Task PublishHost_MaintainerSaysNo_LeavesTheDraft()
    {
        _answer = false;
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Contains("草稿", error.Message);
        Assert.Contains(Publish, error.Message);
        AssertStartOver(error.Message);
        Assert.DoesNotContain(Publish, _shell.Commands);
        Assert.Equal(0, _checks);
    }

    [Fact]
    public async Task PublishHost_PushFails_SaysToDeleteTheLocalTag()
    {
        _shell.Respond("git push origin v0.5.1", (1, "! [rejected] v0.5.1 -> v0.5.1 (already exists)"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Contains("rejected", error.Message);
        Assert.Contains("git tag -d v0.5.1", error.Message);
        Assert.Contains(Released, error.Message);
        Assert.DoesNotContain("gh release delete", error.Message);
        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh release create", StringComparison.Ordinal));
    }

    // git 推的時候會開一個小程式拿登入資料。2026-12-29 發布 1.3.1 時它一打開就當掉，再推一次就過了
    [Fact]
    public async Task PublishHost_PushFailsOnce_PushesAgain()
    {
        _shell.Respond("git push origin v0.5.1", (1, "sh.exe: *** fatal error - add_item failed\nStack trace:\nfatal: could not read Username"), (0, ""));
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        await Publisher().PublishHostAsync(Host());

        Assert.Equal(2, _shell.Commands.Count(command => command == "git push origin v0.5.1"));
        Assert.Contains(Publish, _shell.Commands);
        Assert.Contains("5 秒後再推一次：fatal: could not read Username", _output.ToString());
        Assert.DoesNotContain("Stack trace", _output.ToString());
    }

    [Fact]
    public async Task PublishHost_PushKeepsFailing_StopsAfterFourTries()
    {
        _shell.Respond("git push origin v0.5.1", (1, "fatal: could not read Username"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Equal(4, _shell.Commands.Count(command => command == "git push origin v0.5.1"));
        Assert.Equal(TimeSpan.FromSeconds(15), Waited);
        Assert.Contains("推標籤失敗：fatal: could not read Username", error.Message);
    }

    [Fact]
    public async Task PublishHost_CheckPublishedFailsOnce_TriesAgain()
    {
        _switchesAfter = TimeSpan.FromSeconds(1);
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        await Publisher().PublishHostAsync(Host());

        Assert.Equal(2, _checks);
        Assert.Contains($"{Waited.TotalSeconds:0} 秒後再試一次", _output.ToString());
    }

    [Fact]
    public async Task PublishHost_CheckPublishedAlwaysFails_SaysTheReleaseIsAlreadyPublic()
    {
        _switchesAfter = TimeSpan.MaxValue;
        _shell.Respond(RunList, (0, "[]"), (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishHostAsync(Host()));

        Assert.Equal(TimeSpan.FromMinutes(5), Waited);
        Assert.Contains("已經改成正式版", error.Message);
        Assert.Contains("等了 5 分鐘", error.Message);
        Assert.Contains("目前發布的是 v0.5.0", error.Message);
        Assert.Contains(CheckHost, error.Message);
        Assert.DoesNotContain("gh release delete", error.Message);
    }

    [Fact]
    public async Task PublishPlugins_CreatesADraftOnTheCommit_ThenPublishes()
    {
        await Publisher().PublishPluginsAsync(Plugins());

        var released = Path.Combine(Local, "artifacts", "releases", "2026.12.11");
        Assert.Equal(
            [
                $"gh release create 2026.12.11 --repo {PluginsRepo} --target {Head} --draft --title 插件 2026.12.11 --notes-file {Path.Combine(released, "release-notes.md")} "
                    + string.Join(' ', PluginFiles.Select(file => Path.Combine(released, file))),
                $"gh release edit 2026.12.11 --repo {PluginsRepo} --draft=false --latest",
            ],
            _shell.Commands);
        Assert.Equal(1, _checks);
        Assert.Contains("2026.12.11", Assert.Single(_questions));
    }

    [Fact]
    public async Task PublishPlugins_LatestAddressSwitchesAfterThreeMinutes_StillSucceeds()
    {
        _switchesAfter = TimeSpan.FromMinutes(3);

        await Publisher().PublishPluginsAsync(Plugins());

        Assert.Contains("最多等 5 分鐘", _output.ToString());
    }

    [Fact]
    public async Task PublishPlugins_CheckPublishedAlwaysFails_PrintsTheCommandToCheckAgain()
    {
        _switchesAfter = TimeSpan.MaxValue;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishPluginsAsync(Plugins()));

        Assert.Contains(CheckPlugins, error.Message);
    }

    [Fact]
    public async Task PublishPlugins_MaintainerSaysNo_LeavesTheDraft()
    {
        _answer = false;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publisher().PublishPluginsAsync(Plugins()));

        Assert.Contains($"gh release edit 2026.12.11 --repo {PluginsRepo} --draft=false --latest", error.Message);
        Assert.Contains($"gh release delete 2026.12.11 --repo {PluginsRepo} --yes", error.Message);
        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh release edit", StringComparison.Ordinal));
        Assert.Equal(0, _checks);
    }

    [Fact]
    public void CheckSignedIn_SignedIn_Passes()
    {
        Publisher().CheckSignedIn();

        Assert.Equal(["gh auth status --hostname github.com"], _shell.Commands);
    }

    [Fact]
    public void CheckSignedIn_NotSignedIn_SaysHowToSignIn()
    {
        _shell.Respond("gh auth status", (1, "You are not logged into any GitHub hosts."));

        var error = Assert.Throws<InvalidOperationException>(() => Publisher().CheckSignedIn());

        Assert.Contains("gh auth login", error.Message);
    }

    [Fact]
    public void PushedCommit_ReturnsHead()
    {
        RespondPushed();

        Assert.Equal(Head, Publisher().PushedCommit(Local));
        Assert.Contains("git fetch origin main", _shell.Commands);
    }

    [Theory]
    [InlineData("git rev-parse --abbrev-ref HEAD", "feature/x", "feature/x")]
    [InlineData("git status --porcelain", " M README.md", "沒 commit")]
    [InlineData("git rev-parse origin/main", "2222222222222222222222222222222222222222", "origin/main")]
    public void PushedCommit_NotReady_Stops(string command, string output, string expected)
    {
        RespondPushed();
        _shell.Respond(command, (0, output + "\n"));

        var error = Assert.Throws<InvalidOperationException>(() => Publisher().PushedCommit(Local));

        Assert.Contains(expected, error.Message);
    }

    private static string Run(long id, string status = "completed", string conclusion = "success", int attempt = 1, params string[] jobs) =>
        $$"""{"databaseId":{{id}},"attempt":{{attempt}},"headBranch":"v0.5.1","headSha":"{{Head}}","status":"{{status}}","conclusion":"{{conclusion}}","url":"https://github.com/owner/desk-notifier/actions/runs/{{id}}","jobs":[{{string.Join(',', jobs)}}]}""";

    private static string Job(string name, string conclusion, int steps) =>
        $$"""{"name":"{{name}}","conclusion":"{{conclusion}}","steps":[{{string.Join(',', Enumerable.Repeat("{}", steps))}}]}""";

    // GitHub 的電腦不夠時，等 15 分鐘就取消，一個步驟都沒跑
    private static string NoMachine(int attempt) =>
        Run(7, conclusion: "failure", attempt: attempt, jobs: [Job("windows-latest", "success", 11), Job("macos-latest", "cancelled", 0)]);

    private static string Runs(params string[] runs) => $"[{string.Join(',', runs)}]";

    private static string Uploaded(IEnumerable<string> files) => string.Join(' ', files.Select(file => Path.Combine(Released, file)));

    private static void AssertStartOver(string message)
    {
        Assert.Contains($"gh release delete v0.5.1 --repo {HostRepo} --cleanup-tag --yes", message);
        Assert.Contains("git push origin :refs/tags/v0.5.1", message);
        Assert.Contains("git tag -d v0.5.1", message);
        Assert.Contains(Released, message);
    }

    // 簽好的草稿還能用，接著做就好
    private static void AssertGoOn(string message)
    {
        Assert.Contains(Rerun, message);
        Assert.Contains(Publish, message);
        Assert.DoesNotContain("gh release delete", message);
        Assert.DoesNotContain("git tag -d", message);
    }

    private void RespondPushed()
    {
        _shell.Respond("git rev-parse --abbrev-ref HEAD", (0, "main\n"));
        _shell.Respond("git rev-parse HEAD", (0, $"{Head}\n"));
        _shell.Respond("git rev-parse origin/main", (0, $"{Head}\n"));
    }

    private GitHubPublisher Publisher() => new(
        _shell,
        _output,
        question =>
        {
            _questions.Add(question);
            return _answer;
        },
        delay =>
        {
            _waits.Add(delay);
            return Task.CompletedTask;
        });

    private MacDownload Mac(params string[] files) => new(HostRepo, Local, Head, _downloads.FullName, files);

    private string Verify(string file) =>
        $"gh attestation verify {Path.Combine(_downloads.FullName, file)} --repo {HostRepo} --signer-workflow {HostRepo}/.github/workflows/package-macos.yml --source-ref refs/heads/main --source-digest {Head} --deny-self-hosted-runners";

    private HostUpload Host() => new(HostRepo, Local, "v0.5.1", Head, DeskKitHead, Released, Notes, HostFiles, CheckPublishedAsync, CheckHost);

    private PluginUpload Plugins()
    {
        var released = Path.Combine(Local, "artifacts", "releases", "2026.12.11");
        return new(PluginsRepo, Local, "2026.12.11", Head, released, Path.Combine(released, "release-notes.md"), PluginFiles, CheckPublishedAsync, CheckPlugins);
    }

    private Task CheckPublishedAsync()
    {
        _checks++;
        if (Waited < _switchesAfter) throw new InvalidOperationException("目前發布的是 v0.5.0，不是 v0.5.1。");
        return Task.CompletedTask;
    }

    /// <summary>假的 git 和 gh：記下每個指令，照開頭比對回應。同一個開頭有好幾個回應時照順序用，用到最後一個就一直回它。</summary>
    private sealed class ScriptedShell : IReleaseShell
    {
        private readonly List<(string Prefix, Queue<(int ExitCode, string Output)> Outputs)> _responses = [];

        public List<string> Commands { get; } = [];

        public List<string> Folders { get; } = [];

        public void Respond(string prefix, params (int ExitCode, string Output)[] outputs) =>
            _responses.Insert(0, (prefix, new Queue<(int ExitCode, string Output)>(outputs)));

        public (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder)
        {
            var command = $"{file} {string.Join(' ', arguments)}";
            Commands.Add(command);
            Folders.Add(folder);
            foreach (var (prefix, outputs) in _responses)
            {
                if (command.StartsWith(prefix, StringComparison.Ordinal)) return outputs.Count > 1 ? outputs.Dequeue() : outputs.Peek();
            }

            return (0, "");
        }
    }
}
