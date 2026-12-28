using System.Text;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Release;

/// <summary>發布指令做好的資料夾，一次發布一個，名稱是標籤。</summary>
internal static class ReleaseFolder
{
    /// <summary>Release 的說明。</summary>
    public const string NotesFileName = "release-notes.md";

    /// <exception cref="InvalidOperationException"><paramref name="folder"/> 已經存在。</exception>
    public static void RefuseExisting(string folder)
    {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new InvalidOperationException($"{folder} 已經存在，沒有蓋掉。要重新產生的話先自己刪掉。");
    }

    /// <summary>先寫在旁邊再改名，寫到一半失敗不會留下少了檔案的資料夾。</summary>
    /// <param name="folder">完整路徑，還不能存在。</param>
    /// <param name="notes"><see cref="NotesFileName"/> 的內容。</param>
    /// <param name="writeFiles">把其他檔案寫進收到的資料夾。</param>
    /// <exception cref="InvalidOperationException"><paramref name="folder"/> 已經存在。</exception>
    public static void Write(string folder, string notes, Action<string> writeFiles)
    {
        var root = Directory.CreateDirectory(Path.GetDirectoryName(folder)!).FullName;
        RefuseExisting(folder);

        var temp = Directory.CreateDirectory(Path.Combine(root, $"{Path.GetFileName(folder)}.{Guid.NewGuid():N}.tmp")).FullName;
        try
        {
            writeFiles(temp);
            File.WriteAllText(Path.Combine(temp, NotesFileName), notes, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            FolderMove.Move(temp, folder);
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }
    }
}
