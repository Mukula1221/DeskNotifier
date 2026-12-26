using System.Text;

namespace DeskNotifier.Release;

/// <summary>檢查要公開的檔案裡有沒有不該出現的字。發布主程式和插件都用這一份。</summary>
internal static class PublicFiles
{
    /// <summary>這台電腦的帳號名稱、電腦名稱和家目錄，加上錯誤訊息裡的說法。</summary>
    public static IEnumerable<(string Word, string What)> ThisComputerWords(IReadOnlyList<string> thisComputer) =>
        thisComputer.Where(word => word.Length > 0).Select(word => (word, "這台電腦的帳號名稱、電腦名稱或家目錄"));

    /// <summary>在資料夾的每個檔案裡找。zip 裡壓縮過的內容找不到，要先解開。</summary>
    /// <param name="folder">要公開的檔案。</param>
    /// <param name="words">要找的字，和錯誤訊息裡的說法。</param>
    /// <exception cref="InvalidOperationException">找到了。訊息寫是哪個檔案、哪一種字，不寫出那個字。</exception>
    public static void Scan(string folder, IEnumerable<(string Word, string What)> words)
    {
        // 執行檔裡的字串可能是 UTF-8 也可能是 UTF-16，兩種都找。英文字母不分大小寫，路徑常常大小寫不一樣
        var patterns = words
            .SelectMany(word => new[] { Encoding.UTF8, Encoding.Unicode }.Select(encoding => (Bytes: Fold(encoding.GetBytes(word.Word)), word.What)))
            .ToList();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var content = Fold(File.ReadAllBytes(file));
            foreach (var (bytes, what) in patterns)
            {
                if (content.AsSpan().IndexOf(bytes) >= 0)
                    throw new InvalidOperationException($"{Path.GetRelativePath(folder, file)} 裡找到{what}，沒有打包。這個字不該出現在公開的程式裡。");
            }
        }
    }

    private static byte[] Fold(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is >= (byte)'A' and <= (byte)'Z') bytes[i] += 'a' - 'A';
        }

        return bytes;
    }
}
