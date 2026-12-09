using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>把寫插件資料夾時的硬碟錯誤換成給使用者看的原因。</summary>
public static class InstallErrors
{
    /// <summary>認得的錯誤回傳原因，例如「磁碟空間不夠」，可以直接接在「：」後面顯示。</summary>
    /// <param name="error">寫插件資料夾時丟的例外。</param>
    /// <returns>給使用者看的原因。認不得的是 null，要記到 log。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static string? Reason(Exception error) => WriteErrors.Reason(error, "插件資料夾");
}
