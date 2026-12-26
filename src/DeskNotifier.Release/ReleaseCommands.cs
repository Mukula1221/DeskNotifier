using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
/// <param name="Publish">做完接著上傳成 Release 草稿，問過維護者再改成正式。沒有的話只印出上傳的指令。</param>
internal sealed record ReleaseOptions(string PluginsRepo, string KeyPath, string Output, Uri Source, bool First, IReadOnlyList<string> Drop, bool Publish = false);

/// <summary>打包好的插件檔，和插件索引要用、說明檔沒有的介紹。</summary>
/// <param name="Path">插件檔的完整路徑。</param>
/// <param name="Description">插件的說明，整理過。</param>
/// <param name="Icon">插件的圖示，沒有的話是 null。</param>
/// <param name="AccentColor">插件的代表色，沒有的話是 null。</param>
internal sealed record PackedPlugin(string Path, string Description, string? Icon, string? AccentColor);

/// <summary>
/// 維護者發布插件的指令：<c>keygen</c> 產生金鑰，<c>release</c> 打包、簽章、產生插件索引，<c>check-published</c> 確認上傳成功。
/// 任何一步有問題就丟 <see cref="InvalidOperationException"/>，訊息可以直接給維護者看，什麼檔案都不留。
/// </summary>
/// <param name="downloader">抓目前發布的插件索引和插件檔。</param>
/// <param name="output">印給維護者看的訊息。</param>
/// <param name="trustedKeys">主程式內建的公鑰清單，平常是 <see cref="SigningKeys.Trusted"/>。</param>
/// <param name="pack">打包一個插件專案：<c>.csproj</c> 的路徑和放插件檔的資料夾。</param>
/// <param name="time">插件索引的 <c>published</c>。</param>
/// <param name="publisher">加 <c>--publish</c> 時上傳到 GitHub。</param>
/// <param name="thisComputer">這台電腦的帳號名稱、電腦名稱和家目錄，不能出現在插件檔裡。</param>
internal sealed class ReleaseCommands(
    Downloader downloader,
    TextWriter output,
    IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys,
    Func<string, string, PackedPlugin> pack,
    TimeProvider time,
    IReleasePublisher publisher,
    IReadOnlyList<string> thisComputer)
{
    private const string Untrusted = "這把金鑰的公鑰不在主程式的公鑰清單裡，簽出去主程式不會接受";
    private const int MaxNotesLength = 200;
    private const string ReleaseNotesFileName = "release-notes.md";

    private static readonly TimeSpan IndexTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(5);

    /// <summary><c>keygen</c>：產生金鑰寫到 <paramref name="path"/>，印出公鑰。</summary>
    /// <returns>公鑰（SubjectPublicKeyInfo 的 DER）。</returns>
    public byte[] Keygen(string path, string password)
    {
        var publicKey = ReleaseKey.Create(path, password);
        output.WriteLine($"金鑰存好了：{Path.GetFullPath(path)}");
        output.WriteLine("把下面這一行貼進 src/DeskNotifier.Core/Updates/SigningKeys.cs 的 Keys，發一版主程式之後才能用這把金鑰簽：");
        output.WriteLine(Convert.ToBase64String(publicKey));
        output.WriteLine("金鑰檔和密碼要另外備份，弄丟就不能再簽。");
        return publicKey;
    }

    /// <summary>
    /// <c>release</c>：打包每個插件，和目前發布的插件索引比過版本，產生下一份插件索引並簽章，寫到 <c>{Output}/{tag}</c>，tag 是今天的日期。
    /// 全部檢查過才寫檔。接著加了 <c>--publish</c> 就上傳，沒加就印出上傳的指令。
    /// </summary>
    public async Task ReleaseAsync(ReleaseOptions options, string password)
    {
        using var key = ReleaseKey.Load(options.KeyPath, password);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        if (!trustedKeys.Any(k => k.Span.SequenceEqual(publicKey))) throw new InvalidOperationException(Untrusted);

        // 標籤打在這個 commit。插件 repo 有沒推上去的改動的話，打包的程式和標籤上的程式會不一樣
        var pluginsRepo = Path.GetFullPath(options.PluginsRepo);
        string? commit = null;
        if (options.Publish)
        {
            publisher.CheckSignedIn();
            commit = publisher.PushedCommit(pluginsRepo);
        }

        var current = options.First ? await NothingPublishedAsync(options.Source) : await PublishedAsync(options.Source);
        long serial;
        string tag;
        string folder;
        List<Released> plugins;
        var work = Directory.CreateTempSubdirectory("desk-notifier-release-");
        try
        {
            plugins = await CollectAsync(options, current, work.FullName);
            serial = (current?.Serial ?? 0) + 1;
            tag = PluginReleases.NextTag(DateOnly.FromDateTime(time.GetLocalNow().DateTime), current?.Tag);
            var json = IndexJson(options.Source, serial, tag, plugins);
            var signature = Encoding.ASCII.GetBytes(Convert.ToBase64String(
                key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
            Verify(json, signature, options.Source, plugins);

            folder = Write(options.Output, tag, json, signature, plugins);
        }
        finally
        {
            work.Delete(recursive: true);
        }

        if (commit is not null)
        {
            await publisher.PublishPluginsAsync(new PluginUpload(
                OwnerAndName(options.Source), pluginsRepo, tag, commit, folder, Path.Combine(folder, ReleaseNotesFileName), Uploaded(plugins),
                () => CheckPublishedAsync(options.Source, serial), CheckCommand(options.Source, serial)));
        }
        else
        {
            PrintUpload(options.Source, tag, serial, folder, plugins);
        }
    }

    /// <summary><c>check-published</c>：抓目前發布的插件索引，確認是 <paramref name="expect"/> 那一次，每個插件檔都下載得到、SHA-256 也對。</summary>
    public async Task CheckPublishedAsync(Uri source, long expect)
    {
        var index = await PublishedAsync(source);
        if (index.Serial != expect)
        {
            throw new InvalidOperationException(
                $"目前發布的是第 {index.Serial} 次（{index.Tag}），不是第 {expect} 次。可能 GitHub 的「最新版」還沒換過去，或 Release 沒有標成最新版。");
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

        output.WriteLine($"{index.Tag} 發布好了：{index.Plugins.Count} 個插件檔都下載得到，SHA-256 也對。");
    }

    // 第一次發布：確認真的還沒有任何插件索引，不然 serial 從 1 開始，主程式會當成舊的而不用
    private async Task<PluginIndex?> NothingPublishedAsync(Uri source)
    {
        try
        {
            await downloader.GetBytesAsync(PluginReleases.IndexAddress(source), PluginIndex.MaxBytes, IndexTimeout);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"確認不了是不是第一次發布：{UpdateErrors.Reason(ex)}", ex);
        }

        throw new InvalidOperationException("已經有發布過的插件索引，不是第一次發布，拿掉 --first 再跑一次。");
    }

    // 和主程式一樣：先從插件索引拿 tag，再抓那一個 Release 的簽章，用內建的公鑰清單驗
    private async Task<PluginIndex> PublishedAsync(Uri source)
    {
        try
        {
            var json = await downloader.GetBytesAsync(PluginReleases.IndexAddress(source), PluginIndex.MaxBytes, IndexTimeout);
            var signature = await downloader.GetBytesAsync(
                PluginReleases.SignatureAddress(source, PluginUpdates.TagOf(json)), PluginIndex.MaxSignatureBytes, IndexTimeout);
            return PluginIndex.Read(json, signature, source, trustedKeys);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            throw new InvalidOperationException("找不到目前發布的插件索引。第一次發布要加 --first。", ex);
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"抓不到目前發布的插件索引：{UpdateErrors.Reason(ex)}", ex);
        }
        catch (PluginIndexException ex)
        {
            throw new InvalidOperationException($"目前發布的插件索引驗不過：{ex.Message}", ex);
        }
    }

    private async Task<List<Released>> CollectAsync(ReleaseOptions options, PluginIndex? current, string work)
    {
        var src = Path.Combine(options.PluginsRepo, "src");
        if (!Directory.Exists(src)) throw new InvalidOperationException($"找不到插件 repo 的 src 資料夾：{Path.GetFullPath(src)}");

        var projects = Directory.GetDirectories(src).SelectMany(folder => Directory.GetFiles(folder, "*.csproj")).Order(StringComparer.Ordinal).ToList();
        if (projects.Count == 0) throw new InvalidOperationException($"{Path.GetFullPath(src)} 底下沒有插件的 .csproj。");

        var released = new List<Released>();
        foreach (var project in projects)
        {
            var packed = pack(project, Path.Combine(work, "packed"));
            var bytes = File.ReadAllBytes(packed.Path);
            var manifest = ReadPackage(bytes, Path.GetFileName(packed.Path)).Manifest;
            if (released.Any(r => r.Entry.Id == manifest.Id)) throw new InvalidOperationException($"有兩個插件的識別碼都是 {manifest.Id}。");

            var version = ThreeParts(manifest.Version, manifest.Name);
            var previous = current?.Plugins.FirstOrDefault(p => p.Id == manifest.Id);
            if (previous is not null && version < previous.Version)
                throw new InvalidOperationException($"{manifest.Name} 的版本 {version} 比目前發布的 {previous.Version} 舊，沒有發布。");

            // zip 裡的檔案時間每次打包都不一樣。同一版重新打包的 SHA-256 會變，沿用原本發布的檔案，同一版才不會有兩種內容
            if (previous is not null && version == previous.Version)
            {
                var published = await DownloadAsync(options.Source, current!.Tag, previous, work);
                released.Add(new Released(previous, published, Changed: false));
                continue;
            }

            var entry = new IndexedPlugin(
                manifest.Id, manifest.Name, DisplayText.Clean(packed.Description, PluginInspection.MaxDescriptionLength), packed.Icon, packed.AccentColor,
                version, ThreeParts(manifest.MinimumHostVersion, manifest.Name), Notes(Path.GetDirectoryName(project)!, version),
                Path.GetFileName(packed.Path), bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            released.Add(new Released(entry, bytes, Changed: true));
        }

        foreach (var drop in options.Drop)
        {
            if (current?.Plugins.Any(p => p.Id == drop) != true) throw new InvalidOperationException($"--drop {drop}：目前發布的插件裡沒有這個識別碼。");
            if (released.Any(r => r.Entry.Id == drop)) throw new InvalidOperationException($"--drop {drop}：這個插件還在插件 repo 裡，不能拿掉。");
        }

        foreach (var missing in current?.Plugins.Where(p => released.All(r => r.Entry.Id != p.Id) && !options.Drop.Contains(p.Id)) ?? [])
            throw new InvalidOperationException($"目前發布的「{missing.Name}」這次沒有打包到。真的要拿掉的話加 --drop {missing.Id}。");

        var duplicate = released.GroupBy(r => r.Entry.File, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"有兩個插件檔都叫 {duplicate.Key}。");

        ScanContents(released, Path.Combine(work, "contents"));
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
            throw new InvalidOperationException($"{tag} 的 {plugin.File} 下載不了或內容不對：{UpdateErrors.Reason(ex)}", ex);
        }

        var bytes = File.ReadAllBytes(path);
        ReadPackage(bytes, plugin.File);
        return bytes;
    }

    // 主程式只認三段的版本號。四段的話第四段一定要是 0，不然兩個不同的版本會變成一樣
    private static Version ThreeParts(Version version, string name)
    {
        if (version.Revision > 0) throw new InvalidOperationException($"{name} 的版本 {version} 有四段，插件的版本只能有三段。");
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    // CHANGELOG.md 裡「## 0.2.0」下面第一行有字的就是這一版改了什麼
    private static string Notes(string folder, Version version)
    {
        var path = Path.Combine(folder, "CHANGELOG.md");
        var lines = File.Exists(path) ? File.ReadAllLines(path) : [];
        var heading = Array.FindIndex(lines, line => line.Trim() == $"## {version}");
        if (heading < 0) throw new InvalidOperationException($"{path} 裡沒有「## {version}」，寫上這一版改了什麼再發布。");

        var notes = lines.Skip(heading + 1).TakeWhile(line => !line.StartsWith('#')).Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        if (notes is null) throw new InvalidOperationException($"{path} 的「## {version}」下面沒有寫這一版改了什麼。");
        if (notes.Length > MaxNotesLength) throw new InvalidOperationException($"{path} 的「## {version}」太長了，最多 {MaxNotesLength} 個字。");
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
            throw new InvalidOperationException($"{file} 使用者裝不起來：{ex.Message}", ex);
        }
    }

    private byte[] IndexJson(Uri source, long serial, string tag, List<Released> plugins)
    {
        var index = new JsonObject
        {
            ["format"] = 1,
            ["source"] = source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["published"] = time.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["plugins"] = new JsonArray([.. plugins.Select(p => Entry(p.Entry))]),
        };
        return Encoding.UTF8.GetBytes(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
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
            throw new InvalidOperationException($"簽好的插件索引主程式不會接受：{ex.Message}", ex);
        }

        foreach (var (entry, bytes, _) in plugins)
        {
            var listed = index.Plugins.Single(p => p.Id == entry.Id);
            if (listed.Size != bytes.LongLength || listed.Sha256 != Convert.ToHexStringLower(SHA256.HashData(bytes)))
                throw new InvalidOperationException($"{entry.File} 和插件索引寫的大小或 SHA-256 對不上。");
            ReadPackage(bytes, entry.File);
        }
    }

    private static string Write(string outputRoot, string tag, byte[] json, byte[] signature, List<Released> plugins)
    {
        var root = Directory.CreateDirectory(outputRoot).FullName;
        var folder = Path.Combine(root, tag);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new InvalidOperationException($"{folder} 已經存在，沒有蓋掉。要重新產生的話先自己刪掉。");

        // 先寫在旁邊再改名，寫到一半失敗不會留下少了檔案的 release 資料夾
        var temp = Directory.CreateDirectory(Path.Combine(root, $"{tag}.{Guid.NewGuid():N}.tmp")).FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(temp, PluginReleases.IndexFileName), json);
            File.WriteAllBytes(Path.Combine(temp, PluginReleases.SignatureFileName), signature);
            foreach (var (entry, bytes, _) in plugins) File.WriteAllBytes(Path.Combine(temp, entry.File), bytes);
            File.WriteAllText(Path.Combine(temp, ReleaseNotesFileName), ReleaseNotes(tag, plugins), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            FolderMove.Move(temp, folder);
            return folder;
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }
    }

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

    // Releases 的網址是 https://github.com/{owner}/{repo}/releases
    private static string OwnerAndName(Uri source) => string.Join('/', source.AbsolutePath.Trim('/').Split('/').Take(2));

    private static string[] Uploaded(List<Released> plugins) =>
        [PluginReleases.IndexFileName, PluginReleases.SignatureFileName, .. plugins.Select(p => p.Entry.File), ReleaseNotesFileName];

    private void PrintUpload(Uri source, string tag, long serial, string folder, List<Released> plugins)
    {
        var repo = OwnerAndName(source);
        var files = Uploaded(plugins);

        // 每個檔案都列出來，不用 *：PowerShell 不會幫外部程式展開萬用字元
        output.WriteLine($"{tag} 準備好了：{folder}");
        output.WriteLine("到插件 repo 確認 main 已經推上去，再跑這一行上傳：");
        output.WriteLine(
            $"gh release create {tag} --repo {repo} --target main --latest --title \"插件 {tag}\" --notes-file {Quote(Path.Combine(folder, ReleaseNotesFileName))} "
            + string.Join(' ', files.Select(file => Quote(Path.Combine(folder, file)))));
        output.WriteLine("GitHub 的「最新版」照 Release 對應的 commit 時間排，標籤要打在 main 最新的 commit 上，所以指令用 --target main。");
        output.WriteLine("上傳之後確認：");
        output.WriteLine(CheckCommand(source, serial));
    }

    private static string CheckCommand(Uri source, long serial)
    {
        var testSource = source == PluginReleases.Default ? "" : $" --plugin-releases {source.AbsoluteUri}";
        return $"dotnet run --project src/DeskNotifier.Release -- check-published --expect {serial}{testSource}";
    }

    private static string Quote(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

    private sealed record Released(IndexedPlugin Entry, byte[] Bytes, bool Changed);
}
