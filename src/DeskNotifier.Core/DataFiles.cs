namespace DeskNotifier.Core;

/// <summary>資料資料夾裡的檔案和資料夾名稱。</summary>
/// <remarks>加了新的資料檔，要決定換版本前要不要備份，看 <see cref="Updates.BackedUpData"/>。</remarks>
public static class DataFiles
{
    /// <summary>程式的設定和每組連線的設定。</summary>
    public const string Settings = "settings.json";

    /// <summary>裝了哪些插件。</summary>
    public const string InstalledPlugins = "plugins.json";

    /// <summary>通知清單，加密過。</summary>
    public const string Notifications = "notifications.dat";

    /// <summary>通知的內文，加密過。</summary>
    public const string Contents = "contents";

    /// <summary>播影片的瀏覽器元件放自己檔案的地方，沒有影片。不備份，刪掉會自己再建。</summary>
    public const string VideoPlayer = "video-player";

    /// <summary>每組連線「上次看到哪裡」。</summary>
    public const string Checkpoints = "checkpoints";

    /// <summary>插件的檔案。啟動參數可以換到別的位置。</summary>
    public const string Plugins = "plugins";

    /// <summary>下載到一半和下載好的插件。</summary>
    public const string PluginDownloads = "downloads";

    /// <summary>macOS 每個插件的沙箱可以寫的資料夾。</summary>
    public const string MacSandboxes = "plugin-sandboxes";

    /// <summary>裝好缺的插件、重新啟動之後才要匯入的設定檔，讀到就刪。看 <see cref="Transfer.PendingImportFile"/>。</summary>
    public const string PendingImport = "pending-import.json";

    /// <summary>移除時保留設定，而且原本有開機啟動。裝回來第一次打開時恢復開機啟動，再刪掉這個空的檔案。</summary>
    public const string RestoreStartup = "restore-startup";

    /// <summary>程式的 log。</summary>
    public const string Logs = "logs";
}
