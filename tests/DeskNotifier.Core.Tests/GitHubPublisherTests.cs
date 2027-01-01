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
    private const string View = $"gh release view v0.5.1 --repo {HostRepo} --json isDraft,assets";
    private const string PushTag = "git push origin v0.5.1";

    private static readonly string[] HostFiles = ["host-index.json", "host-index.json.sig", "DeskNotifierApp-win-Setup.exe"];
    private static readonly string[] PluginFiles = ["plugin-index.json", "plugin-index.json.sig", "Mattermost-0.4.1.dnplugin", "release-notes.md"];

    private const string MacRunList = $"gh run list --repo {HostRepo} --workflow package-macos.yml --limit 20 --json databaseId,headBranch,headSha,status,conclusion,url";

    private readonly ScriptedShell _shell = new();
    private readonly DirectoryInfo _downloads = Directory.CreateTempSubdirectory("desk-notifier-mac-");
    private readonly StringWriter _output = new();
    private readonly List<TimeSpan> _waits = [];
    private readonly List<long> _found = [];
    private int _checks;
    private TimeSpan _switchesAfter;

    public GitHubPublisherTests()
    {
        _shell.Respond(RunList, (0, "[]"));
        _shell.Respond("gh release view", (1, "release not found"));
    }

    private static string Local => Path.Combine(Path.GetTempPath(), "desk-notifier");

    private static string Released => Path.Combine(Local, "artifacts", "releases", "v0.5.1");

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

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Contains("a.pkg", error.Message);
        Assert.Contains("no attestations found", error.Message);
    }

    [Fact]
    public async Task DownloadMac_FileMissing_Stops()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, Run(7)));

        Assert.Contains("a.pkg", (await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")))).Message);
    }

    // 每次合併都會打包，只有別的 commit 的話，不能拿來用
    [Fact]
    public async Task DownloadMac_OnlyAnotherCommitWasPackaged_SaysHowToPackageThisOne()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7).Replace(Head, DeskKitHead, StringComparison.Ordinal))));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Contains("package-macos.yml", error.Message);
        Assert.Contains("Run workflow", error.Message);
        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh run download", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadMac_PackagingFailed_Stops_AndNoMachine_Reruns()
    {
        _shell.Respond(MacRunList, (0, Runs(Run(7))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, Run(7, conclusion: "failure", attempt: 2)));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().DownloadMacAsync(Mac("a.pkg")));

        Assert.Equal(1, _shell.Commands.Count(command => command == Rerun));
        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", error.Message);
        Assert.DoesNotContain("正式版", error.Message);
    }

    [Fact]
    public async Task Tag_CreatesItWithTheDeskKitCommit_AndPushesIt()
    {
        await Publisher().TagAsync(Host());

        Assert.Equal(
            ["git tag -l v0.5.1", $"git tag -a v0.5.1 -m deskkit {DeskKitHead}", "git ls-remote --tags origin refs/tags/v0.5.1", PushTag],
            _shell.Commands);
        Assert.All(_shell.Folders, folder => Assert.Equal(Local, folder));
    }

    // 建好之後推送失敗，再做一次只要推送
    [Fact]
    public async Task Tag_AlreadyCreated_IsOnlyPushed()
    {
        _shell.Respond("git tag -l", (0, "v0.5.1\n"));
        _shell.Respond("git rev-parse v0.5.1^{commit}", (0, $"{Head}\n"));

        await Publisher().TagAsync(Host());

        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("git tag -a", StringComparison.Ordinal));
        Assert.Contains(PushTag, _shell.Commands);
    }

    [Fact]
    public async Task Tag_AlreadyPushed_IsLeftAlone()
    {
        _shell.Respond("git tag -l", (0, "v0.5.1\n"));
        _shell.Respond("git rev-parse v0.5.1^{commit}", (0, $"{Head}\n"));
        _shell.Respond("git ls-remote", (0, $"{DeskKitHead}\trefs/tags/v0.5.1\n"));

        await Publisher().TagAsync(Host());

        Assert.DoesNotContain(PushTag, _shell.Commands);
    }

    // 測試過的是這次的 commit，標籤指到別的就不能用
    [Fact]
    public async Task Tag_OnAnotherCommit_Stops()
    {
        _shell.Respond("git tag -l", (0, "v0.5.1\n"));
        _shell.Respond("git rev-parse v0.5.1^{commit}", (0, $"{DeskKitHead}\n"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().TagAsync(Host()));

        Assert.Contains("指到另一個 commit", error.Message);
        Assert.Contains("重新開始", error.Message);
        Assert.DoesNotContain(PushTag, _shell.Commands);
    }

    // git 推的時候會開一個小程式拿登入資料。2026-12-29 發布 1.3.1 時它一打開就當掉，再推一次就過了
    [Fact]
    public async Task Tag_PushFailsOnce_PushesAgain()
    {
        _shell.Respond(PushTag, (1, "sh.exe: *** fatal error - add_item failed\nStack trace:\nfatal: could not read Username"), (0, ""));

        await Publisher().TagAsync(Host());

        Assert.Equal(2, _shell.Commands.Count(command => command == PushTag));
        Assert.Contains("5 秒後再推一次：fatal: could not read Username", _output.ToString());
        Assert.DoesNotContain("Stack trace", _output.ToString());
    }

    [Fact]
    public async Task Tag_PushKeepsFailing_StopsAfterFourTries()
    {
        _shell.Respond(PushTag, (1, "fatal: could not read Username"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().TagAsync(Host()));

        Assert.Equal(4, _shell.Commands.Count(command => command == PushTag));
        Assert.Equal(TimeSpan.FromSeconds(15), Waited);
        Assert.Contains("標籤推送失敗：fatal: could not read Username", error.Message);
    }

    [Fact]
    public void Upload_CreatesADraft()
    {
        Publisher().Upload(Host());

        Assert.Equal(
            [View, $"gh release create v0.5.1 --repo {HostRepo} --verify-tag --draft --title v0.5.1 --notes-file {Path.Combine(Released, "release-notes.md")} {Uploaded(HostFiles)}"],
            _shell.Commands);
    }

    [Fact]
    public void Upload_Plugins_CreatesADraftOnTheCommit()
    {
        var released = Path.Combine(Local, "artifacts", "releases", "2026.12.11");

        Publisher().Upload(new(PluginsRepo, Local, "2026.12.11", Head, null, released, PluginFiles));

        Assert.Equal(
            $"gh release create 2026.12.11 --repo {PluginsRepo} --target {Head} --draft --title 插件 2026.12.11 --notes-file {Path.Combine(released, "release-notes.md")} "
                + string.Join(' ', PluginFiles.Select(file => Path.Combine(released, file))),
            _shell.Commands[^1]);
    }

    // 上傳到一半斷線：傳完的不再傳，沒傳的、大小不對的和沒傳完的補上
    [Fact]
    public void Upload_DraftIsMissingFiles_UploadsOnlyThose()
    {
        string[] files = ["a.json", "b.exe", "c.zip", "d.nupkg"];
        foreach (var file in files) File.WriteAllText(Path.Combine(_downloads.FullName, file), "12345");
        _shell.Respond("gh release view", (0, Draft(isDraft: true, ("a.json", 5, "uploaded"), ("b.exe", 3, "uploaded"), ("c.zip", 5, "starter"))));

        Publisher().Upload(Host() with { Released = _downloads.FullName, Files = files });

        var missing = string.Join(' ', files[1..].Select(file => Path.Combine(_downloads.FullName, file)));
        Assert.Equal([View, $"gh release upload v0.5.1 {missing} --repo {HostRepo} --clobber"], _shell.Commands);
    }

    [Fact]
    public void Upload_DraftIsComplete_UploadsNothing()
    {
        File.WriteAllText(Path.Combine(_downloads.FullName, "a.json"), "12345");
        _shell.Respond("gh release view", (0, Draft(isDraft: true, ("a.json", 5, "uploaded"))));

        Publisher().Upload(Host() with { Released = _downloads.FullName, Files = ["a.json"] });

        Assert.Equal([View], _shell.Commands);
    }

    [Fact]
    public void Upload_AlreadyPublic_Stops()
    {
        _shell.Respond("gh release view", (0, Draft(isDraft: false)));

        var error = Assert.ThrowsAny<InvalidOperationException>(() => Publisher().Upload(Host()));

        Assert.Contains("v0.5.1 已經是正式版", error.Message);
        Assert.Equal([View], _shell.Commands);
    }

    // 查不到不等於沒有，不然會再建一份草稿
    [Fact]
    public void Upload_CannotAskGitHub_Stops()
    {
        _shell.Respond("gh release view", (1, "connection reset"));

        var error = Assert.ThrowsAny<ReleaseProblem>(() => Publisher().Upload(Host()));

        Assert.True(error.IsTemporary);
        Assert.Equal([View], _shell.Commands);
    }

    [Fact]
    public async Task Check_WaitsUntilItPasses()
    {
        _shell.Respond(RunList, (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, "in_progress", "")), (0, Run(7)));

        await Publisher().CheckAsync(Host(), [], known: null, _found.Add);

        Assert.Equal([7], _found);
        Assert.Equal(
            [RunList, $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs", $"gh run view 7 --repo {HostRepo} --json attempt,status,conclusion,url,jobs"],
            _shell.Commands);
        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", _output.ToString());
    }

    [Fact]
    public async Task Check_IgnoresAnOlderOneOnTheSameCommit()
    {
        var old = Run(5, conclusion: "failure");
        _shell.Respond(RunList, (0, Runs(old)), (0, Runs(old)), (0, Runs(Run(9, "queued", ""), old)));
        _shell.Respond("gh run view 9", (0, Run(9)));

        await Publisher().CheckAsync(Host(), Publisher().Checks(Host()), known: null, _found.Add);

        Assert.Equal([9], _found);
        Assert.DoesNotContain(_shell.Commands, command => command.StartsWith("gh run view 5", StringComparison.Ordinal));
    }

    // 有一台真的沒過，或有人自己取消，都不是電腦不夠
    [Theory]
    [InlineData("failure", 15)]
    [InlineData("cancelled", 0)]
    public async Task Check_Fails_SaysWhere_AndDoesNotRerunByItself(string conclusion, int steps)
    {
        _shell.Respond(RunList, (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, Run(7, conclusion: conclusion, jobs: [Job("windows-latest", conclusion, steps), Job("macos-latest", "cancelled", 0)])));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().CheckAsync(Host(), [], known: null, _found.Add));

        Assert.StartsWith(steps > 0 ? "Release check 未通過：windows-latest" : "Release check 未通過：cancelled", error.Message);
        Assert.Contains("https://github.com/owner/desk-notifier/actions/runs/7", error.Message);
        Assert.DoesNotContain(Rerun, _shell.Commands);
    }

    [Fact]
    public async Task Check_TriedAgainAfterFailing_RerunsOnlyWhatFailed()
    {
        // 剛要求重跑時，GitHub 會先回上一次的結果
        var failed = Run(7, conclusion: "failure", jobs: [Job("windows-latest", "failure", 15)]);
        _shell.Respond("gh run view 7", (0, failed), (0, failed), (0, Run(7, "in_progress", "", attempt: 2)), (0, Run(7, attempt: 2)));

        await Publisher().CheckAsync(Host(), [], known: 7, _found.Add);

        Assert.Equal(1, _shell.Commands.Count(command => command == Rerun));
        Assert.Empty(_found);
        Assert.DoesNotContain(RunList, _shell.Commands);
    }

    // 停下來時還在跑，後來自己跑完了
    [Theory]
    [InlineData("in_progress", "")]
    [InlineData("completed", "success")]
    public async Task Check_TriedAgainWhileRunningOrPassed_OnlyWaits(string status, string conclusion)
    {
        _shell.Respond("gh run view 7", (0, Run(7, status, conclusion)), (0, Run(7)));

        await Publisher().CheckAsync(Host(), [], known: 7, _found.Add);

        Assert.DoesNotContain(Rerun, _shell.Commands);
    }

    [Fact]
    public async Task Check_NoMachineForMacOS_RerunsIt()
    {
        _shell.Respond(RunList, (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, NoMachine(1)), (0, Run(7, "in_progress", "", attempt: 2)), (0, Run(7, attempt: 2)));

        await Publisher().CheckAsync(Host(), [], known: null, _found.Add);

        Assert.Equal(1, _shell.Commands.Count(command => command == Rerun));
        Assert.Contains("macos-latest", _output.ToString());
    }

    [Fact]
    public async Task Check_StillNoMachineAfterThreeReruns_Stops()
    {
        _shell.Respond(RunList, (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)), (0, NoMachine(2)), (0, NoMachine(3)), (0, NoMachine(4)));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().CheckAsync(Host(), [], known: null, _found.Add));

        Assert.Equal(3, _shell.Commands.Count(command => command == Rerun));
        Assert.Contains("macos-latest", error.Message);
        Assert.Contains("晚一點再重試", error.Message);
    }

    [Fact]
    public async Task Check_CannotRerun_Stops()
    {
        _shell.Respond(RunList, (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (0, NoMachine(1)));
        _shell.Respond("gh run rerun 7", (1, "connection reset"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().CheckAsync(Host(), [], known: null, _found.Add));

        Assert.Contains("GitHub Actions 重跑失敗：connection reset", error.Message);
    }

    [Fact]
    public async Task Check_NeverStarts_Stops()
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().CheckAsync(Host(), [], known: null, _found.Add));

        Assert.Contains("release-check.yml", error.Message);
        Assert.Equal(30, _shell.Commands.Count(command => command == RunList));
        Assert.Equal(TimeSpan.FromMinutes(5), Waited);
    }

    [Fact]
    public async Task Check_CannotAskGitHubForAWhile_KeepsWaiting()
    {
        _shell.Respond(RunList, (1, "connection reset"), (0, Runs(Run(7, "queued", ""))));
        _shell.Respond("gh run view 7", (1, "connection reset"), (0, Run(7)));

        await Publisher().CheckAsync(Host(), [], known: null, _found.Add);

        Assert.Equal([7], _found);
        Assert.Contains("connection reset", _output.ToString());
    }

    [Fact]
    public void GoLive_MakesItTheLatest()
    {
        Publisher().GoLive(Host());

        Assert.Equal([Publish], _shell.Commands);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(180, 7)]
    public async Task Confirm_TheAddressSwitchesLater_TriesAgain(int seconds, int checks)
    {
        _switchesAfter = TimeSpan.FromSeconds(seconds);

        await Publisher().ConfirmAsync("v0.5.1", CheckPublishedAsync);

        Assert.Equal(checks, _checks);
        Assert.Contains("30 秒後再試", _output.ToString());
    }

    [Fact]
    public async Task Confirm_KeepsFailing_SaysNotToDeleteIt()
    {
        _switchesAfter = TimeSpan.MaxValue;

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Publisher().ConfirmAsync("v0.5.1", CheckPublishedAsync));

        Assert.Equal(TimeSpan.FromMinutes(5), Waited);
        Assert.Contains("目前發布的是 v0.5.0", error.Message);
        Assert.Contains("v0.5.1 已公開，不要刪除", error.Message);
    }

    [Fact]
    public void Discard_DeletesTheDraftAndBothTags()
    {
        _shell.Respond("gh release view", (0, Draft(isDraft: true)));
        _shell.Respond("git ls-remote", (0, $"{Head}\trefs/tags/v0.5.1\n"));
        _shell.Respond("git tag -l", (0, "v0.5.1\n"));

        Assert.True(Publisher().Discard(HostRepo, Local, "v0.5.1"));

        Assert.Equal(
            [
                View, $"gh release delete v0.5.1 --repo {HostRepo} --yes",
                "git ls-remote --tags origin refs/tags/v0.5.1", "git push origin :refs/tags/v0.5.1",
                "git tag -l v0.5.1", "git tag -d v0.5.1",
            ],
            _shell.Commands);
    }

    [Fact]
    public void Discard_NothingLeft_DeletesNothing()
    {
        Publisher().Discard(HostRepo, Local, "v0.5.1");

        Assert.Equal([View, "git ls-remote --tags origin refs/tags/v0.5.1", "git tag -l v0.5.1"], _shell.Commands);
    }

    // 使用者可能已經下載了，草稿以外的都不能刪
    [Fact]
    public void Discard_AlreadyPublic_DeletesNothing()
    {
        _shell.Respond("gh release view", (0, Draft(isDraft: false)));

        Assert.False(Publisher().Discard(HostRepo, Local, "v0.5.1"));

        Assert.Equal([View], _shell.Commands);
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

        var error = Assert.ThrowsAny<InvalidOperationException>(() => Publisher().CheckSignedIn());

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
    [InlineData("git status --porcelain", " M README.md", "未 commit")]
    [InlineData("git rev-parse origin/main", "2222222222222222222222222222222222222222", "origin/main")]
    public void PushedCommit_NotReady_Stops(string command, string output, string expected)
    {
        RespondPushed();
        _shell.Respond(command, (0, output + "\n"));

        var error = Assert.ThrowsAny<InvalidOperationException>(() => Publisher().PushedCommit(Local));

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

    private static string Draft(bool isDraft, params (string Name, int Size, string State)[] assets) =>
        $$"""{"isDraft":{{(isDraft ? "true" : "false")}},"assets":[{{string.Join(',', assets.Select(asset => $$"""{"name":"{{asset.Name}}","size":{{asset.Size}},"state":"{{asset.State}}"}"""))}}]}""";

    private void RespondPushed()
    {
        _shell.Respond("git rev-parse --abbrev-ref HEAD", (0, "main\n"));
        _shell.Respond("git rev-parse HEAD", (0, $"{Head}\n"));
        _shell.Respond("git rev-parse origin/main", (0, $"{Head}\n"));
    }

    private GitHubPublisher Publisher() => new(
        _shell,
        _output,
        delay =>
        {
            _waits.Add(delay);
            return Task.CompletedTask;
        });

    private MacDownload Mac(params string[] files) => new(HostRepo, Local, Head, _downloads.FullName, files);

    private string Verify(string file) =>
        $"gh attestation verify {Path.Combine(_downloads.FullName, file)} --repo {HostRepo} --signer-workflow {HostRepo}/.github/workflows/package-macos.yml --source-ref refs/heads/main --source-digest {Head} --deny-self-hosted-runners";

    private static ReleaseUpload Host() => new(HostRepo, Local, "v0.5.1", Head, DeskKitHead, Released, HostFiles);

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
