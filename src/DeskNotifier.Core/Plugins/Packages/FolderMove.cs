namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>改資料夾的名稱，例如插件資料夾和發布指令寫好的發布資料夾。只在同一個資料夾裡改，不會跨硬碟。</summary>
internal static class FolderMove
{
    private const int Attempts = 4;

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    /// <summary>把資料夾改名。失敗的話資料夾留在原地。</summary>
    /// <exception cref="IOException"><paramref name="target"/> 已經存在，或試了幾次還是改不了名。</exception>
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
            // 防毒軟體會鎖住剛寫好的檔案一下子，等一下再試。目的地已經存在或來源不見了的話，再試也一樣
            catch (Exception ex) when (attempt < Attempts
                && ex is (IOException and not DirectoryNotFoundException) or UnauthorizedAccessException
                && !Path.Exists(target) && Directory.Exists(source))
            {
                Thread.Sleep(Pause);
            }
        }
    }
}
