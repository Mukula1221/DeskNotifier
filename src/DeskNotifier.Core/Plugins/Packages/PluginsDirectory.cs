using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>
/// 放插件的資料夾：列出、解壓縮、刪掉裡面的插件資料夾。哪個資料夾是哪個插件記在 <c>plugins.json</c>，由 <see cref="PluginInstaller"/> 管。
/// </summary>
/// <param name="path">放插件的資料夾，還沒有的話當成是空的。</param>
/// <param name="log">記錄列不出來、刪不掉的原因。</param>
/// <param name="move">替資料夾改名，參數是原本和新的路徑。</param>
internal sealed class PluginsDirectory(string path, FileLog log, Action<string, string> move)
{
    /// <summary>安裝流程自己建、用完要刪的資料夾名稱的開頭：<see cref="Unpack"/> 解壓用的，和 <see cref="Remove"/> 刪除前先改名的。</summary>
    internal const string StagePrefix = ".stage-";

    private readonly string _path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public string Name => Path.GetFileName(_path);

    /// <summary>裡面一個資料夾的完整路徑。</summary>
    public string PathOf(string folderName) => Path.Combine(_path, folderName);

    /// <summary>列出裡面的資料夾名稱，不分大小寫。列不出來是 null。</summary>
    /// <param name="writeLog">列不出來的原因要不要記到 log。畫面每次更新選單都會讀，那時候不記。</param>
    public HashSet<string>? List(bool writeLog = true)
    {
        try
        {
            return Directory.GetDirectories(_path).Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (DirectoryNotFoundException ex) when (File.Exists(_path))
        {
            // macOS 上 plugins 是檔案時也是這個錯誤，那是列不出來，不是還沒有資料夾
            if (writeLog) log.Write(PluginInstaller.LogSource, ex);
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (writeLog) log.Write(PluginInstaller.LogSource, ex);
            return null;
        }
    }

    /// <summary>把插件檔解到 <paramref name="folderName"/>。解到一半當掉的話，留下的是 <see cref="StagePrefix"/> 開頭的資料夾，不會被當成插件。</summary>
    /// <exception cref="IOException">寫不進硬碟。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫。</exception>
    public void Unpack(PluginPackage package, string folderName)
    {
        try
        {
            package.ExtractTo(PathOf(folderName), PathOf(StagePrefix + folderName), move);
        }
        catch (AggregateException ex)
        {
            // ExtractTo 解壓失敗，暫時資料夾也刪不掉。對呼叫的人來說一樣是寫不進硬碟，暫時資料夾下次啟動再刪
            throw new IOException("插件檔解壓失敗，暫時資料夾也刪不掉。", ex);
        }
    }

    /// <summary>
    /// 先改成 <see cref="StagePrefix"/> 開頭再刪。載入過的 DLL 被這個程式鎖到結束，刪不完的留到下次啟動，改名之後不會再被當成插件。
    /// </summary>
    /// <returns>原本名稱的資料夾已經不在了。改不了名是 false，原因記到 log。</returns>
    public bool Remove(string folderName)
    {
        var trash = $"{StagePrefix}{folderName}-{Guid.NewGuid():N}";
        try
        {
            move(PathOf(folderName), PathOf(trash));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(PluginInstaller.LogSource, ex);
            return false;
        }

        TryDelete(trash);
        return true;
    }

    /// <summary>直接刪掉，刪不掉的原因記到 log。</summary>
    public void TryDelete(string folderName)
    {
        try
        {
            // 開發時會用 junction 或 symbolic link 把建置輸出接進 plugins。連結只刪連結本身，不能跟進去刪到連結指到的檔案
            var folder = PathOf(folderName);
            var isLink = File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);
            Directory.Delete(folder, recursive: !isLink);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(PluginInstaller.LogSource, ex);
        }
    }

    /// <summary>是不是從插件檔裝的插件的資料夾名稱：Guid 的 N 格式，32 個小寫十六進位字。其他的是手動放的。</summary>
    internal static bool IsInstalledFolder(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// 是裡面一個資料夾的名稱。不能有路徑，也不能是 . 開頭：「..」會指到外面，其他 . 開頭的不是插件。
    /// </summary>
    internal static bool IsChildName(string name) =>
        name.Length > 0 && name == Path.GetFileName(name) && !name.StartsWith('.') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}
