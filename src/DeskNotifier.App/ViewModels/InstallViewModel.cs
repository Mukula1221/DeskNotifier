using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.App.ViewModels;

/// <summary>按「安裝」之前的確認：裝的是哪個插件、哪個版本，以及沒有簽章的警告。</summary>
public sealed class InstallViewModel
{
    /// <param name="package">檢查過的插件檔。</param>
    /// <param name="check">新裝還是換版本。</param>
    public InstallViewModel(PluginPackage package, InstallCheck check)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(check);

        Package = package;
        var manifest = package.Manifest;
        if (check.Kind == InstallKind.New)
        {
            Title = $"要安裝「{manifest.Name}」嗎？";
            Details = $"版本 {manifest.Version}";
        }
        else
        {
            Title = $"要把「{manifest.Name}」換成 {manifest.Version} 嗎？";

            // 現在的插件沒有載入或沒寫版本時，不知道目前是哪一版，就不寫
            Details = check.CurrentVersion is { } current ? $"目前是 {current}" : null;
        }
    }

    /// <summary>標題，例如「要安裝「示範插件」嗎？」。名稱整理過。</summary>
    public string Title { get; }

    /// <summary>版本的說明，例如「版本 0.1.0」「目前是 0.1.0」。換版本但不知道目前是哪一版時是 null。</summary>
    public string? Details { get; }

    /// <summary>沒有簽章的警告，每次都要顯示。Windows 上插件關在沙箱裡，讀不到其他插件的密碼，只拿得到自己的。</summary>
    public string Warning => OperatingSystem.IsWindows()
        ? "這個插件沒有簽章，沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在這個插件填的帳號密碼。只安裝你信得過的人給的檔案。"
        : "這個插件沒有簽章，沒辦法確認是誰做的。插件讀得到你在 Desk Notifier 存的密碼，只安裝你信得過的人給的檔案。";

    /// <summary>使用者按了「安裝」就排進去的插件檔。</summary>
    internal PluginPackage Package { get; }
}
