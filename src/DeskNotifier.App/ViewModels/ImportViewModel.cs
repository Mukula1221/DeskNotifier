using DeskNotifier.Core.Transfer;

namespace DeskNotifier.App.ViewModels;

/// <summary>匯入預覽裡的一組連線，例如「示範插件／會蓋掉現在的設定／網址會改變」。</summary>
/// <param name="Name">插件的名稱，整理過。</param>
/// <param name="Status">匯入後會怎麼樣，例如「會蓋掉現在的設定，要重新輸入密碼」。</param>
/// <param name="ChangesAddress">網址和現在的不一樣，要特別標出來。</param>
/// <param name="Addresses">會連到的網址，照預覽給的樣子顯示，看起來像別的字母的主機才分得出來。</param>
public sealed record ImportRow(string Name, string Status, bool ChangesAddress, IReadOnlyList<string> Addresses);

/// <summary>匯入設定的預覽：匯入前列出每組連線會怎麼樣，使用者確認後才套用。</summary>
public sealed class ImportViewModel
{
    /// <param name="preview">檢查過的匯入檔。</param>
    public ImportViewModel(ImportPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        Rows = [.. preview.Plugins.Select(ToRow)];
    }

    /// <summary>檔案裡的每一組連線，照檔案裡的順序。</summary>
    public IReadOnlyList<ImportRow> Rows { get; }

    private static ImportRow ToRow(ImportedPlugin plugin)
    {
        if (!plugin.IsInstalled) return new(plugin.Name, "沒有安裝，會略過", false, []);

        var status = plugin.ReplacesSettings ? "會蓋掉現在的設定" : "會用檔案裡的設定";
        if (plugin.NeedsSignIn) status += "，要重新輸入密碼";
        return new(plugin.Name, status, plugin.ChangesAddress, plugin.Addresses);
    }
}
