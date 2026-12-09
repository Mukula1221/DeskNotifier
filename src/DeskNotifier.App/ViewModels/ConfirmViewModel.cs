namespace DeskNotifier.App.ViewModels;

/// <summary>做了就救不回來或有風險的動作，按下去之前的確認，例如移除插件、永久刪除通知、允許安裝沒有簽章的插件。</summary>
public sealed class ConfirmViewModel
{
    /// <param name="title">問題，例如「要永久刪除這則通知嗎？」。</param>
    /// <param name="details">會發生什麼事，例如「刪除後找不回來。」。</param>
    /// <param name="confirmText">確定的按鈕上的字，例如「刪除」。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public ConfirmViewModel(string title, string details, string confirmText)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(confirmText);

        Title = title;
        Details = details;
        ConfirmText = confirmText;
    }

    /// <summary>標題，例如「要移除「示範插件」嗎？」。</summary>
    public string Title { get; }

    /// <summary>說明，例如會一起刪掉什麼、刪除後找不回來。</summary>
    public string Details { get; }

    /// <summary>確定的按鈕上的字，例如「移除」。</summary>
    public string ConfirmText { get; }

    /// <summary>按「移除」之前的確認：要移除哪個插件，以及會一起刪掉什麼。</summary>
    /// <param name="name">插件的名稱，整理過。</param>
    /// <param name="isPendingInstall">剛從檔案安裝、還沒重新啟動。移除等於取消安裝，還沒有設定、密碼和通知可以刪。</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> 是 null。</exception>
    public static ConfirmViewModel ForRemovingPlugin(string name, bool isPendingInstall)
    {
        ArgumentNullException.ThrowIfNull(name);

        return new ConfirmViewModel(
            $"要移除「{name}」嗎？",
            isPendingInstall
                ? "插件還沒裝好，移除後不會安裝。"
                : "設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。",
            "移除");
    }

    /// <summary>打開開發者選項「允許從檔案安裝沒有簽章的插件」之前的確認。</summary>
    public static ConfirmViewModel ForAllowingPluginFiles() => new(
        "要允許從檔案安裝沒有簽章的插件嗎？",
        "沒有簽章的插件沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在那個插件填的帳號密碼。只在測試自己寫的插件時打開。",
        "允許");
}
