namespace DeskNotifier.App.Updates;

/// <summary>安裝版或 portable 版裝的位置對不對。解除安裝會刪掉整個安裝資料夾，所以不能和資料資料夾互相包含。</summary>
internal static class InstallPlace
{
    /// <summary>裝錯位置時給使用者看的說明。</summary>
    internal const string Problem = "Desk Notifier 裝的位置包含放資料的資料夾，解除安裝時會把資料一起刪掉。請解除安裝，再用預設的位置重新安裝。";

    /// <summary>兩個資料夾一樣，或其中一個在另一個裡面。比完整路徑，Windows 不分大小寫。</summary>
    /// <param name="installFolder">安裝資料夾或 portable 資料夾。</param>
    /// <param name="dataFolder">資料資料夾。</param>
    internal static bool Overlaps(string installFolder, string dataFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(installFolder);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        return IsInsideOrSame(dataFolder, installFolder) || IsInsideOrSame(installFolder, dataFolder);
    }

    /// <summary><paramref name="path"/> 就是 <paramref name="folder"/>，或在它裡面。</summary>
    internal static bool IsInsideOrSame(string path, string folder)
    {
        var inner = Comparable(path);
        var outer = Comparable(folder);

        // 只比開頭的話，DeskNotifierApp 會被當成在 DeskNotifier 裡面
        var prefix = outer.EndsWith(Path.DirectorySeparatorChar) ? outer : outer + Path.DirectorySeparatorChar;
        return inner == outer || inner.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string Comparable(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToUpperInvariant() : full;
    }
}
