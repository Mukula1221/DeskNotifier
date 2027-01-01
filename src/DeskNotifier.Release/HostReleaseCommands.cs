using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using DeskKit.Core.Updates;
using DeskKit.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary><c>host-release</c> 的參數。</summary>
/// <param name="Repo">desk-notifier 的資料夾，旁邊要有 deskkit。</param>
/// <param name="KeyPath">私鑰檔。</param>
/// <param name="ForbiddenPath">不能出現在打包結果的字，一行一個，<c>#</c> 開頭是註解。要放在任何 git repo 外面。</param>
/// <param name="Output">放 <c>v{版本}</c> 資料夾的地方。</param>
/// <param name="Source">Releases 的網址，主程式索引的 <c>source</c>。</param>
/// <param name="First">第一次發布，還沒有任何 Release。</param>
/// <param name="Publish">做完接著建立標籤、上傳、等 Release check。沒有的話只打包，印出接下來要執行的指令。</param>
/// <param name="Mac">一起發布 GitHub 打包好的 macOS 版。</param>
internal sealed record HostReleaseOptions(
    string Repo, string KeyPath, string ForbiddenPath, string Output, Uri Source, bool First, bool Publish = false, bool Mac = false)
{
    /// <summary>檢查通過後設為正式版。沒有的話留著草稿。</summary>
    public bool GoLive { get; init; }

    /// <summary>失敗的步驟自動重試一次。</summary>
    public bool AutoRetry { get; init; }

    /// <summary>主程式發布完，release.ps1 接著發布插件。只記在進度紀錄裡。</summary>
    public bool WithPlugins { get; init; }

    /// <summary>從哪裡開始。接著做的時候，上面的回答用上次的。</summary>
    public ReleaseStart Start { get; init; }

    /// <summary>紀錄檔，發布未完成時告訴維護者去哪裡看。</summary>
    public string? Log { get; init; }
}

/// <summary>
/// 維護者發布主程式的指令（設計第 17、18 節）：<c>check</c> 檢查版本號和版本紀錄，<c>host-release</c> 編譯、測試、打包、簽章，
/// <c>check-published --host</c> 確認發布成功，<c>check-runtime</c> 看發布出去的 .NET 有沒有少安全更新。
/// 任何一步有問題就丟 <see cref="InvalidOperationException"/>，訊息可以直接給維護者看。
/// </summary>
/// <param name="downloader">抓目前發布的主程式索引和套件，還有微軟的 .NET 版本資料。</param>
/// <param name="output">印給維護者看的訊息。發布時是紀錄檔，畫面上只有 <paramref name="board"/>。</param>
/// <param name="board">發布時的畫面。</param>
/// <param name="trustedKeys">主程式內建的公鑰清單，平常是 <see cref="SigningKeys.Trusted"/>。</param>
/// <param name="shell">執行 git、dotnet 和 vpk。</param>
/// <param name="publisher">加 <c>--publish</c> 時上傳到 GitHub。</param>
/// <param name="thisComputer">這台電腦的帳號名稱、電腦名稱和家目錄，不能出現在打包結果。</param>
/// <param name="time">主程式索引的 <c>published</c>。</param>
internal sealed partial class HostReleaseCommands(
    Downloader downloader,
    TextWriter output,
    StepBoard board,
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
    private const string RuntimeConfigFile = "DeskNotifier.runtimeconfig.json";
    private const string PluginHostRuntimeConfigFile = "DeskNotifier.PluginHost.runtimeconfig.json";

    // 設計第 16 節：full 套件現在約 50 MB，超過 60 MB 多半是多打包了東西
    private const long MaxFullBytes = 60L * 1024 * 1024;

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
        output.WriteLine($"{Changelog.FileName} 和版本號 {version} 一致，deskkit {deskKit}。");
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
            var index = await PublishedAsync(source, system, "確認 Release 不是草稿。");
            if (index.Tag != expectTag)
                throw new ReleaseProblem($"目前發布的是 {index.Tag}，不是 {expectTag}", "確認 Release 不是草稿，而且標為最新版。");

            var listed = FilesOf(index);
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

        output.WriteLine($"{expectTag} 已發布：{count} 個檔案可以下載，SHA-256 正確。");
    }

    /// <summary>
    /// <c>check-runtime</c>：看目前發布的 Windows 版和 macOS 版帶著哪一版 .NET，之後微軟有沒有出安全更新。有的話丟 <see cref="InvalidOperationException"/>，要再發布一版。
    /// </summary>
    public async Task CheckRuntimeAsync(Uri source)
    {
        var releases = await DotNetReleases.GetAsync(downloader);
        var windows = await PublishedAsync(source, HostSystem.Windows, "確認 Release 不是草稿。");
        // 只發布 Windows 版的時候，macOS 版留在更早的那一份，帶的 .NET 可能比較舊
        var mac = (await FindPublishedAsync(source, HostSystem.MacOS))?.Index;

        var problems = await MissingUpdatesAsync("Windows 版", windows);
        var macProblems = mac is null ? [] : await MissingUpdatesAsync("macOS 版", mac);
        if (problems.Count + macProblems.Count == 0) return;

        throw new InvalidOperationException(string.Join(Environment.NewLine,
        [
            .. problems,
            .. macProblems,
            "依照 CONTRIBUTING.md 的「發布新版」發布下一版，打包時會使用最新的 .NET。" + (macProblems.Count > 0 ? "需要包含 macOS 版。" : ""),
        ]));

        async Task<IReadOnlyList<string>> MissingUpdatesAsync(string name, HostIndex index)
        {
            var included = await IncludedRuntimeAsync(source, index);
            var missing = releases.SecurityUpdatesAfter(included);
            if (missing.Count > 0) return [$"目前發布的 {name} {index.Tag} 包含 .NET {included}，缺少 {string.Join('、', missing)} 的安全更新。"];

            output.WriteLine($"目前發布的 {name} {index.Tag} 包含 .NET {included}，沒有缺少安全更新。");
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
    private async Task MacAsync(
        Uri source, string repo, string commit, Version version, Version runtime, List<(string Word, string What)> words, string work)
    {
        var folder = Path.Combine(work, "macos");
        await publisher.DownloadMacAsync(new MacDownload(
            GitHubReleases.OwnerAndName(source), repo, commit, folder, [MacPackages.Full(version), MacPackages.Setup, MacPackages.Portable]));
        var packed = MacPacked(folder, version);
        CheckFull(packed.Full);

        // zip 裡壓縮過的內容找不到字，要先解開
        var opened = Path.Combine(work, "macos-full");
        ZipFile.ExtractToDirectory(packed.Full, opened);
        PublicFiles.Scan(opened, words);
        foreach (var file in new[] { RuntimeConfigFile, PluginHostRuntimeConfigFile })
        {
            var path = Directory.EnumerateFiles(opened, file, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new ReleaseProblem($"macOS 版缺少 {file}，無法確認包含哪一版 .NET", "重新打包 macOS 版。");
            using var content = File.OpenRead(path);
            var included = DotNetReleases.Included(content, file);
            if (included != runtime)
            {
                throw new ReleaseProblem(
                    $"macOS 版包含 .NET {included}，不是最新的 {runtime}",
                    $"到 https://github.com/{GitHubReleases.OwnerAndName(source)}/actions/workflows/{MacPackages.Workflow} 按「Run workflow」，完成後再重試。");
            }
        }
    }

    private static Packed MacPacked(string folder, Version version)
    {
        const string tool = "macOS 版的打包";
        return new Packed(Required(folder, MacPackages.Full(version), tool), null, Required(folder, MacPackages.Setup, tool), Required(folder, MacPackages.Portable, tool));
    }

    private static Version IncludedRuntime(string package)
    {
        try
        {
            using var zip = ZipFile.OpenRead(package);
            // 兩個系統的套件把程式放在不同的資料夾，所以只看檔名
            var entry = zip.Entries.FirstOrDefault(entry => entry.Name == RuntimeConfigFile)
                ?? throw new ReleaseProblem($"{Path.GetFileName(package)} 缺少 {RuntimeConfigFile}，無法確認包含哪一版 .NET");
            using var content = entry.Open();
            return DotNetReleases.Included(content, RuntimeConfigFile);
        }
        catch (InvalidDataException ex)
        {
            throw new ReleaseProblem($"{Path.GetFileName(package)} 無法開啟：{ex.Message}", inner: ex);
        }
    }

    // 主程式和插件執行程式各有一個 runtimeconfig.json，兩個都要對
    private static void CheckIncludedRuntime(string publish, Version runtime)
    {
        foreach (var file in new[] { RuntimeConfigFile, PluginHostRuntimeConfigFile })
        {
            using var content = File.OpenRead(Required(publish, file, "dotnet publish "));
            var included = DotNetReleases.Included(content, file);
            if (included != runtime) throw new ReleaseProblem($"{file} 的 .NET 是 {included}，不是 {runtime}");
        }
    }

    private static (Version Version, ChangelogEntry Entry, string DeskKit) Checked(string repo, string? tag)
    {
        var props = Path.Combine(repo, "Directory.Build.props");
        var changelog = Path.Combine(repo, Changelog.FileName);
        if (!File.Exists(props) || !File.Exists(changelog))
            throw new ReleaseProblem($"找不到 Directory.Build.props 或 {Changelog.FileName}：{repo}", "在 desk-notifier 的資料夾執行。");

        var text = File.ReadAllText(changelog);
        var problems = Changelog.Problems(text, Property(props, "Version"), tag);
        if (problems.Count > 0)
            throw new ReleaseProblem($"版本號和 {Changelog.FileName} 不一致", string.Join(Environment.NewLine, problems));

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
            throw new ReleaseProblem($"找不到 deskkit：{deskKitProps}", $"把 deskkit 放在 desk-notifier 旁邊，checkout v{wanted}。");

        var found = Property(deskKitProps, "Version");
        if (found != wanted)
            throw new ReleaseProblem($"deskkit 是 {found}，Directory.Build.props 的 DeskKitVersion 是 {wanted}", $"在 deskkit checkout v{wanted}，或修改 DeskKitVersion。");
        return found;
    }

    private static string Property(string props, string name)
    {
        try
        {
            return XDocument.Load(props).Descendants(name).FirstOrDefault()?.Value.Trim()
                ?? throw new ReleaseProblem($"{props} 缺少 <{name}>");
        }
        catch (XmlException ex)
        {
            throw new ReleaseProblem($"{props} 無法讀取：{ex.Message}", inner: ex);
        }
    }

    private void Run(string folder, string failure, string file, params string[] arguments)
    {
        var (exitCode, printed) = shell.Run(file, arguments, folder);
        if (exitCode != 0) throw new ReleaseProblem(failure, details: printed.Trim());
    }

    private async Task<HostIndex> PublishedAsync(Uri source, HostSystem system, string whenMissing) =>
        (await FindPublishedAsync(source, system))?.Index ?? throw new ReleaseProblem("找不到目前發布的主程式索引", whenMissing);

    // 和主程式一樣：先從主程式索引拿 tag，再抓那一個 Release 的簽章，用內建的公鑰清單驗。最新的 Release 沒有主程式索引的話是 null
    private async Task<Published?> FindPublishedAsync(Uri source, HostSystem system)
    {
        byte[] json;
        try
        {
            json = await downloader.GetBytesAsync(HostReleases.IndexAddress(source, system), HostIndex.MaxBytes, IndexFile.DownloadTimeout);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
        catch (DownloadException ex)
        {
            throw new ReleaseProblem($"目前發布的主程式索引下載失敗：{UpdateErrors.Reason(ex)}", inner: ex);
        }

        try
        {
            var signature = await downloader.GetBytesAsync(
                HostReleases.SignatureAddress(source, HostReleases.TagOf(json), system), HostIndex.MaxSignatureBytes, IndexFile.DownloadTimeout);
            return new Published(HostIndex.Read(json, signature, source, system, trustedKeys), json, signature);
        }
        catch (DownloadException ex)
        {
            throw new ReleaseProblem($"目前發布的主程式索引簽章下載失敗：{UpdateErrors.Reason(ex)}", inner: ex);
        }
        catch (HostIndexException ex)
        {
            throw new ReleaseProblem($"目前發布的主程式索引驗證失敗：{ex.Message}", inner: ex);
        }
    }

    // --forbidden 的檔案和金鑰一樣，放在 repo 裡就可能被 commit 出去
    private List<(string Word, string What)> ForbiddenWords(string path)
    {
        if (ReleaseKey.IsInsideRepository(path))
            throw new ReleaseProblem($"禁用字清單在 git repo 裡：{path}", "移到 repo 外面，避免 commit 後外流。");

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ReleaseProblem($"找不到禁用字清單：{path}", inner: ex);
        }

        var words = PublicFiles.ThisComputerWords(thisComputer).ToList();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length > 0 && !line.StartsWith('#')) words.Add((line, $"禁用字清單第 {i + 1} 行的字"));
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
            throw new ReleaseProblem($".config/dotnet-tools.json 或 Directory.Packages.props 無法讀取：{ex.Message}", inner: ex);
        }

        if (vpk is null) throw new ReleaseProblem(".config/dotnet-tools.json 缺少 vpk");
        if (velopack is null) throw new ReleaseProblem("Directory.Packages.props 缺少 Velopack");
        if (vpk != velopack)
            throw new ReleaseProblem($".config/dotnet-tools.json 的 vpk 是 {vpk}，Directory.Packages.props 的 Velopack 是 {velopack}", "改成同一版。");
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
            throw new ReleaseProblem($"{tag} 的 {file} 下載失敗：{UpdateErrors.Reason(ex)}", inner: ex);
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
            throw new ReleaseProblem($"full 套件有 {size / 1024.0 / 1024:0.0} MB，超過 60 MB", "確認是否打包了多餘的檔案。");

        try
        {
            using var zip = ZipFile.OpenRead(full);
            var pdb = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
            if (pdb is not null) throw new ReleaseProblem($"full 套件包含除錯檔 {pdb.FullName}", "調整專案設定，不要輸出除錯檔。");
        }
        catch (InvalidDataException ex)
        {
            throw new ReleaseProblem($"full 套件無法開啟：{ex.Message}", inner: ex);
        }
    }

    private static string Required(string folder, string file, string tool = "vpk pack ")
    {
        var path = Path.Combine(folder, file);
        return File.Exists(path) ? path : throw new ReleaseProblem($"{tool}沒有產生 {file}");
    }

    private byte[] IndexJson(Uri source, long serial, string tag, Version version, ChangelogEntry entry, HostSystem system, Packed files, Version? from)
    {
        var packages = new JsonArray(Listed(files.Full, ("kind", "full")));
        if (files.Delta is not null) packages.Add(Listed(files.Delta, ("kind", "delta"), ("from", from!.ToString())));

        // 不寫 sha1：E2 確認 Velopack 有 SHA256 就不用它
        var index = IndexFile.Start(source, serial, tag, time.GetUtcNow());
        index["version"] = version.ToString();
        index["notes"] = new JsonArray([.. entry.Items.Select(item => JsonValue.Create(item))]);
        index["packages"] = packages;
        index["setup"] = Listed(files.Setup);
        index["portable"] = Listed(files.Portable);

        // Windows 的不寫，內容和以前一樣
        if (system == HostSystem.MacOS) index["system"] = "macos";
        return IndexFile.ToBytes(index);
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
            throw new ReleaseProblem($"簽章後的主程式索引驗證失敗：{ex.Message}", inner: ex);
        }

        var listed = FilesOf(index);
        foreach (var path in files.All)
        {
            var (_, size, sha256) = listed.Single(l => l.File == Path.GetFileName(path));
            if (size != new FileInfo(path).Length || sha256 != Sha256(path))
                throw new ReleaseProblem($"{Path.GetFileName(path)} 的大小或 SHA-256 和主程式索引不同");
        }
    }

    // 主程式索引列的每一個檔案
    private static List<(string File, long Size, string Sha256)> FilesOf(HostIndex index)
    {
        var files = new List<(string File, long Size, string Sha256)> { (index.Full.File, index.Full.Size, index.Full.Sha256) };
        if (index.Delta is { } delta) files.Add((delta.File, delta.Size, delta.Sha256));
        if (index.Setup is { } setup) files.Add((setup.File, setup.Size, setup.Sha256));
        if (index.Portable is { } portable) files.Add((portable.File, portable.Size, portable.Sha256));
        return files;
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

    private static void Write(string folder, IReadOnlyList<Signed> signed, IReadOnlyList<(string Name, byte[] Content)> carried, string notes) =>
        ReleaseFolder.Write(folder, notes, temp =>
        {
            foreach (var (target, json, signature, files) in signed)
            {
                File.WriteAllBytes(Path.Combine(temp, HostReleases.IndexFileName(target)), json);
                File.WriteAllBytes(Path.Combine(temp, HostReleases.SignatureFileName(target)), signature);
                foreach (var path in files.All) File.Copy(path, Path.Combine(temp, Path.GetFileName(path)));
            }

            foreach (var (name, content) in carried) File.WriteAllBytes(Path.Combine(temp, name), content);
        });

    private static string Repository(Uri source) => $"https://github.com/{GitHubReleases.OwnerAndName(source)}";

    private void PrintNext(Uri source, string tag, string deskKitCommit, string folder, IReadOnlyList<string> upload, bool mac)
    {
        var repo = GitHubReleases.OwnerAndName(source);
        board.WriteLine();
        board.WriteLine($"{tag} 已打包：{folder}");
        board.WriteLine("在 desk-notifier 的資料夾依序執行：");
        board.WriteLine($"git tag -a {tag} -m \"deskkit {deskKitCommit}\"");
        board.WriteLine($"git push origin {tag}");
        board.WriteLine($"gh release create {tag} --repo {repo} --verify-tag --draft --title \"{tag}\" {GitHubReleases.UploadArguments(folder, upload)}");
        board.WriteLine($"gh run watch --repo {repo}");
        board.WriteLine("Release check 在 Windows 和 macOS 都通過後，設為正式版：");
        board.WriteLine(GitHubReleases.GoLiveCommand(repo, tag));
        board.WriteLine(CheckCommand(source, tag, mac));
    }

    private static string CheckCommand(Uri source, string tag, bool mac)
    {
        var testSource = source == DeskNotifierReleases.Host ? "" : $" --host-releases {source.AbsoluteUri}";
        return $"dotnet run --project src/DeskNotifier.Release -- check-published --host --expect {tag}{(mac ? " --macos" : "")}{testSource}";
    }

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
