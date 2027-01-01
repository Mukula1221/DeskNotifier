using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeskKit.Core.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary><c>release</c> 的參數。</summary>
/// <param name="PluginsRepo">插件 repo 的資料夾，打包底下 <c>src/*/*.csproj</c> 的每個插件。</param>
/// <param name="KeyPath">私鑰檔。</param>
/// <param name="Output">放每次發布的資料夾的地方，資料夾名稱是那次的標籤。</param>
/// <param name="Source">Releases 的網址，插件索引的 <c>source</c>。</param>
/// <param name="First">第一次發布，還沒有任何 Release。</param>
/// <param name="Drop">目前發布的插件裡，這次要拿掉的識別碼。</param>
/// <param name="Publish">做完接著上傳成 Release 草稿。沒有的話只打包，印出上傳的指令。</param>
internal sealed record ReleaseOptions(string PluginsRepo, string KeyPath, string Output, Uri Source, bool First, IReadOnlyList<string> Drop, bool Publish = false)
{
    /// <summary>設為正式版。沒有的話留著草稿。</summary>
    public bool GoLive { get; init; }

    /// <summary>失敗的步驟自動重試一次。</summary>
    public bool AutoRetry { get; init; }

    /// <summary>從哪裡開始。接著做的時候，上面的回答用上次的。</summary>
    public ReleaseStart Start { get; init; }

    /// <summary>紀錄檔，發布未完成時告訴維護者去哪裡看。</summary>
    public string? Log { get; init; }
}

/// <summary>打包好的插件檔，和插件索引要用、說明檔沒有的介紹。</summary>
/// <param name="Path">插件檔的完整路徑。</param>
/// <param name="Description">插件的說明，整理過。</param>
/// <param name="Icon">插件的圖示，沒有的話是 null。</param>
/// <param name="AccentColor">插件的代表色，沒有的話是 null。</param>
internal sealed record PackedPlugin(string Path, string Description, string? Icon, string? AccentColor);

/// <summary>
/// 維護者發布插件的指令：<c>keygen</c> 產生金鑰，<c>release</c> 打包、簽章、產生插件索引，<c>check-published</c> 確認上傳成功。
/// 任何一步有問題就丟 <see cref="InvalidOperationException"/>，訊息可以直接給維護者看。
/// </summary>
/// <param name="downloader">抓目前發布的插件索引和插件檔。</param>
/// <param name="output">印給維護者看的訊息。發布時是紀錄檔，畫面上只有 <paramref name="board"/>。</param>
/// <param name="board">發布時的畫面。</param>
/// <param name="trustedKeys">主程式內建的公鑰清單，平常是 <see cref="SigningKeys.Trusted"/>。</param>
/// <param name="pack">打包一個插件專案：<c>.csproj</c> 的路徑和放插件檔的資料夾。</param>
/// <param name="time">插件索引的 <c>published</c>。</param>
/// <param name="publisher">加 <c>--publish</c> 時上傳到 GitHub。</param>
/// <param name="thisComputer">這台電腦的帳號名稱、電腦名稱和家目錄，不能出現在插件檔裡。</param>
internal sealed partial class ReleaseCommands(
    Downloader downloader,
    TextWriter output,
    StepBoard board,
    IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys,
    Func<string, string, PackedPlugin> pack,
    TimeProvider time,
    IReleasePublisher publisher,
    IReadOnlyList<string> thisComputer)
{
    private const int MaxNotesLength = 200;

    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(5);

    /// <summary><c>keygen</c>：產生金鑰寫到 <paramref name="path"/>，印出公鑰。</summary>
    /// <returns>公鑰（SubjectPublicKeyInfo 的 DER）。</returns>
    public byte[] Keygen(string path, string password)
    {
        var publicKey = ReleaseKey.Create(path, password);
        output.WriteLine($"金鑰已建立：{Path.GetFullPath(path)}");
        output.WriteLine("把下一行加到 src/DeskNotifier.Core/Updates/SigningKeys.cs 的 Keys。發布一版主程式之後，才能用這把金鑰簽章：");
        output.WriteLine(Convert.ToBase64String(publicKey));
        output.WriteLine("金鑰檔和密碼需要另外備份，遺失後無法再簽章。");
        return publicKey;
    }

    /// <summary><c>check-published</c>：抓目前發布的插件索引，確認是 <paramref name="expect"/> 那一次，每個插件檔都下載得到、SHA-256 也對。</summary>
    public async Task CheckPublishedAsync(Uri source, long expect)
    {
        var index = await PublishedAsync(source);
        if (index.Serial != expect)
        {
            throw new ReleaseProblem(
                $"目前發布的是第 {index.Serial} 次（{index.Tag}），不是第 {expect} 次", "確認 Release 不是草稿，而且標為最新版。");
        }

        var work = Directory.CreateTempSubdirectory("desk-notifier-check-");
        try
        {
            foreach (var plugin in index.Plugins) await DownloadAsync(source, index.Tag, plugin, work.FullName);
        }
        finally
        {
            work.Delete(recursive: true);
        }

        output.WriteLine($"{index.Tag} 已發布：{index.Plugins.Count} 個插件檔可以下載，SHA-256 正確。");
    }

    // 和主程式一樣：先從插件索引拿 tag，再抓那一個 Release 的簽章，用內建的公鑰清單驗
    private async Task<PluginIndex> PublishedAsync(Uri source)
    {
        try
        {
            var json = await downloader.GetBytesAsync(PluginReleases.IndexAddress(source), PluginIndex.MaxBytes, IndexFile.DownloadTimeout);
            var signature = await downloader.GetBytesAsync(
                PluginReleases.SignatureAddress(source, PluginUpdates.TagOf(json)), PluginIndex.MaxSignatureBytes, IndexFile.DownloadTimeout);
            return PluginIndex.Read(json, signature, source, trustedKeys);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            throw new ReleaseProblem("找不到目前發布的插件索引", "第一次發布時加 --first。", inner: ex);
        }
        catch (DownloadException ex)
        {
            throw new ReleaseProblem($"目前發布的插件索引下載失敗：{UpdateErrors.Reason(ex)}", inner: ex);
        }
        catch (PluginIndexException ex)
        {
            throw new ReleaseProblem($"目前發布的插件索引驗證失敗：{ex.Message}", inner: ex);
        }
    }

    // 打包要幾分鐘，介紹寫錯了先說
    private static Dictionary<string, PluginPreview> Previews(string pluginsRepo)
    {
        var src = Path.Combine(pluginsRepo, "src");
        if (!Directory.Exists(src)) throw new ReleaseProblem($"找不到插件 repo 的 src 資料夾：{Path.GetFullPath(src)}");

        var projects = Directory.GetDirectories(src).SelectMany(folder => Directory.GetFiles(folder, "*.csproj")).Order(StringComparer.Ordinal).ToList();
        if (projects.Count == 0) throw new ReleaseProblem($"{Path.GetFullPath(src)} 沒有插件的 .csproj");
        return projects.ToDictionary(project => project, project => PreviewFile.Read(Path.GetDirectoryName(project)!));
    }

    /// <param name="packed">每個專案打包好的插件檔。</param>
    /// <param name="previews">每個專案的介紹。</param>
    private async Task<List<Released>> CollectAsync(
        ReleaseOptions options, IReadOnlyList<string> drops, PluginIndex? current, IReadOnlyDictionary<string, PackedPlugin> packed, Dictionary<string, PluginPreview> previews, string work)
    {
        var released = new List<Released>();
        foreach (var (project, plugin) in packed.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(plugin.Path);
            var manifest = ReadPackage(bytes, Path.GetFileName(plugin.Path)).Manifest;
            if (released.Any(r => r.Entry.Id == manifest.Id)) throw new ReleaseProblem($"兩個插件的識別碼都是 {manifest.Id}");

            var version = ThreeParts(manifest.Version, manifest.Name);
            var previous = current?.Plugins.FirstOrDefault(p => p.Id == manifest.Id);
            if (previous is not null && version < previous.Version)
                throw new ReleaseProblem($"{manifest.Name} 的版本 {version} 比目前發布的 {previous.Version} 舊", "更新插件的版本。");

            // zip 裡的檔案時間每次打包都不一樣。同一版重新打包的 SHA-256 會變，沿用原本發布的檔案，同一版才不會有兩種內容。
            // 介紹不在插件檔裡，用插件 repo 現在的，改介紹才不用升插件的版本
            if (previous is not null && version == previous.Version)
            {
                var published = await DownloadAsync(options.Source, current!.Tag, previous, work);
                released.Add(new Released(previous with { Preview = previews[project] }, published, Changed: false));
                continue;
            }

            var entry = new IndexedPlugin(
                manifest.Id, manifest.Name, DisplayText.Clean(plugin.Description, PluginInspection.MaxDescriptionLength), plugin.Icon, plugin.AccentColor,
                version, ThreeParts(manifest.MinimumHostVersion, manifest.Name), Notes(Path.GetDirectoryName(project)!, version),
                Path.GetFileName(plugin.Path), bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes))) { Preview = previews[project] };
            released.Add(new Released(entry, bytes, Changed: true));
        }

        foreach (var drop in drops)
        {
            if (current?.Plugins.Any(p => p.Id == drop) != true) throw new ReleaseProblem($"--drop {drop}：目前發布的插件沒有這個識別碼");
            if (released.Any(r => r.Entry.Id == drop)) throw new ReleaseProblem($"--drop {drop}：這個插件仍在插件 repo", "先從插件 repo 移除這個插件。");
        }

        foreach (var missing in current?.Plugins.Where(p => released.All(r => r.Entry.Id != p.Id) && !drops.Contains(p.Id)) ?? [])
            throw new ReleaseProblem($"目前發布的「{missing.Name}」不在這次的插件裡", $"確定移除時加 --drop {missing.Id}。");

        var duplicate = released.GroupBy(r => r.Entry.File, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new ReleaseProblem($"兩個插件檔的名稱都是 {duplicate.Key}");

        return [.. released.OrderBy(r => r.Entry.Id, StringComparer.Ordinal)];
    }

    // 沿用上次發布的插件檔也要掃，這次會再公開一次
    private void ScanContents(List<Released> plugins, string folder)
    {
        foreach (var plugin in plugins)
        {
            using var zip = new ZipArchive(new MemoryStream(plugin.Bytes));
            zip.ExtractToDirectory(Path.Combine(folder, plugin.Entry.File));
        }

        PublicFiles.Scan(folder, PublicFiles.ThisComputerWords(thisComputer));
    }

    private async Task<byte[]> DownloadAsync(Uri source, string tag, IndexedPlugin plugin, string work)
    {
        var folder = Directory.CreateDirectory(Path.Combine(work, "published")).FullName;
        var path = Path.Combine(folder, plugin.File);
        try
        {
            await downloader.DownloadFileAsync(
                PluginReleases.FileAddress(source, tag, plugin.File), path, plugin.Size, Convert.FromHexString(plugin.Sha256), FileTimeout);
        }
        catch (DownloadException ex)
        {
            throw new ReleaseProblem($"{tag} 的 {plugin.File} 下載失敗：{UpdateErrors.Reason(ex)}", inner: ex);
        }

        var bytes = File.ReadAllBytes(path);
        ReadPackage(bytes, plugin.File);
        return bytes;
    }

    // 主程式只認三段的版本號。四段的話第四段一定要是 0，不然兩個不同的版本會變成一樣
    private static Version ThreeParts(Version version, string name)
    {
        if (version.Revision > 0) throw new ReleaseProblem($"{name} 的版本 {version} 有四段", "插件的版本只能有三段，例如 1.2.0。");
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    // CHANGELOG.md 裡「## 0.2.0」下面第一行有字的就是這一版改了什麼
    private static string Notes(string folder, Version version)
    {
        var path = Path.Combine(folder, "CHANGELOG.md");
        var lines = File.Exists(path) ? File.ReadAllLines(path) : [];
        var heading = Array.FindIndex(lines, line => line.Trim() == $"## {version}");
        if (heading < 0) throw new ReleaseProblem($"{path} 缺少「## {version}」", "寫上這一版的改動。");

        var notes = lines.Skip(heading + 1).TakeWhile(line => !line.StartsWith('#')).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        if (notes is null) throw new ReleaseProblem($"{path} 的「## {version}」沒有內容", "寫上這一版的改動。");
        if (notes.Length > MaxNotesLength) throw new ReleaseProblem($"{path} 的「## {version}」第一行超過 {MaxNotesLength} 個字");
        return DisplayText.Clean(notes, MaxNotesLength);
    }

    private static PluginPackage ReadPackage(byte[] bytes, string file)
    {
        try
        {
            return PluginPackage.Read(bytes, PluginManager.HostVersion);
        }
        catch (PluginPackageException ex)
        {
            throw new ReleaseProblem($"{file} 無法安裝：{ex.Message}", inner: ex);
        }
    }

    private byte[] IndexJson(Uri source, long serial, string tag, List<Released> plugins)
    {
        var index = IndexFile.Start(source, serial, tag, time.GetUtcNow());
        index["plugins"] = new JsonArray([.. plugins.Select(p => Entry(p.Entry))]);
        return IndexFile.ToBytes(index);
    }

    private static JsonObject Entry(IndexedPlugin plugin)
    {
        var entry = new JsonObject
        {
            ["id"] = plugin.Id,
            ["name"] = plugin.Name,
            ["description"] = plugin.Description,
        };
        if (plugin.Icon is not null) entry["icon"] = plugin.Icon;
        if (plugin.AccentColor is not null) entry["accentColor"] = plugin.AccentColor;
        entry["version"] = plugin.Version.ToString();
        entry["minimumHostVersion"] = plugin.MinimumHostVersion.ToString();
        if (plugin.Notes is not null) entry["notes"] = plugin.Notes;
        entry["file"] = plugin.File;
        entry["size"] = plugin.Size;
        entry["sha256"] = plugin.Sha256;
        if (plugin.Preview.Samples.Count > 0) entry["samples"] = new JsonArray([.. plugin.Preview.Samples.Select(s => new JsonObject { ["title"] = s.Title, ["body"] = s.Body })]);
        if (plugin.Preview.Setup.Count > 0) entry["setup"] = new JsonArray([.. plugin.Preview.Setup.Select(s => JsonValue.Create(s))]);
        return entry;
    }

    // 寫出去之前，用主程式同一段驗章程式和內建的公鑰清單再驗一次，主程式收得到才寫
    private void Verify(byte[] json, byte[] signature, Uri source, List<Released> plugins)
    {
        PluginIndex index;
        try
        {
            index = PluginIndex.Read(json, signature, source, trustedKeys);
        }
        catch (PluginIndexException ex)
        {
            throw new ReleaseProblem($"簽章後的插件索引驗證失敗：{ex.Message}", inner: ex);
        }

        foreach (var (entry, bytes, _) in plugins)
        {
            var listed = index.Plugins.Single(p => p.Id == entry.Id);
            if (listed.Size != bytes.LongLength || listed.Sha256 != Convert.ToHexStringLower(SHA256.HashData(bytes)))
                throw new ReleaseProblem($"{entry.File} 的大小或 SHA-256 和插件索引不同");
            if (!listed.Preview.Samples.SequenceEqual(entry.Preview.Samples) || !listed.Preview.Setup.SequenceEqual(entry.Preview.Setup))
                throw new ReleaseProblem($"插件索引裡 {entry.Name} 的介紹和 {PreviewFile.FileName} 不同");
            ReadPackage(bytes, entry.File);
        }
    }

    private static void Write(string folder, byte[] json, byte[] signature, List<Released> plugins) =>
        ReleaseFolder.Write(folder, ReleaseNotes(Path.GetFileName(folder), plugins), temp =>
        {
            File.WriteAllBytes(Path.Combine(temp, PluginReleases.IndexFileName), json);
            File.WriteAllBytes(Path.Combine(temp, PluginReleases.SignatureFileName), signature);
            foreach (var (entry, bytes, _) in plugins) File.WriteAllBytes(Path.Combine(temp, entry.File), bytes);
        });

    // 這次有變的插件排前面
    private static string ReleaseNotes(string tag, List<Released> plugins)
    {
        var text = new StringBuilder($"# 插件 {tag}\n\n");
        foreach (var (entry, _, changed) in plugins.OrderByDescending(p => p.Changed))
        {
            text.Append($"- {entry.Name} {entry.Version}");
            if (entry.Notes is not null) text.Append($"：{entry.Notes}");
            if (!changed) text.Append("（沒有變）");
            text.Append('\n');
        }

        return text.ToString();
    }

    private static string[] Uploaded(List<Released> plugins) =>
        [PluginReleases.IndexFileName, PluginReleases.SignatureFileName, .. plugins.Select(p => p.Entry.File), ReleaseFolder.NotesFileName];

    private void PrintUpload(Uri source, string tag, long serial, string folder, IReadOnlyList<string> files)
    {
        var repo = GitHubReleases.OwnerAndName(source);
        board.WriteLine();
        board.WriteLine($"{tag} 已打包：{folder}");
        board.WriteLine("確認插件 repo 的 main 已經推送，再執行：");

        // GitHub 的「最新版」照 Release 對應的 commit 時間排，標籤要在 main 最新的 commit 上
        board.WriteLine($"gh release create {tag} --repo {repo} --target main --latest --title \"插件 {tag}\" {GitHubReleases.UploadArguments(folder, files)}");
        board.WriteLine("上傳後確認：");
        board.WriteLine(CheckCommand(source, serial));
    }

    private static string CheckCommand(Uri source, long serial)
    {
        var testSource = source == PluginReleases.Default ? "" : $" --plugin-releases {source.AbsoluteUri}";
        return $"dotnet run --project src/DeskNotifier.Release -- check-published --expect {serial}{testSource}";
    }

    private sealed record Released(IndexedPlugin Entry, byte[] Bytes, bool Changed);
}
