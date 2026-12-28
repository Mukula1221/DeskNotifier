namespace DeskNotifier.Core.Updates;

/// <summary>換主程式版本前要備份的資料，都在資料資料夾裡。換回舊版時，舊版讀不懂新格式的就是這些。</summary>
public static class BackedUpData
{
    /// <summary>設定、裝了哪些插件、通知清單。</summary>
    public static IReadOnlyList<string> Files { get; } = [DataFiles.Settings, DataFiles.InstalledPlugins, DataFiles.Notifications];

    /// <summary>插件記的讀到哪裡、通知的內文。</summary>
    public static IReadOnlyList<string> Folders { get; } = [DataFiles.Checkpoints, DataFiles.Contents];
}
