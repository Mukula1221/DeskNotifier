namespace DeskNotifier.App.ViewModels;

/// <summary>按「移除」之前的確認：要移除哪個插件，以及會一起刪掉什麼。</summary>
public sealed class RemoveViewModel
{
    /// <param name="name">插件的名稱，整理過。</param>
    /// <param name="isPendingInstall">剛從檔案安裝、還沒重新啟動。移除等於取消安裝，還沒有設定、密碼和通知可以刪。</param>
    public RemoveViewModel(string name, bool isPendingInstall)
    {
        ArgumentNullException.ThrowIfNull(name);

        Title = $"要移除「{name}」嗎？";
        Details = isPendingInstall
            ? "插件還沒裝好，移除後不會安裝。"
            : "設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。";
    }

    /// <summary>標題，例如「要移除「示範插件」嗎？」。</summary>
    public string Title { get; }

    /// <summary>會刪掉什麼，或剛裝好的插件移除後不會安裝。</summary>
    public string Details { get; }
}
