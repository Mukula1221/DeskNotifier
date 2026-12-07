using DeskKit.Core.Text;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App;

/// <summary>常駐圖示要顯示的樣子。</summary>
/// <param name="Badge">右下角的數字，最多 <c>9+</c>。沒有未讀的通知是 null。</param>
/// <param name="HasProblem">有異常，圖示換成橘底驚嘆號。</param>
/// <param name="ToolTip">滑鼠移到圖示上看到的文字，一行一件事，最多 127 個字。</param>
public sealed record TrayAppearance(string? Badge, bool HasProblem, string ToolTip);

/// <summary>決定常駐圖示的樣子。不碰畫面，所以可以直接測試。</summary>
public static class TrayPresenter
{
    // Windows 的上限，超過的話整段不顯示
    private const int MaxToolTip = 127;
    private const string More = "…";

    /// <summary>算出常駐圖示的樣子。異常排在前面，因為說明太長被截斷時，要先留下使用者要處理的事。</summary>
    /// <param name="unreadCount">收件夾裡沒讀的通知有幾則。</param>
    /// <param name="plugins">每組連線的插件名稱和狀態。名稱要整理過。</param>
    /// <param name="toastProblem">系統通知跳不出來的說明，沒有問題是 null。</param>
    /// <returns>圖示的樣子。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="plugins"/> 是 null。</exception>
    public static TrayAppearance Describe(int unreadCount, IReadOnlyList<(string Name, PluginState State)> plugins, string? toastProblem)
    {
        ArgumentNullException.ThrowIfNull(plugins);

        var problems = plugins.Where(p => p.State.NeedsAttention).Select(p => $"{p.Name}：{p.State.Label}").ToList();
        if (toastProblem is not null) problems.Insert(0, toastProblem);

        var lines = new List<string>(problems);
        if (unreadCount > 0) lines.Add($"{unreadCount} 則未讀");
        else if (problems.Count == 0) lines.Add("沒有新通知");

        var badge = unreadCount switch
        {
            <= 0 => null,
            > 9 => "9+",
            _ => unreadCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        return new TrayAppearance(badge, problems.Count > 0, Fit(lines));
    }

    private static string Fit(List<string> lines)
    {
        var text = string.Join('\n', lines);
        if (text.Length <= MaxToolTip) return text;

        // 放得下幾行就放幾行，最後一行寫 …，讓使用者知道還有，要打開視窗看
        var kept = "";
        foreach (var line in lines)
        {
            var next = kept.Length == 0 ? line : $"{kept}\n{line}";
            if (next.Length + 1 + More.Length > MaxToolTip) break;
            kept = next;
        }

        // 第一行就太長的話只能截斷那一行。DisplayText.Clean 不會把 emoji 切成一半
        return kept.Length == 0 ? DisplayText.Clean(lines[0], MaxToolTip) : $"{kept}\n{More}";
    }
}
