using System.Globalization;
using System.Text.Json;

namespace DeskNotifier.Release;

/// <summary>主程式的 Release 要上傳什麼。</summary>
/// <param name="GitHubRepo">GitHub 上的 repo，例如 <c>Mukula1221/DeskNotifier</c>。</param>
/// <param name="Repo">本機 desk-notifier 的資料夾，在這裡打標籤、推標籤。</param>
/// <param name="Tag">標籤，例如 <c>v1.0.0</c>。</param>
/// <param name="Commit">標籤打在這個 commit，用來找這次的 Release check。</param>
/// <param name="DeskKitCommit">寫進標籤訊息。Actions 照它 checkout deskkit。</param>
/// <param name="Released">發布指令寫好的資料夾。</param>
/// <param name="Notes"><c>release-notes.md</c> 的完整路徑。</param>
/// <param name="Files">要上傳的檔名，都在 <paramref name="Released"/> 裡。</param>
/// <param name="GoLive">維護者一開始就答應檢查過了改成正式。沒有的話留著草稿。</param>
/// <param name="CheckPublished">改成正式之後，用主程式抓的網址確認下載得到。</param>
/// <param name="CheckCommand">之後想再確認一次時，維護者自己跑的那一行。</param>
internal sealed record HostUpload(
    string GitHubRepo, string Repo, string Tag, string Commit, string DeskKitCommit, string Released, string Notes, IReadOnlyList<string> Files,
    bool GoLive, Func<Task> CheckPublished, string CheckCommand);

/// <summary>插件的 Release 要上傳什麼。</summary>
/// <param name="GitHubRepo">GitHub 上的 repo，例如 <c>Mukula1221/DeskNotifierPlugins</c>。</param>
/// <param name="Repo">本機插件 repo 的資料夾。</param>
/// <param name="Tag">標籤，例如 <c>2026.12.11</c>。</param>
/// <param name="Commit">改成正式時，GitHub 把標籤打在這個 commit。</param>
/// <param name="Released">發布指令寫好的資料夾。</param>
/// <param name="Notes"><c>release-notes.md</c> 的完整路徑。</param>
/// <param name="Files">要上傳的檔名，都在 <paramref name="Released"/> 裡。</param>
/// <param name="GoLive">維護者一開始就答應檢查過了改成正式。沒有的話留著草稿。</param>
/// <param name="CheckPublished">改成正式之後，用主程式抓的網址確認下載得到。</param>
/// <param name="CheckCommand">之後想再確認一次時，維護者自己跑的那一行。</param>
internal sealed record PluginUpload(
    string GitHubRepo, string Repo, string Tag, string Commit, string Released, string Notes, IReadOnlyList<string> Files,
    bool GoLive, Func<Task> CheckPublished, string CheckCommand);

/// <summary>要抓 GitHub 打包好的哪一份 macOS 版。</summary>
/// <param name="GitHubRepo">GitHub 上的 repo，例如 <c>Mukula1221/DeskNotifier</c>。</param>
/// <param name="Repo">本機 desk-notifier 的資料夾，在這裡執行 gh。</param>
/// <param name="Commit">要從這個 commit 打包的。</param>
/// <param name="Folder">下載到這裡，沒有的話會建立。</param>
/// <param name="Files">一定要有的檔案。</param>
internal sealed record MacDownload(string GitHubRepo, string Repo, string Commit, string Folder, IReadOnlyList<string> Files);

/// <summary>發布指令加 <c>--publish</c> 時，在 GitHub 上做的事。測試換成假的，不會真的上傳。</summary>
internal interface IReleasePublisher
{
    /// <summary>確認 gh 登入了。在打包之前先確認，不用等測試跑完才發現。</summary>
    /// <exception cref="InvalidOperationException">沒登入，或執行不了 gh。</exception>
    void CheckSignedIn();

    /// <summary>確認 <paramref name="repo"/> 在 main、沒有沒 commit 的改動、和 origin/main 一樣。</summary>
    /// <returns>目前的 commit。</returns>
    /// <exception cref="InvalidOperationException">有一項不對。</exception>
    string PushedCommit(string repo);

    /// <summary>抓 GitHub Actions 打包好的 macOS 版。還在打包的話等它做完，並確認每個檔案都是這個 repo 的 main 打包出來的，中途沒有被換過。</summary>
    /// <exception cref="InvalidOperationException">沒有打包、打包失敗、少了檔案，或檔案的來源不對。</exception>
    Task DownloadMacAsync(MacDownload download);

    /// <summary>打標籤、推上去、建 Release 草稿，等 Release check 在每個系統都過。<see cref="HostUpload.GoLive"/> 的話改成正式，最後確認下載得到。</summary>
    /// <exception cref="InvalidOperationException">有一步失敗。訊息寫要跑哪幾行才能重來。</exception>
    Task PublishHostAsync(HostUpload upload);

    /// <summary>建 Release 草稿。<see cref="PluginUpload.GoLive"/> 的話改成正式，最後確認下載得到。</summary>
    /// <exception cref="InvalidOperationException">有一步失敗。訊息寫要跑哪幾行才能重來。</exception>
    Task PublishPluginsAsync(PluginUpload upload);
}

/// <summary>用 git 和 gh 做 <see cref="IReleasePublisher"/> 的事（主程式設計第 18.3 節、插件更新設計第 16 節）。</summary>
/// <param name="shell">執行 git 和 gh。</param>
/// <param name="output">印給維護者看的進度。</param>
/// <param name="wait">等一段時間再查 Actions。測試換成不等。</param>
internal sealed class GitHubPublisher(IReleaseShell shell, TextWriter output, Func<TimeSpan, Task> wait) : IReleasePublisher
{
    private const string ReleaseCheck = "release-check.yml";
    private const string RunFields = "databaseId,headBranch,headSha,status,conclusion,url";
    private const int RunLimit = 20;

    // git 推的時候會開 Git 附的 sh.exe 拿登入資料，它偶爾一打開就當掉，再推一次就好
    private const int PushTimes = 4;

    // Actions 通常幾秒內就開始跑。5 分鐘還沒出現，多半是 workflow 被停用了
    private const int FindTimes = 30;

    // release-check.yml 每個系統最多跑 45 分鐘
    private const int WatchTimes = 120;

    // GitHub 的電腦不夠時，等 15 分鐘沒分配到才會取消，所以重跑 3 次最久要再等 45 分鐘
    private const int MaxReruns = 3;

    // 改成正式之後，GitHub 的 latest/download 要過幾分鐘才換過去。第一次馬上確認，再試 10 次剛好等 5 分鐘
    private const int CheckTimes = 11;

    private static readonly TimeSpan PushInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FindInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    public void CheckSignedIn()
    {
        var (exitCode, printed) = shell.Run("gh", ["auth", "status", "--hostname", "github.com"], Environment.CurrentDirectory);
        if (exitCode != 0) throw new InvalidOperationException(Lines("gh 還沒登入 GitHub，先執行 gh auth login，登入之後再跑一次。", printed.Trim()));
    }

    public string PushedCommit(string repo) => shell.PushedMain(repo, repo);

    public async Task DownloadMacAsync(MacDownload download)
    {
        const string windowsOnly = "只發布 Windows 版的話，重跑時不要加 --macos。";
        var (repo, folder) = (download.GitHubRepo, download.Folder);
        var page = $"https://github.com/{repo}/actions/workflows/{MacPackages.Workflow}";
        output.WriteLine("抓 GitHub 打包好的 macOS 版");
        var run = Runs(download.Repo, repo, MacPackages.Workflow, failure => Lines($"查不到 GitHub 打包 macOS 版的結果：{failure}", windowsOnly))
            .FirstOrDefault(run => run.HeadSha == download.Commit)
            ?? throw new InvalidOperationException(Lines($"GitHub 沒有打包這個 commit 的 macOS 版。到 {page} 按「Run workflow」，做完再發布一次。", windowsOnly));
        await WatchAsync(download.Repo, repo, run.Id, new Watched(
            "打包 macOS 版", "沒有發布", windowsOnly, _ => Lines("晚一點再發布一次。", windowsOnly), Lines("跑完再發布一次。", windowsOnly)));

        var id = run.Id.ToString(CultureInfo.InvariantCulture);
        Run(download.Repo, "gh", ["run", "download", id, "--repo", repo, "--name", MacPackages.Artifact, "--dir", folder], failure => Lines($"下載 macOS 版失敗：{failure}", windowsOnly));
        foreach (var path in Paths(folder, download.Files))
        {
            if (!File.Exists(path)) throw new InvalidOperationException(Lines($"{run.Url} 沒有 {Path.GetFileName(path)}，沒有發布。", windowsOnly));

            // GitHub 打包時簽了證明，寫著是哪個 repo、哪個 workflow、哪個 commit 做的
            Run(
                download.Repo,
                "gh",
                [
                    "attestation", "verify", path, "--repo", repo, "--signer-workflow", $"{repo}/.github/workflows/{MacPackages.Workflow}",
                    "--source-ref", "refs/heads/main", "--source-digest", download.Commit, "--deny-self-hosted-runners",
                ],
                failure => $"{Path.GetFileName(path)} 證明不了是 GitHub 從 {download.Commit} 打包的，沒有發布：{failure}");
        }
    }

    public async Task PublishHostAsync(HostUpload upload)
    {
        var (repo, tag) = (upload.GitHubRepo, upload.Tag);
        var startOver = HostStartOver(upload);

        // 刪掉標籤重推時，同一個 commit 已經有上一次的 Release check，不能拿它的結果
        var before = Runs(upload.Repo, repo, ReleaseCheck, failure => Lines($"查不到 GitHub Actions 的 Release check，還沒打標籤：{failure}", $"重跑之前刪掉 {upload.Released}。"))
            .Select(run => run.Id)
            .ToHashSet();

        output.WriteLine($"打標籤 {tag}，推上 GitHub");
        Run(upload.Repo, "git", ["tag", "-a", tag, "-m", $"deskkit {upload.DeskKitCommit}"], failure => Lines($"打標籤失敗：{failure}", $"重跑之前刪掉 {upload.Released}。"));
        await PushTagAsync(upload);

        output.WriteLine("上傳到 Release 草稿，同事還看不到。檔案大，要幾分鐘");
        var draft = Run(
            upload.Repo,
            "gh",
            ["release", "create", tag, "--repo", repo, "--verify-tag", "--draft", "--title", tag, "--notes-file", upload.Notes, .. Paths(upload.Released, upload.Files)],
            failure => Lines($"建 Release 草稿失敗：{failure}", startOver));
        output.WriteLine($"草稿：{draft}");

        output.WriteLine("等 GitHub Actions 的 Release check 在每個系統都跑完，大約 10 分鐘");
        var id = await FindCheckAsync(upload, before, startOver);
        await WatchAsync(upload.Repo, repo, id, new Watched(
            "Release check",
            "沒有改成正式版",
            startOver,
            url => Lines(
                $"草稿和標籤都還能用，不要刪，也不用重新打包。晚一點跑第一行，等 {url} 跑完而且都過了，再跑第二行：",
                $"gh run rerun {id} --repo {repo} --failed",
                Edit(tag, repo)),
            Lines("跑完而且過了的話，自己改成正式：", Edit(tag, repo), startOver)));

        output.WriteLine("Release check 都過了");
        if (upload.GoLive) await PublishAsync(upload.Repo, repo, tag, upload.CheckPublished, upload.CheckCommand);
        else KeepDraft(tag, repo, startOver);
    }

    public async Task PublishPluginsAsync(PluginUpload upload)
    {
        var (repo, tag) = (upload.GitHubRepo, upload.Tag);
        var startOver = Lines($"要重來的話，跑這一行（說找不到可以略過），再刪掉 {upload.Released}：", $"gh release delete {tag} --repo {repo} --yes");

        // 草稿還沒有標籤，改成正式時 GitHub 才在 --target 的 commit 打標籤
        output.WriteLine("上傳到 Release 草稿，同事還看不到");
        var draft = Run(
            upload.Repo,
            "gh",
            ["release", "create", tag, "--repo", repo, "--target", upload.Commit, "--draft", "--title", $"插件 {tag}", "--notes-file", upload.Notes, .. Paths(upload.Released, upload.Files)],
            failure => Lines($"建 Release 草稿失敗：{failure}", startOver));
        output.WriteLine($"草稿：{draft}");

        if (upload.GoLive) await PublishAsync(upload.Repo, repo, tag, upload.CheckPublished, upload.CheckCommand);
        else KeepDraft(tag, repo, startOver);
    }

    private void KeepDraft(string tag, string repo, string startOver) =>
        output.WriteLine(Lines($"照一開始的回答，{tag} 只留草稿，同事還看不到。要改成正式的話跑：", Edit(tag, repo), startOver));

    private static string HostStartOver(HostUpload upload) => Lines(
        $"要重來的話，照順序跑這三行（說找不到可以略過），再刪掉 {upload.Released}：",
        $"gh release delete {upload.Tag} --repo {upload.GitHubRepo} --cleanup-tag --yes",
        $"git push origin :refs/tags/{upload.Tag}",
        $"git tag -d {upload.Tag}");

    private static string Edit(string tag, string repo) => $"gh release edit {tag} --repo {repo} --draft=false --latest";

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    private static IEnumerable<string> Paths(string folder, IEnumerable<string> files) => files.Select(file => Path.Combine(folder, file));

    private async Task PushTagAsync(HostUpload upload)
    {
        for (var time = 1; ; time++)
        {
            var (exitCode, printed) = shell.Run("git", ["push", "origin", upload.Tag], upload.Repo);
            if (exitCode == 0) return;

            var failure = printed.Trim();
            if (time == PushTimes)
                throw new InvalidOperationException(Lines($"推標籤失敗：{failure}", $"要重來的話，先跑 git tag -d {upload.Tag}，再刪掉 {upload.Released}。"));

            // 當掉時前面有幾十行除錯資料，最後一行才是 git 說的原因
            output.WriteLine($"推標籤失敗，{PushInterval.TotalSeconds:0} 秒後再推一次：{failure.Split('\n')[^1]}");
            await wait(PushInterval);
        }
    }

    private async Task<long> FindCheckAsync(HostUpload upload, HashSet<long> before, string startOver)
    {
        for (var time = 0; time < FindTimes; time++)
        {
            try
            {
                var found = Runs(upload.Repo, upload.GitHubRepo, ReleaseCheck, failure => failure)
                    .FirstOrDefault(run => !before.Contains(run.Id) && (run.HeadSha == upload.Commit || run.HeadBranch == upload.Tag));
                if (found is not null)
                {
                    output.WriteLine($"Release check：{found.Url}");
                    return found.Id;
                }
            }
            catch (InvalidOperationException ex)
            {
                // 網路斷一下不用整個重來，下一輪再查
                output.WriteLine($"查 Actions 失敗，等一下再試：{ex.Message}");
            }

            await wait(FindInterval);
        }

        throw new InvalidOperationException(Lines(
            $"推了標籤 {upload.Tag} 5 分鐘，GitHub Actions 的 Release check 還沒開始。到 https://github.com/{upload.GitHubRepo}/actions 看 {ReleaseCheck} 是不是被停用了。",
            startOver));
    }

    private async Task WatchAsync(string folder, string repo, long id, Watched what)
    {
        var attempt = 0;
        for (var reruns = 0; ; reruns++)
        {
            var run = await CompletedAsync(folder, repo, id, attempt, what);
            if (run.Conclusion == "success") return;
            if (run.WithoutMachine.Count == 0)
                throw new InvalidOperationException(Lines($"{what.Name} 沒過（{run.Conclusion}），{what.Stopped}。到 {run.Url} 看哪裡失敗。", what.StartOver));

            var machines = string.Join('、', run.WithoutMachine);
            var goOn = what.GoOn(run.Url);
            if (reruns == MaxReruns)
                throw new InvalidOperationException(Lines($"重跑了 {MaxReruns} 次，GitHub 還是沒有電腦可以跑 {machines}，{what.Stopped}。", goOn));

            output.WriteLine($"GitHub 沒有電腦可以跑 {machines}，還沒開始就取消了，不是測試沒過。重跑這一項，第 {reruns + 1} 次，最多 {MaxReruns} 次");
            Run(folder, "gh", ["run", "rerun", id.ToString(CultureInfo.InvariantCulture), "--repo", repo, "--failed"], failure => Lines($"重跑失敗：{failure}", goOn));
            attempt = run.Attempt;
        }
    }

    /// <summary>等到跑完。</summary>
    /// <param name="after">只看這一次之後的結果。剛要求重跑時，GitHub 會先回上一次的。</param>
    private async Task<CheckRun> CompletedAsync(string folder, string repo, long id, int after, Watched what)
    {
        var url = "";
        for (var time = 1; time <= WatchTimes; time++)
        {
            CheckRun? run = null;
            try
            {
                run = View(folder, repo, id);
            }
            catch (InvalidOperationException ex)
            {
                output.WriteLine($"查 Actions 失敗，等一下再試：{ex.Message}");
            }

            if (run is not null)
            {
                url = run.Url;
                if (run.Status == "completed" && run.Attempt > after) return run;
                if (time % 10 == 0) output.WriteLine($"還在跑，等了 {time * WatchInterval.TotalMinutes:0} 分鐘：{run.Url}");
            }

            await wait(WatchInterval);
        }

        throw new InvalidOperationException(Lines($"等了 1 小時，{what.Name} 還沒跑完：{url}。", what.TooLong));
    }

    private async Task PublishAsync(string folder, string repo, string tag, Func<Task> checkPublished, string checkCommand)
    {
        output.WriteLine($"把 {tag} 改成正式版");
        Run(folder, "gh", ["release", "edit", tag, "--repo", repo, "--draft=false", "--latest"], failure => Lines($"改成正式版失敗：{failure}", "草稿還在，再跑一次：", Edit(tag, repo)));

        output.WriteLine("用主程式抓的網址重新下載一次，確認簽章和檔案。GitHub 換成新版要一點時間，最多等 5 分鐘");
        for (var time = 1; ; time++)
        {
            try
            {
                await checkPublished();
                return;
            }
            catch (InvalidOperationException ex) when (time < CheckTimes)
            {
                output.WriteLine($"還沒確認到：{ex.Message}{Environment.NewLine}{CheckInterval.TotalSeconds:0} 秒後再試一次");
                await wait(CheckInterval);
            }
            catch (InvalidOperationException ex)
            {
                // repo 開了 immutable releases，正式版的檔案不能補也不能換（主程式設計第 19.2 節）
                throw new InvalidOperationException(
                    Lines(
                        $"{tag} 已經改成正式版了，但等了 5 分鐘，下載確認還是沒過：{ex.Message}",
                        "不要刪掉這一版，也不要重新打包。過幾分鐘再確認一次：",
                        checkCommand,
                        "一直沒過的話，正式版的檔案不能再換，修好之後發下一個版本。"),
                    ex);
            }
        }
    }

    private List<CheckRun> Runs(string folder, string repo, string workflow, Func<string, string> failure)
    {
        var printed = Run(
            folder, "gh", ["run", "list", "--repo", repo, "--workflow", workflow, "--limit", RunLimit.ToString(CultureInfo.InvariantCulture), "--json", RunFields], failure);
        return Parse<List<CheckRun>>(printed, "gh run list", json => [.. json.EnumerateArray().Select(Read)]);
    }

    private CheckRun View(string folder, string repo, long id)
    {
        var printed = Run(folder, "gh", ["run", "view", id.ToString(CultureInfo.InvariantCulture), "--repo", repo, "--json", "attempt,status,conclusion,url,jobs"], failure => failure);
        return Parse(printed, "gh run view", json => Read(json) with { Id = id });
    }

    private static T Parse<T>(string printed, string command, Func<JsonElement, T> read)
    {
        try
        {
            using var json = JsonDocument.Parse(printed);
            return read(json.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidOperationException($"讀不懂 {command} 的結果：{printed}", ex);
        }
    }

    private static CheckRun Read(JsonElement run) => new(
        run.TryGetProperty("databaseId", out var id) ? id.GetInt64() : 0,
        run.TryGetProperty("attempt", out var attempt) ? attempt.GetInt32() : 0,
        Text(run, "headBranch"),
        Text(run, "headSha"),
        Text(run, "status"),
        Text(run, "conclusion"),
        Text(run, "url"),
        WithoutMachine(run));

    // 沒過的每一項都一個步驟也沒跑，才是電腦不夠。有人自己取消時，整體的結果是 cancelled
    private static IReadOnlyList<string> WithoutMachine(JsonElement run)
    {
        if (Text(run, "conclusion") != "failure" || !run.TryGetProperty("jobs", out var jobs)) return [];

        var failed = jobs.EnumerateArray().Where(job => Text(job, "conclusion") is not ("success" or "skipped")).ToList();
        return failed.All(job => job.GetProperty("steps").GetArrayLength() == 0) ? [.. failed.Select(job => Text(job, "name"))] : [];
    }

    private static string Text(JsonElement run, string name) => run.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    private string Run(string folder, string file, IReadOnlyList<string> arguments, Func<string, string> failure)
    {
        var (exitCode, printed) = shell.Run(file, arguments, folder);
        if (exitCode != 0) throw new InvalidOperationException(failure(printed.Trim()));
        return printed.Trim();
    }

    /// <summary>等 Actions 跑完的時候，不同的事要說不同的話。</summary>
    /// <param name="Name">在等什麼。</param>
    /// <param name="Stopped">沒過的時候，什麼事沒有做。</param>
    /// <param name="StartOver">沒過的時候怎麼重來。</param>
    /// <param name="GoOn">一直沒有電腦可以跑的時候怎麼接著做，參數是那次執行的網址。</param>
    /// <param name="TooLong">等太久的時候怎麼接著做。</param>
    private sealed record Watched(string Name, string Stopped, string StartOver, Func<string, string> GoOn, string TooLong);

    private sealed record CheckRun(
        long Id, int Attempt, string HeadBranch, string HeadSha, string Status, string Conclusion, string Url, IReadOnlyList<string> WithoutMachine);
}
