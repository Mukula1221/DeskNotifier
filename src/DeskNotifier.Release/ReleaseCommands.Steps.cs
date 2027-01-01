using System.Security.Cryptography;
using System.Text.Json;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

// release（插件）的每一步
internal sealed partial class ReleaseCommands
{
    private const string CheckStep = "check";
    private const string BuildStep = "build";
    private const string ScanStep = "scan";
    private const string PackStep = "pack";
    private const string UploadStep = "upload";
    private const string LiveStep = "live";
    private const string ConfirmStep = "confirm";

    /// <summary>
    /// <c>release</c>：打包每個插件，和目前發布的插件索引比過版本，產生下一份插件索引並簽章，寫到 <c>{Output}/{tag}</c>，tag 是今天的日期。
    /// 加了 <c>--publish</c> 就接著上傳到 GitHub，做到哪裡存在 <c>{Output}</c>，停下來之後可以接著做。沒加就印出上傳的指令，失敗時什麼都不留。
    /// </summary>
    /// <param name="options">指令的參數。</param>
    /// <param name="maintainer">問金鑰的密碼。這是唯一會問的事，而且在第一步之前。</param>
    public async Task ReleaseAsync(ReleaseOptions options, IMaintainer maintainer)
    {
        var progress = ReleaseProgress.Open(options.Output, options.Publish, options.Start, "插件", () => new ReleaseProgress
        {
            Title = "插件", GoLive = options.GoLive, AutoRetry = options.AutoRetry, First = options.First, Drop = [.. options.Drop],
        });
        progress.Log = options.Log;
        using var key = ReleaseKey.Ask(options.KeyPath, maintainer, board, trustedKeys);

        var work = options.Publish ? Path.Combine(Path.GetFullPath(options.Output), "work") : Directory.CreateTempSubdirectory("desk-notifier-release-").FullName;
        try
        {
            var run = new PluginRun(this, options, progress, key, work);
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
    /// <param name="work">放打包的中間檔。</param>
    private sealed class PluginRun(ReleaseCommands commands, ReleaseOptions options, ReleaseProgress progress, ECDsa key, string work)
    {
        private readonly string _repo = Path.GetFullPath(options.PluginsRepo);
        private PluginIndex? _current;
        private Dictionary<string, PluginPreview> _previews = [];
        private List<Released>? _plugins;

        private string GitHubRepo => GitHubReleases.OwnerAndName(options.Source);

        // 每個插件打包的結果，接著做的時候才不用再打包一次
        private string PackedList => Path.Combine(work, "packed.json");

        private ReleaseUpload Upload => new(GitHubRepo, _repo, progress.Tag!, progress.Commit!, DeskKitCommit: null, FolderOf(progress.Tag!), progress.Files);

        public IReadOnlyList<ReleaseStep> Steps()
        {
            List<ReleaseStep> steps =
            [
                new(CheckStep, "檢查環境", "依照原因處理後再重試。", CheckAsync) { Retry = StepRetry.OnlyTemporary, AlwaysRuns = true },
                new(BuildStep, "編譯", "查看紀錄檔裡的編譯錯誤。", Do(Build)) { CleanUp = () => DeleteFolder(work) },
                new(ScanStep, "掃描檔案內容", "修正後 commit 並推送，再重試。", ScanAsync) { Retry = StepRetry.OnlyTemporary, CleanUp = () => DeleteFolder(Path.Combine(work, "contents")) },
                new(PackStep, "打包和簽章", "查看紀錄檔。", PackAsync) { CleanUp = () => { if (progress.Tag is { } tag) DeleteFolder(FolderOf(tag)); } },
            ];
            if (!options.Publish) return steps;

            steps.Add(new(UploadStep, "上傳檔案", "確認網路後再重試。", Do(() => commands.Publisher.Upload(Upload))));
            if (!progress.GoLive) return steps;

            steps.AddRange(
            [
                new(LiveStep, "設為正式版", "確認可以連線到 GitHub 後再重試。", Do(() => commands.Publisher.GoLive(Upload))),
                new(ConfirmStep, "確認下載", "已公開，不要刪除。過幾分鐘再重試。", () =>
                    commands.Publisher.ConfirmAsync(progress.Tag!, () => commands.CheckPublishedAsync(options.Source, progress.Serial))),
            ]);
            return steps;
        }

        public string State() =>
            progress.Has(LiveStep) ? $"插件 {progress.Tag} 已公開"
            : progress.Has(UploadStep) ? $"草稿 {progress.Tag} 已建立，尚未公開"
            : progress.Has(PackStep) ? $"插件 {progress.Tag} 已打包，草稿未完成，尚未公開"
            : "沒有公開任何檔案";

        public void Finish()
        {
            var (tag, board) = (progress.Tag!, commands.Board);
            if (!options.Publish)
            {
                commands.PrintUpload(options.Source, tag, progress.Serial, FolderOf(tag), progress.Files);
                return;
            }

            board.WriteLine();
            if (progress.GoLive)
            {
                board.WriteLine($"插件 {tag} 已發布");
                board.WriteLine($"https://github.com/{GitHubRepo}/releases/tag/{tag}");
                return;
            }

            board.WriteLine($"插件 {tag} 的草稿已建立，尚未公開");
            board.WriteLine("設為正式版：");
            board.WriteLine(GitHubReleases.GoLiveCommand(GitHubRepo, tag));
            board.WriteLine(CheckCommand(options.Source, progress.Serial));
        }

        private static Func<Task> Do(Action action) => () =>
        {
            action();
            return Task.CompletedTask;
        };

        private string FolderOf(string tag) => Path.Combine(Path.GetFullPath(options.Output), tag);

        // 接著做的時候也會跑，所以插件有新的 commit 也查得出來
        private async Task CheckAsync()
        {
            if (progress.Has(LiveStep)) return;
            string? commit = null;
            if (options.Publish)
            {
                commands.Publisher.CheckSignedIn();
                if (progress.Leftover is { } left)
                {
                    Discard(left);
                    progress.Leftover = null;
                }

                // 標籤建立在這個 commit。插件 repo 有沒推送的改動的話，打包的程式和標籤上的程式會不一樣
                commit = commands.Publisher.PushedCommit(_repo);
                if (progress.Commit is { } last && last != commit) StartOver("插件有新的 commit");
            }

            if (progress.First) await IndexFile.RefusePublishedAsync(commands.Downloader, PluginReleases.IndexAddress(options.Source), PluginIndex.MaxBytes, "插件索引");
            else _current = await commands.PublishedAsync(options.Source);
            if (progress.Has(PackStep) && progress.Serial != (_current?.Serial ?? 0) + 1) StartOver("GitHub 上已經有更新的發布");
            progress.Commit = commit;
            _previews = Previews(_repo);
        }

        private void StartOver(string why)
        {
            commands.Board.Note("變更", $"{why}，從第一步重新開始");
            if (progress.Tag is { } tag && !Discard(tag)) throw GitHubPublisher.AlreadyPublic(tag);
            DeleteFolder(work);
            progress.Reset();
        }

        private bool Discard(string tag)
        {
            if (!commands.Publisher.Discard(GitHubRepo, _repo, tag)) return false;
            DeleteFolder(FolderOf(tag));
            return true;
        }

        private void Build()
        {
            var packed = _previews.Keys.ToDictionary(project => project, project => commands.Pack(project, Path.Combine(work, "packed")));
            Directory.CreateDirectory(work);
            File.WriteAllText(PackedList, JsonSerializer.Serialize(packed));
        }

        private async Task ScanAsync()
        {
            commands.ScanContents(await PluginsAsync(), Path.Combine(work, "contents"));
        }

        private async Task PackAsync()
        {
            var plugins = await PluginsAsync();
            var tag = PluginReleases.NextTag(DateOnly.FromDateTime(commands.Time.GetLocalNow().DateTime), _current?.Tag);

            // 確認過才記下標籤。沒有記的話，重試時不能把別人放在那裡的資料夾刪掉
            if (progress.Tag != tag) ReleaseFolder.RefuseExisting(FolderOf(tag));
            (progress.Tag, progress.Serial) = (tag, (_current?.Serial ?? 0) + 1);

            var json = commands.IndexJson(options.Source, progress.Serial, tag, plugins);
            var signature = IndexFile.Sign(key, json);
            commands.Verify(json, signature, options.Source, plugins);
            Write(FolderOf(tag), json, signature, plugins);
            progress.Files = [.. Uploaded(plugins)];
            DeleteFolder(work);
        }

        private async Task<List<Released>> PluginsAsync() => _plugins ??= await commands.CollectAsync(
            options, progress.Drop, _current, JsonSerializer.Deserialize<Dictionary<string, PackedPlugin>>(File.ReadAllText(PackedList))!, _previews, work);
    }

    // 主要建構式的參數在巢狀的類別裡用不到
    private Downloader Downloader => downloader;

    private StepBoard Board => board;

    private IReleasePublisher Publisher => publisher;

    private TimeProvider Time => time;

    private Func<string, string, PackedPlugin> Pack => pack;
}
