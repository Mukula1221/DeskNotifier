using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DeskKit.Core.Updates;
using DeskKit.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

// host-release 的每一步
internal sealed partial class HostReleaseCommands
{
    private const string CheckStep = "check";
    private const string MacStep = "mac";
    private const string TestStep = "test";
    private const string BuildStep = "build";
    private const string ScanStep = "scan";
    private const string PackStep = "pack";
    private const string TagStep = "tag";
    private const string UploadStep = "upload";
    private const string GitHubStep = "github";
    private const string LiveStep = "live";
    private const string ConfirmStep = "confirm";

    // dotnet test 照系統的語言印「已失敗 名稱 (236ms)」或「failed 名稱 (236ms)」
    [GeneratedRegex(@"^(?:已失敗|failed) (?<name>\S.*?) \([^()]*\)\s*$", RegexOptions.Multiline)]
    private static partial Regex FailedTest { get; }

    /// <summary>
    /// <c>host-release</c>：照設計第 18.3 節的順序檢查、測試、編譯、掃描、打包、簽章，寫到 <c>{Output}/v{版本}</c>。
    /// 加了 <c>--publish</c> 就接著上傳到 GitHub，做到哪裡存在 <c>{Output}</c>，停下來之後可以接著做。沒加就印出接下來要執行的指令，失敗時什麼都不留。
    /// </summary>
    /// <param name="options">指令的參數。</param>
    /// <param name="maintainer">問金鑰的密碼。這是唯一會問的事，而且在第一步之前。</param>
    public async Task HostReleaseAsync(HostReleaseOptions options, IMaintainer maintainer)
    {
        var progress = ReleaseProgress.Open(options.Output, options.Publish, options.Start, "主程式", () => new ReleaseProgress
        {
            Title = "主程式", Mac = options.Mac, GoLive = options.GoLive, AutoRetry = options.AutoRetry, First = options.First, WithPlugins = options.WithPlugins,
        });
        progress.Log = options.Log;
        using var key = ReleaseKey.Ask(options.KeyPath, maintainer, board, trustedKeys);

        // 只打包的話，失敗時什麼都不留，放在暫存區。要上傳的話留著，才能接著做
        var work = options.Publish ? Path.Combine(Path.GetFullPath(options.Output), "work") : Directory.CreateTempSubdirectory("desk-notifier-host-release-").FullName;
        try
        {
            var run = new HostRun(this, options, progress, key, work);
            await new StepRunner(board, output, progress, options.Publish ? options.Output : null).RunAsync(run.Steps(), options.Start, run.State);
            run.Finish();
            if (options.Publish) ReleaseProgress.Delete(options.Output);
        }
        finally
        {
            if (!options.Publish) DeleteFolder(work);
        }
    }

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>一次發布。</summary>
    /// <param name="commands">共用的檢查和打包。</param>
    /// <param name="options">指令的參數。</param>
    /// <param name="progress">做到哪裡。</param>
    /// <param name="key">簽章的金鑰。</param>
    /// <param name="work">放編譯和打包的中間檔。</param>
    private sealed class HostRun(HostReleaseCommands commands, HostReleaseOptions options, ReleaseProgress progress, ECDsa key, string work)
    {
        private readonly string _repo = Path.GetFullPath(options.Repo);
        private readonly string _deskKit = Path.GetFullPath(Path.Combine(options.Repo, "..", "deskkit"));
        private readonly string _publish = Path.Combine(work, "publish");
        private Version _version = new();
        private ChangelogEntry? _entry;
        private HostIndex? _previous;
        private Published? _oldMac;
        private List<(string Word, string What)> _words = [];

        private string GitHubRepo => GitHubReleases.OwnerAndName(options.Source);

        private string Tag => $"v{_version}";

        private string Released => Path.Combine(Path.GetFullPath(options.Output), Tag);

        private ReleaseUpload Upload => new(GitHubRepo, _repo, Tag, progress.Commit!, progress.DeskKitCommit, Released, progress.Files);

        public IReadOnlyList<ReleaseStep> Steps()
        {
            List<ReleaseStep> steps =
            [
                new(CheckStep, "檢查環境", "依照原因處理後再重試。", CheckAsync) { Retry = StepRetry.OnlyTemporary, AlwaysRuns = true },
            ];
            if (progress.Mac)
            {
                steps.Add(new(MacStep, "取得 macOS 版", "確認可以連線到 GitHub 後再重試。", MacAsync)
                {
                    CleanUp = () =>
                    {
                        DeleteFolder(Path.Combine(work, "macos"));
                        DeleteFolder(Path.Combine(work, "macos-full"));
                    },
                });
            }

            steps.AddRange(
            [
                new(TestStep, "執行測試", "修正沒通過的測試，commit 並推送後再重試。", Do(Test)),
                new(BuildStep, "編譯", "查看紀錄檔裡的編譯錯誤。", Do(Build)) { CleanUp = () => DeleteFolder(_publish) },
                new(ScanStep, "掃描檔案內容", "從程式移除這個字，commit 並推送後再重試。", Do(() => PublicFiles.Scan(_publish, _words))) { Retry = StepRetry.Never },
                new(PackStep, "打包和簽章", "查看紀錄檔。", PackAsync)
                {
                    CleanUp = () =>
                    {
                        DeleteFolder(Path.Combine(work, "vpk"));
                        DeleteFolder(Path.Combine(work, "previous"));
                        DeleteFolder(Released);
                    },
                },
            ]);
            if (!options.Publish) return steps;

            steps.AddRange(
            [
                new(TagStep, "建立標籤", "確認可以連線到 GitHub，而且有寫入權限。", TagAsync),
                new(UploadStep, "上傳檔案", "確認網路後再重試。", Do(() => commands.Publisher.Upload(Upload))),
                new(GitHubStep, "GitHub 檢查", "確認可以連線到 GitHub 後再重試。", () => commands.Publisher.CheckAsync(Upload, progress.OldChecks ?? [], progress.CheckId, FoundCheck)),
            ]);
            if (!progress.GoLive) return steps;

            steps.AddRange(
            [
                new(LiveStep, "設為正式版", "確認可以連線到 GitHub 後再重試。", Do(() => commands.Publisher.GoLive(Upload))),
                new(ConfirmStep, "確認下載", "已公開，不要刪除。過幾分鐘再重試。", () =>
                    commands.Publisher.ConfirmAsync(Tag, () => commands.CheckPublishedAsync(options.Source, Tag, progress.Mac))),
            ]);
            return steps;
        }

        public string State() =>
            progress.Has(LiveStep) ? $"{Tag} 已公開"
            : progress.Has(UploadStep) ? $"標籤 {Tag} 和草稿已建立，尚未公開"
            : progress.Has(TagStep) ? $"標籤 {Tag} 已建立，草稿未完成，尚未公開"
            : progress.Has(PackStep) ? $"{Tag} 已打包，標籤未建立，尚未公開"
            : "這次沒有建立標籤，也沒有公開任何檔案";

        public void Finish()
        {
            if (!options.Publish)
            {
                commands.PrintNext(options.Source, Tag, progress.DeskKitCommit!, Released, progress.Files, progress.Mac);
                return;
            }

            var board = commands.Board;
            board.WriteLine();
            if (progress.GoLive)
            {
                board.WriteLine($"Desk Notifier {_version} 已發布");
                board.WriteLine($"{Repository(options.Source)}/releases/tag/{Tag}");
            }
            else
            {
                board.WriteLine($"Desk Notifier {_version} 的草稿已建立，尚未公開");
                board.WriteLine("設為正式版：");
                board.WriteLine(GitHubReleases.GoLiveCommand(GitHubRepo, Tag));
                board.WriteLine(CheckCommand(options.Source, Tag, progress.Mac));
            }

            if (progress.FailedTests.Count == 0) return;
            board.WriteLine();
            board.WriteLine("重試後才通過的測試：");
            foreach (var test in progress.FailedTests) board.WriteLine($"  {test}");
        }

        private static Func<Task> Do(Action action) => () =>
        {
            action();
            return Task.CompletedTask;
        };

        // 接著做的時候也會跑，所以程式、deskkit 或 .NET 變了都查得出來
        private async Task CheckAsync()
        {
            // 已經公開的只剩確認下載，其他的都不能再動。這時候版本號可能已經改成下一版
            if (progress.Has(LiveStep))
            {
                _version = Version.Parse(progress.Tag![1..]);
                return;
            }

            (_version, _entry, _) = Checked(_repo, tag: null);
            progress.Title = $"主程式 {_version}";
            if (options.Publish) commands.Publisher.CheckSignedIn();
            if (progress.Leftover is { } left)
            {
                // 已經是正式版的不用刪，版本號要換成下一版，後面的檢查會說
                Discard(left);
                progress.Leftover = null;
            }

            var (head, deskKit) = Heads();
            if (progress.Tag is { } tag && (tag, progress.Commit, progress.DeskKitCommit) != (Tag, head, deskKit)) StartOver("程式有新的 commit");
            if (!progress.Has(PackStep)) RefuseTag();
            if (progress.Tag is null) ReleaseFolder.RefuseExisting(Released);

            var runtime = await CheckPublishedVersionAsync();
            _words = commands.ForbiddenWords(options.ForbiddenPath);
            CheckTools(_repo);
            if (progress.Runtime is { } last && last != runtime.ToString() && !progress.Has(PackStep)) StartOver($"微軟發布了新的 .NET {runtime}");

            (progress.Tag, progress.Commit, progress.DeskKitCommit, progress.Runtime) = (Tag, head, deskKit, runtime.ToString());
            if (!progress.Has(PackStep)) commands.Run(_repo, "dotnet tool restore 失敗", "dotnet", "tool", "restore");
        }

        private async Task<Version> CheckPublishedVersionAsync()
        {
            if (progress.First) await IndexFile.RefusePublishedAsync(commands.Downloader, HostReleases.IndexAddress(options.Source, HostSystem.Windows), HostIndex.MaxBytes, "主程式索引");
            else _previous = await commands.PublishedAsync(options.Source, HostSystem.Windows, "第一次發布時加 --first。");
            if (_previous is not null && _version <= _previous.Version)
                throw new ReleaseProblem($"版本 {_version} 沒有比目前發布的 {_previous.Version} 新", $"更新 Directory.Build.props 的 <Version> 和 {Changelog.FileName}。");
            if (progress.Has(PackStep) && progress.Serial != (_previous?.Serial ?? 0) + 1) StartOver("GitHub 上已經有更新的發布");

            // macOS 的主程式從最新的 Release 抓自己的索引。這次不發布 macOS 版的話，要把上一份帶過去，不然檢查更新會說找不到
            _oldMac = progress.Mac || _previous is null ? null : await commands.FindPublishedAsync(options.Source, HostSystem.MacOS);
            return (await DotNetReleases.GetAsync(commands.Downloader)).Latest;
        }

        // 設計第 18.3 節第 1 步。Actions 照標籤訊息裡的 deskkit commit 編譯，所以 deskkit 目前的 commit 也要已經推上去
        private (string Head, string DeskKit) Heads()
        {
            var shell = commands.Shell;
            var head = shell.PushedMain(_repo, "desk-notifier");
            if (!Directory.Exists(_deskKit)) throw new ReleaseProblem($"找不到 deskkit：{_deskKit}", "把 deskkit 放在 desk-notifier 旁邊。");
            if (shell.Git(_deskKit, "status", "--porcelain").Length > 0) throw new ReleaseProblem("deskkit 有未 commit 的改動", "commit 或還原這些改動。");
            shell.Git(_deskKit, "fetch", "origin", "main");
            var (exitCode, printed) = shell.Run("git", ["merge-base", "--is-ancestor", "HEAD", "origin/main"], _deskKit);
            if (exitCode != 0) throw new ReleaseProblem("deskkit 目前的 commit 不在 origin/main", "推送 deskkit 後再重試。", printed.Trim());
            return (head, shell.Git(_deskKit, "rev-parse", "HEAD"));
        }

        private void RefuseTag()
        {
            const string help = "已經發布過的版本不能再發布，更新版本號。";
            if (commands.Shell.Git(_repo, "tag", "-l", Tag).Length > 0) throw new ReleaseProblem($"本機已經有標籤 {Tag}", help);
            if (commands.Shell.Git(_repo, "ls-remote", "--tags", "origin", $"refs/tags/{Tag}").Length > 0) throw new ReleaseProblem($"GitHub 上已經有標籤 {Tag}", help);
        }

        // 測試過的和要發布的必須是同一份
        private void StartOver(string why)
        {
            commands.Board.Note("變更", $"{why}，從第一步重新開始");
            if (progress.Tag is { } tag && !Discard(tag)) throw GitHubPublisher.AlreadyPublic(tag);
            progress.Reset();
        }

        private bool Discard(string tag)
        {
            if (options.Publish && !commands.Publisher.Discard(GitHubRepo, _repo, tag)) return false;
            DeleteFolder(Path.Combine(Path.GetFullPath(options.Output), tag));
            DeleteFolder(work);
            return true;
        }

        private Task MacAsync()
        {
            Directory.CreateDirectory(work);
            return commands.MacAsync(options.Source, _repo, progress.Commit!, _version, Version.Parse(progress.Runtime!), _words, work);
        }

        private void Test()
        {
            var (exitCode, printed) = commands.Shell.Run("dotnet", ["test", "--solution", Solution, "-c", "Release"], _repo);
            if (exitCode == 0) return;
            string[] failed = [.. FailedTest.Matches(printed.ReplaceLineEndings("\n")).Select(match => match.Groups["name"].Value).Distinct()];
            throw new ReleaseProblem(failed.Length == 0 ? "測試沒有完成" : $"{failed.Length} 個測試沒通過", failed.Length == 0 ? "查看紀錄檔。" : null, printed.Trim(), failedTests: failed);
        }

        private void Build()
        {
            var runtime = Version.Parse(progress.Runtime!);

            // 沒指定的話，帶的是這台電腦的 SDK 那一版，SDK 沒更新就會少了安全更新
            commands.Run(
                _repo, "dotnet publish 失敗", "dotnet", "publish", AppProject, "-c", "Release", "-r", "win-x64", "--self-contained", "-o", _publish, "--nologo",
                $"-p:RuntimeFrameworkVersion={runtime}");
            CheckIncludedRuntime(_publish, runtime);
        }

        private async Task PackAsync()
        {
            var packed = Directory.CreateDirectory(Path.Combine(work, "vpk")).FullName;
            if (_previous is not null) await commands.PutPreviousAsync(options.Source, _previous, Path.Combine(work, "previous"), packed);

            var notes = Path.Combine(work, "notes.md");
            File.WriteAllText(notes, Bullets(_entry!.Items), Utf8);
            commands.Run(
                _repo, "vpk pack 失敗", "dotnet", "vpk", "pack", "--packId", PackId, "--packVersion", _version.ToString(), "--packDir", _publish,
                "--runtime", "win-x64", "--packTitle", "Desk Notifier", "--mainExe", "DeskNotifier.exe", "--shortcuts", "StartMenuRoot",
                "--outputDir", packed, "--releaseNotes", notes);
            var files = Collect(packed, _version, _previous);
            var mac = progress.Mac ? MacPacked(Path.Combine(work, "macos"), _version) : null;

            // 兩個系統用同一個流水號。每次發布都加一，所以 macOS 隔幾版才發一次也不會倒退
            progress.Serial = (_previous?.Serial ?? 0) + 1;
            List<Signed> signed = [];
            foreach (var (system, packages, from) in new[] { (HostSystem.Windows, files, _previous?.Version), (HostSystem.MacOS, mac, null) })
            {
                if (packages is null) continue;
                var json = commands.IndexJson(options.Source, progress.Serial, Tag, _version, _entry, system, packages, from);
                var signature = IndexFile.Sign(key, json);
                commands.Verify(json, signature, options.Source, system, packages);
                signed.Add(new Signed(system, json, signature, packages));
            }

            (string Name, byte[] Content)[] carried = _oldMac is null ? [] :
            [
                (HostReleases.IndexFileName(HostSystem.MacOS), _oldMac.Json),
                (HostReleases.SignatureFileName(HostSystem.MacOS), _oldMac.Signature),
            ];
            Write(Released, signed, carried, ReleaseNotes(_version, _entry, files, mac, _oldMac?.Index.Tag, options.Source));
            progress.Files = [.. signed.SelectMany(s => s.FileNames), .. carried.Select(file => file.Name)];

            // 要發布的檔案都在另一個資料夾了
            DeleteFolder(work);
        }

        private Task TagAsync()
        {
            // 刪掉標籤重推時，同一個 commit 已經有上一次的 Release check，不能拿它的結果
            progress.OldChecks ??= [.. commands.Publisher.Checks(Upload)];
            Save();
            return commands.Publisher.TagAsync(Upload);
        }

        private void FoundCheck(long id)
        {
            progress.CheckId = id;
            Save();
        }

        private void Save() => progress.Save(options.Output);
    }

    // 主要建構式的參數在巢狀的類別裡用不到
    private Downloader Downloader => downloader;

    private StepBoard Board => board;

    private IReleaseShell Shell => shell;

    private IReleasePublisher Publisher => publisher;
}
