namespace DeskNotifier.Core.Updates;

/// <summary>主程式在 GitHub 上發布的位置，和 Velopack 認得這個程式的名稱。</summary>
public static class DeskNotifierReleases
{
    /// <summary>打包時 <c>vpk pack --packId</c> 用的名稱。改了的話，已經安裝的那一份就找不到新版。</summary>
    public const string PackageId = "DeskNotifierApp";

    /// <summary>主程式預設去抓更新的 Releases。</summary>
    public static Uri Host { get; } = new("https://github.com/Mukula1221/desk-notifier/releases");
}
