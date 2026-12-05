namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>搬插件的資料夾：改名、判斷是不是同一顆硬碟、跨硬碟時複製。</summary>
internal static class FolderMove
{
    private const int Attempts = 4;

    // ERROR_NOT_SAME_DEVICE 包成 HRESULT
    private const int NotSameDevice = unchecked((int)0x80070011);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };

    /// <summary>把資料夾改名，或搬到同一顆硬碟的另一個位置。失敗的話資料夾留在原地。</summary>
    /// <exception cref="IOException">
    /// <paramref name="target"/> 已經存在、兩個位置不在同一顆硬碟（<see cref="IsOtherVolume"/>），或試了幾次還是搬不動。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限，或裡面的檔案被別的程式開著，試了幾次還是一樣。</exception>
    public static void Move(string source, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, target);
                return;
            }
            // 防毒軟體會鎖住剛寫好的檔案一下子，等一下再試。目的地已經存在、來源不見了或不在同一顆硬碟的話，再試也一樣
            catch (Exception ex) when (attempt < Attempts
                && ex is (IOException and not DirectoryNotFoundException) or UnauthorizedAccessException
                && !IsOtherVolume(ex) && !Path.Exists(target) && Directory.Exists(source))
            {
                Thread.Sleep(Pause);
            }
        }
    }

    /// <summary>
    /// 兩個位置在不在同一顆硬碟。不在的話 <see cref="Move"/> 會失敗，要用 <see cref="Copy"/>。
    /// 只看磁碟機代號，中間有指到別顆硬碟的連結時看不出來，這時候 <see cref="Move"/> 丟的例外 <see cref="IsOtherVolume"/> 認得。
    /// </summary>
    public static bool SameVolume(string first, string second) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(first)), Path.GetPathRoot(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    /// <summary><see cref="Move"/> 失敗是不是因為兩個位置其實不在同一顆硬碟。是的話資料夾沒有動，要改用 <see cref="Copy"/>。</summary>
    public static bool IsOtherVolume(Exception error) => error is IOException { HResult: NotSameDevice };

    /// <summary>把整個資料夾複製到 <paramref name="target"/>，可以跨硬碟。失敗的話刪掉複製到一半的 <paramref name="target"/>。</summary>
    /// <param name="source">要複製的資料夾。</param>
    /// <param name="target">複製到哪裡，必須還不存在。</param>
    /// <exception cref="IOException"><paramref name="target"/> 已經存在，或讀寫失敗。複製到一半的也刪不掉的話，兩個例外都在 InnerException 裡。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀寫。</exception>
    public static void Copy(string source, string target)
    {
        if (Path.Exists(target)) throw new IOException($"要複製到的資料夾已經存在：{target}");

        try
        {
            CopyContents(source, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"複製資料夾失敗，複製到一半的資料夾也刪不掉：{target}", new AggregateException(error, cleanup));
            }

            throw;
        }
    }

    private static void CopyContents(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", Everything)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var folder in Directory.EnumerateDirectories(source, "*", Everything)) CopyContents(folder, Path.Combine(target, Path.GetFileName(folder)));
    }
}
