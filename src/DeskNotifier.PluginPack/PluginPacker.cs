using System.IO.Compression;
using System.Text;
using DeskKit.Core.Plugins;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginPack;

/// <summary>把 <c>dotnet publish</c> 的輸出打包成插件檔（<c>.dnplugin</c>）。</summary>
public static class PluginPacker
{
    /// <summary>插件檔的副檔名，不含點。</summary>
    public const string Extension = "dnplugin";

    /// <summary>
    /// 載入插件，用主程式安裝時的同一套檢查看過，從插件的介紹產生說明檔，再把資料夾和說明檔壓成 zip。
    /// 寫檔之前先用 <see cref="PluginPackage.Read"/> 讀一次，使用者裝得起來的才寫出去，失敗的話不會留下檔案。
    /// </summary>
    /// <remarks>
    /// 會執行插件的建構式，而且載入過的 DLL 在程式結束前都被鎖住，所以不要把 <paramref name="publishFolder"/> 放在要刪掉的資料夾裡。
    /// 上一層的資料夾也會被載入，裡面不要放別的插件。
    /// </remarks>
    /// <param name="publishFolder">
    /// <c>dotnet publish</c> 的輸出。資料夾名稱要等於主檔名稱：<c>DemoPlugin</c> 資料夾裡的主檔是 <c>DemoPlugin.dll</c>。
    /// </param>
    /// <param name="outputFolder">放插件檔的資料夾，不存在的話會建立。</param>
    /// <param name="hostVersion">現在的主程式版本，插件需要更新的主程式就不打包。</param>
    /// <returns>寫好的插件檔的完整路徑，檔名是 <c>{資料夾名稱}-{版本}.dnplugin</c>。</returns>
    /// <exception cref="ArgumentException">任何路徑是 null 或空字串。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="hostVersion"/> 是 null。</exception>
    /// <exception cref="InvalidOperationException">插件不能打包，或打好的插件檔使用者裝不起來。<see cref="Exception.Message"/> 是原因。</exception>
    /// <exception cref="IOException">讀不到資料夾，或寫不進輸出的資料夾。</exception>
    public static string Pack(string publishFolder, string outputFolder, Version hostVersion) => PackPlugin(publishFolder, outputFolder, hostVersion).Path;

    /// <summary>和 <see cref="Pack"/> 一樣，另外回傳檢查過、名稱整理過的插件介紹，發布時插件索引要用說明、圖示和代表色。</summary>
    /// <inheritdoc cref="Pack" path="/param"/>
    /// <inheritdoc cref="Pack" path="/exception"/>
    /// <returns>寫好的插件檔的完整路徑，和插件的介紹。</returns>
    public static (string Path, PluginInfo Info) PackPlugin(string publishFolder, string outputFolder, Version hostVersion)
    {
        ArgumentException.ThrowIfNullOrEmpty(publishFolder);
        ArgumentException.ThrowIfNullOrEmpty(outputFolder);
        ArgumentNullException.ThrowIfNull(hostVersion);

        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(publishFolder));
        var folderName = Path.GetFileName(source);
        var parent = Path.GetDirectoryName(source) ?? throw new InvalidOperationException("不能打包磁碟機的根目錄。");

        var info = Inspect(parent, folderName, hostVersion);
        if (info.Version is null) throw new InvalidOperationException("插件的 Info.Version 沒有填，沒有打包。");

        // 主程式把沒有填的 MinimumHostVersion 當成沒有下限，說明檔一定要有值
        var manifest = new PluginManifest(folderName, info.Id, info.Name, info.Version, info.MinimumHostVersion ?? new Version(0, 0));

        // 資料夾名稱就是說明檔的主檔名稱。主檔名稱或識別碼不合規則的話，Parse 會拒絕，不要打出使用者裝不起來的檔案
        try
        {
            PluginManifest.Parse(manifest.ToJson());
        }
        catch (PluginPackageException)
        {
            throw new InvalidOperationException(
                $"資料夾名稱「{DisplayText.Clean(folderName, 100)}」或識別碼「{DisplayText.Clean(info.Id, 70)}」的格式不對。資料夾名稱只能有英文、數字、. _ -，最長 64 個字。");
        }

        var bytes = Zip(source, manifest);

        // 全部檢查過才寫檔。Read 的訊息是寫給安裝的使用者看的，維護者要知道是打包的檔案有問題
        try
        {
            PluginPackage.Read(bytes, hostVersion);
        }
        catch (PluginPackageException ex)
        {
            throw new InvalidOperationException($"打好的插件檔使用者裝不起來：{ex.Message}");
        }

        Directory.CreateDirectory(outputFolder);
        var path = Path.Combine(Path.GetFullPath(outputFolder), $"{folderName}-{info.Version}.{Extension}");

        // 寫到一半失敗的話，不會留下殘缺的插件檔，也不會蓋掉舊的
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }

        return (path, info);
    }

    // 回傳檢查過、名稱整理過的插件介紹
    private static PluginInfo Inspect(string parent, string folderName, Version hostVersion)
    {
        var loaded = new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly).LoadAll(parent).SingleOrDefault(p => p.FolderName == folderName)
            ?? throw new InvalidOperationException($"找不到插件資料夾「{DisplayText.Clean(folderName, 100)}」。");

        // PluginInspection 要有 log 才能記錄載入失敗的原因，原因本身會放在 Broken，所以 log 用完就刪
        var logFolder = Directory.CreateTempSubdirectory("desk-notifier-pack-log-");
        try
        {
            var (usable, broken) = PluginInspection.Inspect([loaded], hostVersion, new FileLog(logFolder.FullName, TimeProvider.System));
            if (broken.Count > 0) throw new InvalidOperationException(broken[0].Problem);

            return usable.Single().Info;
        }
        finally
        {
            logFolder.Delete(recursive: true);
        }
    }

    private static byte[] Zip(string source, PluginManifest manifest)
    {
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Select(file => (File: file, Name: Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        if (files.Any(f => string.Equals(f.Name, PluginManifest.FileName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"資料夾裡已經有「{PluginManifest.FileName}」，打包時會自己產生，請先刪掉。");

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(PluginManifest.FileName, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                writer.Write(manifest.ToJson());

            foreach (var (file, name) in files) zip.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
        }

        return stream.ToArray();
    }
}
