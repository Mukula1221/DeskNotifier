using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using DeskKit.Core.Updates;
using DeskKit.Updates;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary><c>host-release</c> 的參數。</summary>
/// <param name="Repo">desk-notifier 的資料夾，旁邊要有 deskkit。</param>
/// <param name="KeyPath">私鑰檔。</param>
/// <param name="ForbiddenPath">不能出現在打包結果的字，一行一個，<c>#</c> 開頭是註解。要放在任何 git repo 外面。</param>
/// <param name="Output">放 <c>v{版本}</c> 資料夾的地方。</param>
/// <param name="Source">Releases 的網址，主程式索引的 <c>source</c>。</param>
/// <param name="First">第一次發布，還沒有任何 Release。</param>
/// <param name="Publish">做完接著打標籤、上傳、等 Release check，問過維護者再改成正式。沒有的話只印出接下來要跑的指令。</param>
/// <param name="Mac">一起發布 GitHub 打包好的 macOS 版。</param>
internal sealed record HostReleaseOptions(
    string Repo, string KeyPath, string ForbiddenPath, string Output, Uri Source, bool First, bool Publish = false, bool Mac = false);

/// <summary>
/// 維護者發布主程式的指令（設計第 17、18 節）：<c>check</c> 檢查版本號和版本紀錄，<c>host-release</c> 編譯、測試、打包、簽章，
/// <c>check-published --host</c> 確認發布成功，<c>check-runtime</c> 看發布出去的 .NET 有沒有少安全更新。
/// 任何一步有問題就丟 <see cref="InvalidOperationException"/>，訊息可以直接給維護者看，什麼檔案都不留。
/// </summary>
/// <param name="downloader">抓目前發布的主程式索引和套件，還有微軟的 .NET 版本資料。</param>
/// <param name="output">印給維護者看的訊息。</param>
/// <param name="trustedKeys">主程式內建的公鑰清單，平常是 <see cref="SigningKeys.Trusted"/>。</param>
/// <param name="shell">執行 git、dotnet 和 vpk。</param>
/// <param name="publisher">加 <c>--publish</c> 時上傳到 GitHub。</param>
/// <param name="thisComputer">這台電腦的帳號名稱、電腦名稱和家目錄，不能出現在打包結果。</param>
/// <param name="time">主程式索引的 <c>published</c>。</param>
internal sealed class HostReleaseCommands(
    Downloader downloader,
    TextWriter output,
    IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys,
    IReleaseShell shell,
    IReleasePublisher publisher,
    IReadOnlyList<string> thisComputer,
    TimeProvider time)
{
    // packId 改了，Velopack 會當成另一個程式，裝好的那一份收不到更新，所以寫死、不收參數（設計第 8 節）
    private const string PackId = DeskNotifierReleases.PackageId;
    private const string SetupFile = PackId + "-win-Setup.exe";
    private const string PortableFile = PackId + "-win-Portable.zip";
    private const string Solution = "DeskNotifier.slnx";
    private const string AppProject = "src/DeskNotifier.App/DeskNotifier.App.csproj";
    private const string ReleaseNotesFileName = "release-notes.md";
    private const string RuntimeConfigFile = "DeskNotifier.runtimeconfig.json";
    private const string PluginHostRuntimeConfigFile = "DeskNotifier.PluginHost.runtimeconfig.json";
    private const string Untrusted = "這把金鑰的公鑰不在主程式的公鑰清單裡，簽出去主程式不會接受";

    // 設計第 16 節：full 套件現在約 50 MB，超過 60 MB 多半是多打包了東西
    private const long MaxFullBytes = 60L * 1024 * 1024;

    private static readonly TimeSpan IndexTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(10);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// <c>check</c>：<c>CHANGELOG.md</c> 和 <c>Directory.Build.props</c> 的版本號對得上，給了標籤時標籤也要對。
    /// 旁邊 deskkit 的版本號也要和 <c>DeskKitVersion</c> 一樣。
    /// </summary>
    /// <param name="repo">desk-notifier 的資料夾。</param>
    /// <param name="tag">要打的標籤，例如 <c>v0.5.1</c>。沒有的話不檢查。</param>
    public void Check(string repo, string? tag)
    {
        var (version, _, deskKit) = Checked(repo, tag);
        output.WriteLine($"{Changelog.FileName} 和版本號 {version} 對得上，旁邊是 deskkit {deskKit}。");
    }

    /// <summary>
    /// <c>host-release</c>：照設計第 18.3 節的順序檢查 git 和版本、編譯並跑全部測試、掃描、打包、簽章，
    /// 寫到 <c>{Output}/v{版本}</c>。全部做完才寫檔。接著加了 <c>--publish</c> 就上傳，沒加就印出接下來要跑的指令。
    /// </summary>
    public async Task HostReleaseAsync(HostReleaseOptions options, string password)
    {
        var repo = Path.GetFullPath(options.Repo);
        var deskKit = Path.GetFullPath(Path.Combine(repo, "..", "deskkit"));

        output.WriteLine("檢查版本號和版本紀錄");
        var (version, entry, _) = Checked(repo, tag: null);
        var tag = $"v{version}";
        var folder = Path.Combine(Path.GetFullPath(options.Output), tag);
        RefuseExisting(folder);

        output.WriteLine("檢查 git");
        var (head, deskKitCommit) = CheckGit(repo, deskKit, tag);
        if (options.Publish) publisher.CheckSignedIn();

        output.WriteLine("抓目前發布的主程式索引");
        var previous = options.First ? await NothingPublishedAsync(options.Source) : await PublishedAsync(options.Source, HostSystem.Windows, "第一次發布要加 --first。");
        if (previous is not null && version <= previous.Version)
            throw new InvalidOperationException($"這次的版本 {version} 沒有比目前發布的 {previous.Version} 新。先改 Directory.Build.props 的 <Version> 和 {Changelog.FileName}。");

        // macOS 的主程式從最新的 Release 抓自己的索引。這次不發布 macOS 版的話，要把上一份帶過去，不然檢查更新會說找不到
        var oldMac = options.Mac || previous is null ? null : await FindPublishedAsync(options.Source, HostSystem.MacOS);
        if (oldMac is not null) output.WriteLine($"macOS 版維持 {oldMac.Index.Tag}");

        using var key = ReleaseKey.Load(options.KeyPath, password);
        if (!trustedKeys.Any(k => k.Span.SequenceEqual(key.ExportSubjectPublicKeyInfo()))) throw new InvalidOperationException(Untrusted);

        var words = ForbiddenWords(options.ForbiddenPath);
        CheckTools(repo);
        var runtime = (await DotNetReleases.GetAsync(downloader)).Latest;

        string[] upload;
        var work = Directory.CreateTempSubdirectory("desk-notifier-host-release-");
        try
        {
            // 先抓：GitHub 沒有打包的話，不用等測試跑完才知道
            var mac = options.Mac ? await MacAsync(options.Source, repo, head, version, runtime, words, work.FullName) : null;
            Run(repo, "dotnet tool restore 失敗", "dotnet", "tool", "restore");
            output.WriteLine("跑全部的測試，要幾分鐘");
            Run(repo, "測試沒有全過，沒有打包", "dotnet", "test", "--solution", Solution, "-c", "Release");
            output.WriteLine($"編譯要發布的檔案，裡面帶著 .NET {runtime}");
            var publish = Path.Combine(work.FullName, "publish");

            // 沒指定的話，帶的是這台電腦的 SDK 那一版，SDK 沒更新就會少了安全更新
            Run(
                repo, "dotnet publish 失敗", "dotnet", "publish", AppProject, "-c", "Release", "-r", "win-x64", "--self-contained", "-o", publish, "--nologo",
                $"-p:RuntimeFrameworkVersion={runtime}");
            CheckIncludedRuntime(publish, runtime);

            output.WriteLine("掃描要打包的檔案");
            PublicFiles.Scan(publish, words);

            var packed = Directory.CreateDirectory(Path.Combine(work.FullName, "vpk")).FullName;
            if (previous is not null) await PutPreviousAsync(options.Source, previous, Path.Combine(work.FullName, "previous"), packed);

            output.WriteLine("打包");
            var notes = Path.Combine(work.FullName, "notes.md");
            File.WriteAllText(notes, Bullets(entry.Items), Utf8);
            Run(
                repo, "vpk pack 失敗", "dotnet", "vpk", "pack", "--packId", PackId, "--packVersion", version.ToString(), "--packDir", publish,
                "--runtime", "win-x64", "--packTitle", "Desk Notifier", "--mainExe", "DeskNotifier.exe", "--shortcuts", "StartMenuRoot",
                "--outputDir", packed, "--releaseNotes", notes);
            var files = Collect(packed, version, previous);

            output.WriteLine("簽章");
            List<Signed> signed = [];
            foreach (var (system, packages, from) in new[] { (HostSystem.Windows, files, previous?.Version), (HostSystem.MacOS, mac, null) })
            {
                if (packages is null) continue;

                // 兩個系統用同一個流水號。每次發布都加一，所以 macOS 隔幾版才發一次也不會倒退
                var json = IndexJson(options.Source, (previous?.Serial ?? 0) + 1, tag, version, entry, system, packages, from);
                var signature = Encoding.ASCII.GetBytes(Convert.ToBase64String(
                    key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
                Verify(json, signature, options.Source, system, packages);
                signed.Add(new Signed(system, json, signature, packages));
            }

            (string Name, byte[] Content)[] carried = oldMac is null ? [] :
            [
                (HostReleases.IndexFileName(HostSystem.MacOS), oldMac.Json),
                (HostReleases.SignatureFileName(HostSystem.MacOS), oldMac.Signature),
            ];
            Write(folder, signed, carried, ReleaseNotes(version, entry, files, mac, oldMac?.Index.Tag, options.Source));
            upload = [.. signed.SelectMany(s => s.FileNames), .. carried.Select(file => file.Name)];
        }
        finally
        {
            work.Delete(recursive: true);
        }

        // 等 Actions 要十幾分鐘，暫存資料夾先刪掉，中途按 Ctrl+C 才不會留在暫存區
        if (options.Publish)
        {
            await publisher.PublishHostAsync(new HostUpload(
                OwnerAndName(options.Source), repo, tag, head, deskKitCommit, folder, Path.Combine(folder, ReleaseNotesFileName), upload,
                () => CheckPublishedAsync(options.Source, tag, options.Mac), CheckCommand(options.Source, tag, options.Mac)));
        }
        else
        {
            PrintNext(options.Source, tag, deskKitCommit, folder, upload, options.Mac);
        }
    }

    /// <summary><c>check-published --host</c>：抓目前發布的主程式索引，確認是 <paramref name="expectTag"/>，每個檔案都下載得到、SHA-256 也對。</summary>
    /// <param name="source">Releases 的網址。</param>
    /// <param name="expectTag">應該是哪一版。</param>
    /// <param name="mac">這一版也有 macOS，兩份主程式索引都要對。</param>
    public async Task CheckPublishedAsync(Uri source, string expectTag, bool mac)
    {
        var count = 0;
        foreach (var system in mac ? new[] { HostSystem.Windows, HostSystem.MacOS } : [HostSystem.Windows])
        {
            var index = await PublishedAsync(source, system, "Release 可能還是草稿。");
            if (index.Tag != expectTag)
                throw new InvalidOperationException($"目前發布的是 {index.Tag}，不是 {expectTag}。可能 Release 還是草稿，或沒有標成最新版。");

            var listed = new List<(string File, long Size, string Sha256)> { (index.Full.File, index.Full.Size, index.Full.Sha256) };
            if (index.Delta is { } delta) listed.Add((delta.File, delta.Size, delta.Sha256));
            if (index.Setup is { } setup) listed.Add((setup.File, setup.Size, setup.Sha256));
            if (index.Portable is { } portable) listed.Add((portable.File, portable.Size, portable.Sha256));

            var work = Directory.CreateTempSubdirectory("desk-notifier-check-");
            try
            {
                foreach (var (file, size, sha256) in listed) await DownloadAsync(source, index.Tag, file, size, sha256, work.FullName);
            }
            finally
            {
                work.Delete(recursive: true);
            }

            count += listed.Count;
        }

        output.WriteLine($"{expectTag} 發布好了：{count} 個檔案都下載得到，SHA-256 也對。");
    }

    /// <summary>
    /// <c>check-runtime</c>：看目前發布的 Windows 版和 macOS 版帶著哪一版 .NET，之後微軟有沒有出安全更新。有的話丟 <see cref="InvalidOperationException"/>，要再發布一版。
    /// </summary>
    public async Task CheckRuntimeAsync(Uri source)
    {
        var releases = await DotNetReleases.GetAsync(downloader);
        var windows = await PublishedAsync(source, HostSystem.Windows, "Release 可能還是草稿。");
        // 只發布 Windows 版的時候，macOS 版留在更早的那一份，帶的 .NET 可能比較舊
        var mac = (await FindPublishedAsync(source, HostSystem.MacOS))?.Index;

        var problems = await MissingUpdatesAsync("Windows 版", windows);
        var macProblems = mac is null ? [] : await MissingUpdatesAsync("macOS 版", mac);
        if (problems.Count + macProblems.Count == 0) return;

        throw new InvalidOperationException(string.Join(Environment.NewLine,
        [
            .. problems,
            .. macProblems,
            "照 CONTRIBUTING.md 的「發布新版」再發一版，打包時會用最新的 .NET。" + (macProblems.Count > 0 ? "要一起發布 macOS 版。" : ""),
        ]));

        async Task<IReadOnlyList<string>> MissingUpdatesAsync(string name, HostIndex index)
        {
            var included = await IncludedRuntimeAsync(source, index);
            var missing = releases.SecurityUpdatesAfter(included);
            if (missing.Count > 0) return [$"目前發布的 {name} {index.Tag} 帶的是 .NET {included}，少了 {string.Join('、', missing)} 的安全更新。"];

            output.WriteLine($"目前發布的 {name} {index.Tag} 帶的是 .NET {included}，沒有少安全更新。");
            return [];
        }
    }

    private async Task<Version> IncludedRuntimeAsync(Uri source, HostIndex index)
    {
        var work = Directory.CreateTempSubdirectory("desk-notifier-check-");
        try
        {
            return IncludedRuntime(await DownloadAsync(source, index.Tag, index.Full.File, index.Full.Size, index.Full.Sha256, work.FullName));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // GitHub 打包好的 macOS 版：確認來源，再和 Windows 版做一樣的檢查
    private async Task<Packed> MacAsync(
        Uri source, string repo, string commit, Version version, Version runtime, List<(string Word, string What)> words, string work)
    {
        var folder = Path.Combine(work, "macos");
        var (full, setup, portable) = (MacPackages.Full(version), MacPackages.Setup, MacPackages.Portable);
        await publisher.DownloadMacAsync(new MacDownload(OwnerAndName(source), repo, commit, folder, [full, setup, portable]));

        const string tool = "打包 macOS 版";
        var packed = new Packed(Required(folder, full, tool), null, Required(folder, setup, tool), Required(folder, portable, tool));
        CheckFull(packed.Full);

        // zip 裡壓縮過的內容找不到字，要先解開
        var opened = Path.Combine(work, "macos-full");
        ZipFile.ExtractToDirectory(packed.Full, opened);
        PublicFiles.Scan(opened, words);
        foreach (var file in new[] { RuntimeConfigFile, PluginHostRuntimeConfigFile })
        {
            var path = Directory.EnumerateFiles(opened, file, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidOperationException($"macOS 版裡沒有 {file}，看不出帶著哪一版 .NET，沒有發布。");
            using var content = File.OpenRead(path);
            var included = DotNetReleases.Included(content, file);
            if (included != runtime)
            {
                throw new InvalidOperationException(
                    $"macOS 版帶的是 .NET {included}，不是最新的 {runtime}，沒有發布。到 https://github.com/{OwnerAndName(source)}/actions/workflows/{MacPackages.Workflow} 按「Run workflow」重新打包，再發布一次。");
            }
        }

        return packed;
    }

    private static Version IncludedRuntime(string package)
    {
        try
        {
            using var zip = ZipFile.OpenRead(package);
            // 兩個系統的套件把程式放在不同的資料夾，所以只看檔名
            var entry = zip.Entries.FirstOrDefault(entry => entry.Name == RuntimeConfigFile)
                ?? throw new InvalidOperationException($"{Path.GetFileName(package)} 裡沒有 {RuntimeConfigFile}，看不出帶著哪一版 .NET。");
            using var content = entry.Open();
            return DotNetReleases.Included(content, RuntimeConfigFile);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"{Path.GetFileName(package)} 打不開：{ex.Message}", ex);
        }
    }

    // 主程式和插件執行程式各有一個 runtimeconfig.json，兩個都要對
    private static void CheckIncludedRuntime(string publish, Version runtime)
    {
        foreach (var file in new[] { RuntimeConfigFile, PluginHostRuntimeConfigFile })
        {
            using var content = File.OpenRead(Required(publish, file, "dotnet publish"));
            var included = DotNetReleases.Included(content, file);
            if (included != runtime) throw new InvalidOperationException($"{file} 寫的是 .NET {included}，不是這次要用的 {runtime}，沒有打包。");
        }
    }

    private static (Version Version, ChangelogEntry Entry, string DeskKit) Checked(string repo, string? tag)
    {
        var props = Path.Combine(repo, "Directory.Build.props");
        var changelog = Path.Combine(repo, Changelog.FileName);
        if (!File.Exists(props) || !File.Exists(changelog))
            throw new InvalidOperationException($"找不到 Directory.Build.props 或 {Changelog.FileName}，要在 desk-notifier 的資料夾執行：{repo}");

        var text = File.ReadAllText(changelog);
        var problems = Changelog.Problems(text, Property(props, "Version"), tag);
        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, ["版本號和版本紀錄對不上：", .. problems.Select(problem => $"- {problem}")]));

        var deskKit = CheckDeskKit(repo, props);
        var entry = Changelog.Parse(text)[0];
        return (entry.Version, entry, deskKit);
    }

    // 編譯時用的是旁邊 deskkit 現在的程式碼，版本不對的話，發布出去的主程式和 README 寫的 DeskKit 版本不一樣
    private static string CheckDeskKit(string repo, string props)
    {
        var wanted = Property(props, "DeskKitVersion");
        var deskKitProps = Path.GetFullPath(Path.Combine(repo, "..", "deskkit", "src", "Directory.Build.props"));
        if (!File.Exists(deskKitProps))
            throw new InvalidOperationException($"找不到旁邊的 deskkit：{deskKitProps}。把 deskkit 放在 desk-notifier 旁邊，checkout v{wanted}。");

        var found = Property(deskKitProps, "Version");
        if (found != wanted)
            throw new InvalidOperationException($"旁邊的 deskkit 是 {found}，Directory.Build.props 的 DeskKitVersion 是 {wanted}。deskkit 要 checkout v{wanted}，或改 DeskKitVersion。");
        return found;
    }

    private static string Property(string props, string name)
    {
        try
        {
            return XDocument.Load(props).Descendants(name).FirstOrDefault()?.Value.Trim()
                ?? throw new InvalidOperationException($"{props} 裡沒有 <{name}>。");
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException($"{props} 讀不懂：{ex.Message}", ex);
        }
    }

    // 設計第 18.3 節第 1 步。Actions 照標籤訊息裡的 deskkit commit 編譯，所以 deskkit 目前的 commit 也要已經推上去
    private (string Head, string DeskKitCommit) CheckGit(string repo, string deskKit, string tag)
    {
        var branch = Git(repo, "rev-parse", "--abbrev-ref", "HEAD");
        if (branch != "main") throw new InvalidOperationException($"desk-notifier 目前在 {branch}，要在 main 上發布。");
        if (Git(repo, "status", "--porcelain").Length > 0) throw new InvalidOperationException("desk-notifier 有沒 commit 的改動，先 commit 或收起來。");
        Git(repo, "fetch", "origin", "main");
        var head = Git(repo, "rev-parse", "HEAD");
        if (head != Git(repo, "rev-parse", "origin/main"))
            throw new InvalidOperationException("desk-notifier 的 main 和 origin/main 不一樣，先推上去或拉下來。");
        if (Git(repo, "tag", "-l", tag).Length > 0) throw new InvalidOperationException($"本機已經有標籤 {tag}，這一版發布過了嗎？要發新的一版先加版本號。");
        if (Git(repo, "ls-remote", "--tags", "origin", $"refs/tags/{tag}").Length > 0)
            throw new InvalidOperationException($"遠端已經有標籤 {tag}，這一版發布過了嗎？要發新的一版先加版本號。");

        if (!Directory.Exists(deskKit)) throw new InvalidOperationException($"找不到旁邊的 deskkit：{deskKit}");
        if (Git(deskKit, "status", "--porcelain").Length > 0) throw new InvalidOperationException("deskkit 有沒 commit 的改動，先 commit 或收起來。");
        Git(deskKit, "fetch", "origin", "main");
        var (exitCode, printed) = shell.Run("git", ["merge-base", "--is-ancestor", "HEAD", "origin/main"], deskKit);
        if (exitCode != 0) throw new InvalidOperationException($"deskkit 目前的 commit 還不在 origin/main 上，先推上去。{printed.Trim()}");
        return (head, Git(deskKit, "rev-parse", "HEAD"));
    }

    private string Git(string folder, params string[] arguments)
    {
        var (exitCode, printed) = shell.Run("git", arguments, folder);
        if (exitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} 失敗（{folder}）：{printed.Trim()}");
        return printed.Trim();
    }

    private void Run(string folder, string failure, string file, params string[] arguments)
    {
        var (exitCode, printed) = shell.Run(file, arguments, folder);
        if (exitCode != 0) throw new InvalidOperationException($"{failure}：{Environment.NewLine}{printed.Trim()}");
    }

    // 第一次發布：確認真的還沒有任何主程式索引，不然 serial 從 1 開始，主程式會當成舊的而不用
    private async Task<HostIndex?> NothingPublishedAsync(Uri source)
    {
        try
        {
            await downloader.GetBytesAsync(HostReleases.IndexAddress(source, HostSystem.Windows), HostIndex.MaxBytes, IndexTimeout);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"確認不了是不是第一次發布：{UpdateErrors.Reason(ex)}", ex);
        }

        throw new InvalidOperationException("已經有發布過的主程式索引，不是第一次發布，拿掉 --first 再跑一次。");
    }

    private async Task<HostIndex> PublishedAsync(Uri source, HostSystem system, string whenMissing) =>
        (await FindPublishedAsync(source, system))?.Index ?? throw new InvalidOperationException($"找不到目前發布的主程式索引。{whenMissing}");

    // 和主程式一樣：先從主程式索引拿 tag，再抓那一個 Release 的簽章，用內建的公鑰清單驗。最新的 Release 沒有主程式索引的話是 null
    private async Task<Published?> FindPublishedAsync(Uri source, HostSystem system)
    {
        byte[] json;
        try
        {
            json = await downloader.GetBytesAsync(HostReleases.IndexAddress(source, system), HostIndex.MaxBytes, IndexTimeout);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"抓不到目前發布的主程式索引：{UpdateErrors.Reason(ex)}", ex);
        }

        try
        {
            var signature = await downloader.GetBytesAsync(
                HostReleases.SignatureAddress(source, HostReleases.TagOf(json), system), HostIndex.MaxSignatureBytes, IndexTimeout);
            return new Published(HostIndex.Read(json, signature, source, system, trustedKeys), json, signature);
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"抓不到目前發布的主程式索引的簽章：{UpdateErrors.Reason(ex)}", ex);
        }
        catch (HostIndexException ex)
        {
            throw new InvalidOperationException($"目前發布的主程式索引驗不過：{ex.Message}", ex);
        }
    }

    // --forbidden 的檔案和金鑰一樣，放在 repo 裡就可能被 commit 出去
    private List<(string Word, string What)> ForbiddenWords(string path)
    {
        if (ReleaseKey.IsInsideRepository(path))
            throw new InvalidOperationException($"--forbidden 的檔案在 git repo 裡面，不小心 commit 就外流了。請放到 repo 外面：{path}");

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException($"找不到 --forbidden 的檔案：{path}", ex);
        }

        var words = PublicFiles.ThisComputerWords(thisComputer).ToList();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length > 0 && !line.StartsWith('#')) words.Add((line, $"「--forbidden 第 {i + 1} 行」的字"));
        }

        return words;
    }

    // 設計第 16 節：Velopack 只正式支援套件和 vpk 同一版
    private static void CheckTools(string repo)
    {
        var manifest = Path.Combine(repo, ".config", "dotnet-tools.json");
        var packages = Path.Combine(repo, "Directory.Packages.props");
        string? vpk;
        string? velopack;
        try
        {
            vpk = JsonNode.Parse(File.ReadAllText(manifest))?["tools"]?["vpk"]?["version"]?.GetValue<string>();
            velopack = XDocument.Load(packages).Descendants("PackageVersion")
                .FirstOrDefault(package => (string?)package.Attribute("Include") == "Velopack")?.Attribute("Version")?.Value;
        }
        catch (Exception ex) when (ex is JsonException or XmlException or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new InvalidOperationException($"讀不懂 .config/dotnet-tools.json 或 Directory.Packages.props：{ex.Message}", ex);
        }

        if (vpk is null) throw new InvalidOperationException(".config/dotnet-tools.json 裡沒有 vpk。");
        if (velopack is null) throw new InvalidOperationException("Directory.Packages.props 裡沒有 Velopack。");
        if (vpk != velopack)
            throw new InvalidOperationException($".config/dotnet-tools.json 的 vpk 是 {vpk}，Directory.Packages.props 的 Velopack 是 {velopack}，要改成同一版。");
    }

    // E9：vpk 只要輸出資料夾裡有上一版的 full 套件就算得出 delta。先下載到別的資料夾，下載用的暫存檔才不會混進 vpk 的輸出
    private async Task PutPreviousAsync(Uri source, HostIndex previous, string download, string packed)
    {
        Directory.CreateDirectory(download);
        var path = await DownloadAsync(source, previous.Tag, previous.Full.File, previous.Full.Size, previous.Full.Sha256, download);
        File.Copy(path, Path.Combine(packed, previous.Full.File));
    }

    private async Task<string> DownloadAsync(Uri source, string tag, string file, long size, string sha256, string folder)
    {
        var path = Path.Combine(folder, file);
        try
        {
            await downloader.DownloadFileAsync(HostReleases.FileAddress(source, tag, file), path, size, Convert.FromHexString(sha256), FileTimeout);
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"{tag} 的 {file} 下載不了或內容不對：{UpdateErrors.Reason(ex)}", ex);
        }

        return path;
    }

    private static Packed Collect(string folder, Version version, HostIndex? previous)
    {
        var full = Required(folder, $"{PackId}-{version}-full.nupkg");
        CheckFull(full);
        var setup = Required(folder, SetupFile);
        var portable = Required(folder, PortableFile);
        var delta = Path.Combine(folder, $"{PackId}-{version}-delta.nupkg");
        return new Packed(full, previous is not null && File.Exists(delta) ? delta : null, setup, portable);
    }

    private static void CheckFull(string full)
    {
        var size = new FileInfo(full).Length;
        if (size > MaxFullBytes)
            throw new InvalidOperationException($"full 套件有 {size / 1024.0 / 1024:0.0} MB，超過 60 MB。確認是不是多打包了東西。");

        try
        {
            using var zip = ZipFile.OpenRead(full);
            var pdb = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
            if (pdb is not null) throw new InvalidOperationException($"full 套件裡有除錯檔 {pdb.FullName}，不能發布。");
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException($"full 套件打不開：{ex.Message}", ex);
        }
    }

    private static string Required(string folder, string file, string tool = "vpk pack")
    {
        var path = Path.Combine(folder, file);
        return File.Exists(path) ? path : throw new InvalidOperationException($"{tool} 沒有產生 {file}，沒有發布。");
    }

    private byte[] IndexJson(Uri source, long serial, string tag, Version version, ChangelogEntry entry, HostSystem system, Packed files, Version? from)
    {
        var packages = new JsonArray(Listed(files.Full, ("kind", "full")));
        if (files.Delta is not null) packages.Add(Listed(files.Delta, ("kind", "delta"), ("from", from!.ToString())));

        // 不寫 sha1：E2 確認 Velopack 有 SHA256 就不用它
        var index = new JsonObject
        {
            ["format"] = 1,
            ["source"] = source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["published"] = time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["version"] = version.ToString(),
            ["notes"] = new JsonArray([.. entry.Items.Select(item => JsonValue.Create(item))]),
            ["packages"] = packages,
            ["setup"] = Listed(files.Setup),
            ["portable"] = Listed(files.Portable),
        };

        // Windows 的不寫，內容和以前一樣
        if (system == HostSystem.MacOS) index["system"] = "macos";
        return Encoding.UTF8.GetBytes(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonObject Listed(string path, params (string Name, string Value)[] first)
    {
        var listed = new JsonObject();
        foreach (var (name, value) in first) listed[name] = value;
        listed["file"] = Path.GetFileName(path);
        listed["size"] = new FileInfo(path).Length;
        listed["sha256"] = Sha256(path);
        return listed;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    // 寫出去之前，用主程式同一段驗章程式和內建的公鑰清單再驗一次，主程式收得到才寫
    private void Verify(byte[] json, byte[] signature, Uri source, HostSystem system, Packed files)
    {
        HostIndex index;
        try
        {
            index = HostIndex.Read(json, signature, source, system, trustedKeys);
        }
        catch (HostIndexException ex)
        {
            throw new InvalidOperationException($"簽好的主程式索引主程式不會接受：{ex.Message}", ex);
        }

        var listed = new List<(string File, long Size, string Sha256)> { (index.Full.File, index.Full.Size, index.Full.Sha256) };
        if (index.Delta is { } delta) listed.Add((delta.File, delta.Size, delta.Sha256));
        if (index.Setup is { } setup) listed.Add((setup.File, setup.Size, setup.Sha256));
        if (index.Portable is { } portable) listed.Add((portable.File, portable.Size, portable.Sha256));
        foreach (var path in files.All)
        {
            var (_, size, sha256) = listed.Single(l => l.File == Path.GetFileName(path));
            if (size != new FileInfo(path).Length || sha256 != Sha256(path))
                throw new InvalidOperationException($"{Path.GetFileName(path)} 和主程式索引寫的大小或 SHA-256 對不上。");
        }
    }

    private static string Bullets(IEnumerable<string> lines) => string.Concat(lines.Select(line => $"- {line}\n"));

    // oldMac：這次沒有發布 macOS 版的話，最近一次有的是哪個標籤
    private static string ReleaseNotes(Version version, ChangelogEntry entry, Packed files, Packed? mac, string? oldMac, Uri source)
    {
        var text = new StringBuilder($"# Desk Notifier {version}\n\n{Bullets(entry.Items)}");
        if (entry.Notices.Count > 0) text.Append($"\n## 要注意\n\n{Bullets(entry.Notices)}");
        text.Append("\n## 下載\n\n")
            .Append("| 檔案 | 用途 | SHA-256 |\n|---|---|---|\n")
            .Append($"| `{SetupFile}` | 安裝版，點兩下安裝 | `{Sha256(files.Setup)}` |\n")
            .Append($"| `{PortableFile}` | portable 版，解壓縮就能用 | `{Sha256(files.Portable)}` |\n");
        if (mac is not null)
        {
            text.Append($"| `{MacPackages.Setup}` | macOS 試用版，點兩下安裝 | `{Sha256(mac.Setup)}` |\n")
                .Append($"| `{MacPackages.Portable}` | macOS 試用版，解壓縮就能用 | `{Sha256(mac.Portable)}` |\n");
        }

        text.Append($"\n第一次打開時，Windows 可能擋下來，顯示「Windows 已保護您的電腦」（SmartScreen）。照 [README「Windows 擋下來的時候」]({Repository(source)}/blob/main/README.md) 的步驟打開。\n");
        if (mac is not null)
        {
            text.Append($"\nmacOS 版還沒有在真的 Mac 上測過，所以先當試用版。要 macOS 14 以上、Apple 晶片的 Mac。第一次打開時 macOS 會擋下來，照 [README「macOS 擋下來的時候」]({Repository(source)}/blob/main/README.md) 的步驟打開。\n");
        }
        else if (oldMac is not null)
        {
            text.Append($"\nmacOS 試用版這次沒有更新，到 [{oldMac}]({Repository(source)}/releases/tag/{oldMac}) 下載。\n");
        }

        return text.ToString();
    }

    private static void RefuseExisting(string folder)
    {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new InvalidOperationException($"{folder} 已經存在，沒有蓋掉。要重新產生的話先自己刪掉。");
    }

    private static void Write(string folder, IReadOnlyList<Signed> signed, IReadOnlyList<(string Name, byte[] Content)> carried, string notes)
    {
        var root = Directory.CreateDirectory(Path.GetDirectoryName(folder)!).FullName;
        RefuseExisting(folder);

        // 先寫在旁邊再改名，寫到一半失敗不會留下少了檔案的資料夾
        var temp = Directory.CreateDirectory(Path.Combine(root, $"{Path.GetFileName(folder)}.{Guid.NewGuid():N}.tmp")).FullName;
        try
        {
            foreach (var (target, json, signature, files) in signed)
            {
                File.WriteAllBytes(Path.Combine(temp, HostReleases.IndexFileName(target)), json);
                File.WriteAllBytes(Path.Combine(temp, HostReleases.SignatureFileName(target)), signature);
                foreach (var path in files.All) File.Copy(path, Path.Combine(temp, Path.GetFileName(path)));
            }

            foreach (var (name, content) in carried) File.WriteAllBytes(Path.Combine(temp, name), content);
            File.WriteAllText(Path.Combine(temp, ReleaseNotesFileName), notes, Utf8);
            FolderMove.Move(temp, folder);
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }
    }

    // Releases 的網址是 https://github.com/{owner}/{repo}/releases
    private static string Repository(Uri source) => $"https://github.com/{OwnerAndName(source)}";

    private static string OwnerAndName(Uri source) => string.Join('/', source.AbsolutePath.Trim('/').Split('/').Take(2));

    private void PrintNext(Uri source, string tag, string deskKitCommit, string folder, IReadOnlyList<string> upload, bool mac)
    {
        var repo = OwnerAndName(source);

        // 每個檔案都列出來，不用 *：PowerShell 不會幫外部程式展開萬用字元
        output.WriteLine($"{tag} 準備好了：{folder}");
        output.WriteLine("接下來在 desk-notifier 的資料夾照順序跑，發布指令不會幫你跑：");
        output.WriteLine($"git tag -a {tag} -m \"deskkit {deskKitCommit}\"");
        output.WriteLine($"git push origin {tag}");
        output.WriteLine(
            $"gh release create {tag} --repo {repo} --verify-tag --draft --title \"{tag}\" --notes-file {Quote(Path.Combine(folder, ReleaseNotesFileName))} "
            + string.Join(' ', upload.Select(file => Quote(Path.Combine(folder, file)))));
        output.WriteLine($"gh run watch --repo {repo}");
        output.WriteLine("Actions 在 Windows 和 macOS 都過了，再改成正式：");
        output.WriteLine($"gh release edit {tag} --repo {repo} --draft=false --latest");
        output.WriteLine(CheckCommand(source, tag, mac));
    }

    private static string CheckCommand(Uri source, string tag, bool mac)
    {
        var testSource = source == DeskNotifierReleases.Host ? "" : $" --host-releases {source.AbsoluteUri}";
        return $"dotnet run --project src/DeskNotifier.Release -- check-published --host --expect {tag}{(mac ? " --macos" : "")}{testSource}";
    }

    private static string Quote(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

    /// <summary>已經發布、驗過簽章的主程式索引，和下載到的原始內容。</summary>
    private sealed record Published(HostIndex Index, byte[] Json, byte[] Signature);

    /// <summary>一個系統簽好的主程式索引，和索引裡的檔案。</summary>
    private sealed record Signed(HostSystem Target, byte[] Json, byte[] Signature, Packed Files)
    {
        /// <summary>要上傳的檔名，索引和簽章在前面。</summary>
        public IEnumerable<string> FileNames =>
            [HostReleases.IndexFileName(Target), HostReleases.SignatureFileName(Target), .. Files.All.Select(path => Path.GetFileName(path))];
    }

    private sealed record Packed(string Full, string? Delta, string Setup, string Portable)
    {
        // 順序照設計第 18.3 節第 14 步的上傳指令
        public IEnumerable<string> All => Delta is null ? [Setup, Portable, Full] : [Setup, Portable, Full, Delta];
    }
}
