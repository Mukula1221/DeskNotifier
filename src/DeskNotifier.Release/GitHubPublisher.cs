using System.Globalization;
using System.Text.Json;

namespace DeskNotifier.Release;

/// <summary>一個 Release 要上傳什麼。</summary>
/// <param name="GitHubRepo">GitHub 上的 repo，例如 <c>Mukula1221/DeskNotifier</c>。</param>
/// <param name="Repo">本機 repo 的資料夾，在這裡執行 git 和 gh。</param>
/// <param name="Tag">標籤，例如 <c>v1.0.0</c>，插件是 <c>2026.12.11</c>。</param>
/// <param name="Commit">標籤打在這個 commit，也用來找這次的 Release check。</param>
/// <param name="DeskKitCommit">主程式才有，寫進標籤訊息，Actions 照它 checkout deskkit。插件是 null，標籤由 GitHub 在設為正式版時建立。</param>
/// <param name="Released">發布指令寫好的資料夾。</param>
/// <param name="Files">要上傳的檔名，都在 <paramref name="Released"/> 裡。</param>
internal sealed record ReleaseUpload(
    string GitHubRepo, string Repo, string Tag, string Commit, string? DeskKitCommit, string Released, IReadOnlyList<string> Files)
{
    /// <summary>Release 的說明檔。</summary>
    public string Notes => Path.Combine(Released, ReleaseFolder.NotesFileName);
}

/// <summary>要抓 GitHub 打包好的哪一份 macOS 版。</summary>
/// <param name="GitHubRepo">GitHub 上的 repo，例如 <c>Mukula1221/DeskNotifier</c>。</param>
/// <param name="Repo">本機 desk-notifier 的資料夾，在這裡執行 gh。</param>
/// <param name="Commit">要從這個 commit 打包的。</param>
/// <param name="Folder">下載到這裡，沒有的話會建立。</param>
/// <param name="Files">一定要有的檔案。</param>
internal sealed record MacDownload(string GitHubRepo, string Repo, string Commit, string Folder, IReadOnlyList<string> Files);

/// <summary>發布指令加 <c>--publish</c> 時，在 GitHub 上做的事。每一件做到一半停下來都可以再做一次。測試換成假的，不會真的上傳。</summary>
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

    /// <summary>到現在為止的 Release check。推標籤之前先記下來，同一個 commit 重推標籤時，才不會拿到上一次的結果。</summary>
    /// <exception cref="InvalidOperationException">查不到。</exception>
    IReadOnlyList<long> Checks(ReleaseUpload upload);

    /// <summary>建立標籤，推到 GitHub。已經有的話確認指到同一個 commit，不會再建一次。</summary>
    /// <exception cref="InvalidOperationException">建不了、推不上去，或標籤指到別的 commit。</exception>
    Task TagAsync(ReleaseUpload upload);

    /// <summary>建立 Release 草稿。已經有草稿的話只補傳缺的檔案。</summary>
    /// <exception cref="InvalidOperationException">傳不上去，或已經是正式版。</exception>
    void Upload(ReleaseUpload upload);

    /// <summary>等 Release check 在每個系統都通過。</summary>
    /// <param name="upload">這次的 Release。</param>
    /// <param name="oldChecks"><see cref="Checks"/> 記下的。</param>
    /// <param name="known">上次已經找到的那一次。沒通過的話，只重跑沒通過的項目。還沒找到是 null。</param>
    /// <param name="found">找到這次的 Release check 時呼叫。</param>
    /// <exception cref="InvalidOperationException">沒通過、沒開始，或等太久。</exception>
    Task CheckAsync(ReleaseUpload upload, IReadOnlyList<long> oldChecks, long? known, Action<long> found);

    /// <summary>把草稿設為正式版。</summary>
    /// <exception cref="InvalidOperationException">改不了。</exception>
    void GoLive(ReleaseUpload upload);

    /// <summary>確認使用者下載得到。GitHub 換成新版要幾分鐘，所以會試好幾次。</summary>
    /// <param name="tag">標籤。</param>
    /// <param name="checkPublished">用主程式抓的網址確認一次。</param>
    /// <exception cref="InvalidOperationException">等了 5 分鐘還是不對。</exception>
    Task ConfirmAsync(string tag, Func<Task> checkPublished);

    /// <summary>刪掉上次留下的草稿和標籤，才能重新開始。</summary>
    /// <param name="gitHubRepo">GitHub 上的 repo。</param>
    /// <param name="repo">本機 repo 的資料夾。</param>
    /// <param name="tag">標籤。</param>
    /// <returns>已經是正式版的話什麼都不刪，回傳 false。使用者可能已經下載了。</returns>
    /// <exception cref="InvalidOperationException">查不到，或刪不掉。</exception>
    bool Discard(string gitHubRepo, string repo, string tag);
}

/// <summary>用 git 和 gh 做 <see cref="IReleasePublisher"/> 的事（主程式設計第 18.3 節、插件更新設計第 16 節）。</summary>
/// <param name="shell">執行 git 和 gh。</param>
/// <param name="output">紀錄檔。</param>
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
        if (exitCode != 0) throw new ReleaseProblem("GitHub CLI 沒有登入", "執行 gh auth login 登入。", printed.Trim());
    }

    public string PushedCommit(string repo) => shell.PushedMain(repo, repo);

    public async Task DownloadMacAsync(MacDownload download)
    {
        const string windowsOnly = "只發布 Windows 版時，選擇「重新開始」並且不包含 macOS 版。";
        var (repo, folder) = (download.GitHubRepo, download.Folder);
        var page = $"https://github.com/{repo}/actions/workflows/{MacPackages.Workflow}";
        var package = Lines($"到 {page} 按「Run workflow」，完成後再重試。", windowsOnly);
        var run = Runs(download.Repo, repo, MacPackages.Workflow, "查不到 macOS 版的打包結果").FirstOrDefault(run => run.HeadSha == download.Commit)
            ?? throw new ReleaseProblem($"GitHub 沒有打包這個 commit 的 macOS 版（{MacPackages.Workflow}）", package);
        await WatchAsync(download.Repo, repo, run.Id, after: 0, "macOS 版的打包", package);

        var id = run.Id.ToString(CultureInfo.InvariantCulture);
        Run(download.Repo, "gh", ["run", "download", id, "--repo", repo, "--name", MacPackages.Artifact, "--dir", folder], "macOS 版下載失敗");
        foreach (var path in Paths(folder, download.Files))
        {
            if (!File.Exists(path)) throw new ReleaseProblem($"macOS 版的打包結果缺少 {Path.GetFileName(path)}", Lines($"查看 {run.Url}。", windowsOnly));

            // GitHub 打包時簽了證明，寫著是哪個 repo、哪個 workflow、哪個 commit 做的
            Run(
                download.Repo,
                "gh",
                [
                    "attestation", "verify", path, "--repo", repo, "--signer-workflow", $"{repo}/.github/workflows/{MacPackages.Workflow}",
                    "--source-ref", "refs/heads/main", "--source-digest", download.Commit, "--deny-self-hosted-runners",
                ],
                $"無法證明 {Path.GetFileName(path)} 是 GitHub 從這個 commit 打包的");
        }
    }

    public IReadOnlyList<long> Checks(ReleaseUpload upload) =>
        [.. Runs(upload.Repo, upload.GitHubRepo, ReleaseCheck, "查不到 GitHub Actions 的 Release check").Select(run => run.Id)];

    public async Task TagAsync(ReleaseUpload upload)
    {
        var tag = upload.Tag;
        if (shell.Git(upload.Repo, "tag", "-l", tag).Length == 0)
            Run(upload.Repo, "git", ["tag", "-a", tag, "-m", $"deskkit {upload.DeskKitCommit}"], "標籤建立失敗");
        else if (shell.Git(upload.Repo, "rev-parse", $"{tag}^{{commit}}") is var found && found != upload.Commit)
            throw new ReleaseProblem($"標籤 {tag} 指到另一個 commit（{found}）", "選擇「重新開始」。");

        if (shell.Git(upload.Repo, "ls-remote", "--tags", "origin", $"refs/tags/{tag}").Length == 0) await PushTagAsync(upload);
    }

    public void Upload(ReleaseUpload upload)
    {
        var (repo, tag) = (upload.GitHubRepo, upload.Tag);
        if (Find(upload.Repo, repo, tag) is not { } draft)
        {
            // 插件的草稿還沒有標籤，設為正式版時 GitHub 才在 --target 的 commit 建立
            string[] where = upload.DeskKitCommit is null ? ["--target", upload.Commit] : ["--verify-tag"];
            var title = upload.DeskKitCommit is null ? $"插件 {tag}" : tag;
            Run(
                upload.Repo,
                "gh",
                ["release", "create", tag, "--repo", repo, .. where, "--draft", "--title", title, "--notes-file", upload.Notes, .. Paths(upload.Released, upload.Files)],
                "檔案上傳失敗");
            return;
        }

        if (!draft.IsDraft) throw AlreadyPublic(tag);
        var missing = upload.Files.Where(file => !draft.Files.Contains((file, new FileInfo(Path.Combine(upload.Released, file)).Length))).ToList();
        if (missing.Count == 0) return;

        // 傳到一半的檔案會留在草稿裡，--clobber 先刪掉再傳
        output.WriteLine($"草稿缺少 {string.Join('、', missing)}");
        Run(upload.Repo, "gh", ["release", "upload", tag, .. Paths(upload.Released, missing), "--repo", repo, "--clobber"], "檔案上傳失敗");
    }

    public async Task CheckAsync(ReleaseUpload upload, IReadOnlyList<long> oldChecks, long? known, Action<long> found)
    {
        var after = 0;
        if (known is { } id)
        {
            var last = View(upload.Repo, upload.GitHubRepo, id);
            if (last is { Status: "completed", Conclusion: not "success" })
            {
                Rerun(upload.Repo, upload.GitHubRepo, id);
                after = last.Attempt;
            }
        }
        else
        {
            id = await FindCheckAsync(upload, oldChecks);
            found(id);
        }

        await WatchAsync(upload.Repo, upload.GitHubRepo, id, after, "Release check ", help: null);
    }

    public void GoLive(ReleaseUpload upload) =>
        Run(upload.Repo, "gh", ["release", "edit", upload.Tag, "--repo", upload.GitHubRepo, "--draft=false", "--latest"], "無法設為正式版");

    public async Task ConfirmAsync(string tag, Func<Task> checkPublished)
    {
        for (var time = 1; ; time++)
        {
            try
            {
                await checkPublished();
                return;
            }
            catch (InvalidOperationException ex) when (time < CheckTimes)
            {
                output.WriteLine($"{ex.Message}{Environment.NewLine}{CheckInterval.TotalSeconds:0} 秒後再試");
                await wait(CheckInterval);
            }
            catch (InvalidOperationException ex)
            {
                // repo 開了 immutable releases，正式版的檔案不能補也不能換（主程式設計第 19.2 節）
                throw new ReleaseProblem(
                    $"5 分鐘後仍無法確認下載：{ex.Message}",
                    Lines($"{tag} 已公開，不要刪除。過幾分鐘再重試。", "持續失敗時，修正後發布下一個版本。"),
                    inner: ex);
            }
        }
    }

    public bool Discard(string gitHubRepo, string repo, string tag)
    {
        if (Find(repo, gitHubRepo, tag) is { } release)
        {
            if (!release.IsDraft) return false;
            Run(repo, "gh", ["release", "delete", tag, "--repo", gitHubRepo, "--yes"], "草稿刪除失敗");
        }

        if (shell.Git(repo, "ls-remote", "--tags", "origin", $"refs/tags/{tag}").Length > 0) Run(repo, "git", ["push", "origin", $":refs/tags/{tag}"], "GitHub 上的標籤刪除失敗");
        if (shell.Git(repo, "tag", "-l", tag).Length > 0) Run(repo, "git", ["tag", "-d", tag], "本機的標籤刪除失敗");
        return true;
    }

    public static ReleaseProblem AlreadyPublic(string tag) => new($"{tag} 已經是正式版", "正式版不能重新上傳或刪除。需要修正時，發布下一個版本。");

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    private static IEnumerable<string> Paths(string folder, IEnumerable<string> files) => files.Select(file => Path.Combine(folder, file));

    // 草稿也找得到。沒有的話是 null
    private Found? Find(string folder, string repo, string tag)
    {
        var (exitCode, printed) = shell.Run("gh", ["release", "view", tag, "--repo", repo, "--json", "isDraft,assets"], folder);
        if (exitCode != 0)
        {
            return printed.Contains("release not found", StringComparison.OrdinalIgnoreCase)
                ? null
                : throw new ReleaseProblem($"查不到 {tag} 目前的狀態", details: printed.Trim(), isTemporary: true);
        }

        return Parse(printed, "gh release view", json => new Found(
            json.GetProperty("isDraft").GetBoolean(),
            [
                .. json.GetProperty("assets").EnumerateArray().Where(asset => Text(asset, "state") == "uploaded")
                    .Select(asset => (Text(asset, "name"), asset.GetProperty("size").GetInt64())),
            ]));
    }

    private async Task PushTagAsync(ReleaseUpload upload)
    {
        for (var time = 1; ; time++)
        {
            var (exitCode, printed) = shell.Run("git", ["push", "origin", upload.Tag], upload.Repo);
            if (exitCode == 0) return;

            // 當掉時前面有幾十行除錯資料，最後一行才是 git 說的原因
            var reason = printed.Trim().Split('\n')[^1];
            if (time == PushTimes) throw new ReleaseProblem($"標籤推送失敗：{reason}", details: printed.Trim());
            output.WriteLine($"{PushInterval.TotalSeconds:0} 秒後再推一次：{reason}");
            await wait(PushInterval);
        }
    }

    private async Task<long> FindCheckAsync(ReleaseUpload upload, IReadOnlyList<long> before)
    {
        for (var time = 0; time < FindTimes; time++)
        {
            try
            {
                var found = Runs(upload.Repo, upload.GitHubRepo, ReleaseCheck, "查不到 GitHub Actions")
                    .FirstOrDefault(run => !before.Contains(run.Id) && (run.HeadSha == upload.Commit || run.HeadBranch == upload.Tag));
                if (found is not null)
                {
                    output.WriteLine($"Release check：{found.Url}");
                    return found.Id;
                }
            }
            catch (InvalidOperationException ex)
            {
                // 網路斷一下不用停下來，下一輪再查
                output.WriteLine(ex.Message);
            }

            await wait(FindInterval);
        }

        throw new ReleaseProblem("Release check 5 分鐘後仍未開始", $"到 https://github.com/{upload.GitHubRepo}/actions 確認 {ReleaseCheck} 是否已停用。");
    }

    /// <summary>等 Actions 跑完。GitHub 沒有電腦可以跑的話自己重跑。</summary>
    /// <param name="after">只看這一次之後的結果，看 <see cref="CompletedAsync"/>。</param>
    /// <param name="what">在等什麼，接在句子開頭。</param>
    /// <param name="help">沒過的時候怎麼處理。null 的話請維護者去看那一次的結果。</param>
    private async Task WatchAsync(string folder, string repo, long id, int after, string what, string? help)
    {
        for (var reruns = 0; ; reruns++)
        {
            var run = await CompletedAsync(folder, repo, id, after, what);
            if (run.Conclusion == "success") return;
            var look = $"查看 {run.Url}。";
            if (run.WithoutMachine.Count == 0)
            {
                var failed = run.Failed.Count == 0 ? run.Conclusion : string.Join('、', run.Failed);
                throw new ReleaseProblem($"{what}未通過：{failed}", help is null ? look : Lines(look, help));
            }

            var machines = string.Join('、', run.WithoutMachine);
            if (reruns == MaxReruns) throw new ReleaseProblem($"{what}重跑 {MaxReruns} 次後，GitHub 仍沒有電腦可以執行 {machines}", "晚一點再重試。");

            output.WriteLine($"GitHub 沒有電腦可以執行 {machines}，第 {reruns + 1} 次重跑，最多 {MaxReruns} 次");
            Rerun(folder, repo, id);
            after = run.Attempt;
        }
    }

    private void Rerun(string folder, string repo, long id) =>
        Run(folder, "gh", ["run", "rerun", id.ToString(CultureInfo.InvariantCulture), "--repo", repo, "--failed"], "GitHub Actions 重跑失敗");

    /// <summary>等到跑完。</summary>
    /// <param name="after">只看這一次之後的結果。剛要求重跑時，GitHub 會先回上一次的。</param>
    private async Task<CheckRun> CompletedAsync(string folder, string repo, long id, int after, string what)
    {
        var url = "";
        for (var time = 1; time <= WatchTimes; time++)
        {
            try
            {
                var run = View(folder, repo, id);
                url = run.Url;
                if (run.Status == "completed" && run.Attempt > after) return run;
            }
            catch (InvalidOperationException ex)
            {
                output.WriteLine(ex.Message);
            }

            await wait(WatchInterval);
        }

        throw new ReleaseProblem($"{what}經過 1 小時仍未完成", $"查看 {url}，完成後再重試。");
    }

    private List<CheckRun> Runs(string folder, string repo, string workflow, string failure)
    {
        var printed = Run(
            folder, "gh", ["run", "list", "--repo", repo, "--workflow", workflow, "--limit", RunLimit.ToString(CultureInfo.InvariantCulture), "--json", RunFields], failure);
        return Parse<List<CheckRun>>(printed, "gh run list", json => [.. json.EnumerateArray().Select(Read)]);
    }

    private CheckRun View(string folder, string repo, long id)
    {
        var printed = Run(folder, "gh", ["run", "view", id.ToString(CultureInfo.InvariantCulture), "--repo", repo, "--json", "attempt,status,conclusion,url,jobs"], "查不到 GitHub Actions 的結果");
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
            throw new ReleaseProblem($"{command} 的結果無法讀取", details: printed, inner: ex);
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
        Unfinished(run, job => job.GetProperty("steps").GetArrayLength() > 0),
        WithoutMachine(run));

    // 沒過的每一項都一個步驟也沒跑，才是電腦不夠。有人自己取消時，整體的結果是 cancelled
    private static IReadOnlyList<string> WithoutMachine(JsonElement run) =>
        Text(run, "conclusion") == "failure" && Unfinished(run, job => job.GetProperty("steps").GetArrayLength() > 0).Count == 0 ? Unfinished(run, _ => true) : [];

    private static IReadOnlyList<string> Unfinished(JsonElement run, Func<JsonElement, bool> isListed) => run.TryGetProperty("jobs", out var jobs)
        ? [.. jobs.EnumerateArray().Where(job => Text(job, "conclusion") is not ("success" or "skipped" or "")).Where(isListed).Select(job => Text(job, "name"))]
        : [];

    private static string Text(JsonElement run, string name) => run.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    private string Run(string folder, string file, IReadOnlyList<string> arguments, string failure)
    {
        var (exitCode, printed) = shell.Run(file, arguments, folder);
        var text = printed.Trim();
        return exitCode == 0 ? text : throw new ReleaseProblem(text.Length == 0 ? failure : $"{failure}：{text.Split('\n')[^1].Trim()}", details: text);
    }

    /// <summary>GitHub 上的 Release，和已經傳完的檔案。</summary>
    private sealed record Found(bool IsDraft, IReadOnlyList<(string Name, long Size)> Files);

    /// <param name="Failed">真的跑了但沒過的項目。</param>
    /// <param name="WithoutMachine">沒有電腦可以跑的項目。有任何一項真的沒過時是空的。</param>
    private sealed record CheckRun(
        long Id, int Attempt, string HeadBranch, string HeadSha, string Status, string Conclusion, string Url, IReadOnlyList<string> Failed, IReadOnlyList<string> WithoutMachine);
}
