using System.Text.RegularExpressions;
using Avalonia.Media;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>插件的圖示和代表色。讀不懂的話用鈴鐺和主題色，<see cref="PluginInfo"/> 的說明裡有這樣承諾。</summary>
/// <param name="Icon">圖示。</param>
/// <param name="Color">代表色，讀不懂是 null。</param>
public sealed partial record PluginLook(Geometry Icon, Color? Color)
{
    // 插件給的，太長的話每次畫都很慢。一般 24x24 的圖示不到 1,000 個字
    private const int MaxIconLength = 10_000;

    /// <summary>讀插件的圖示和代表色。要在 Avalonia 啟動之後呼叫，圖示要靠它畫。</summary>
    /// <param name="icon">24x24 的 SVG path。</param>
    /// <param name="color"><c>#RRGGBB</c>。</param>
    public static PluginLook Of(string? icon, string? color) =>
        new(ParseIcon(icon) ?? Geometry.Parse(Tray.Bell), color is not null && ColorFormat().IsMatch(color) ? Avalonia.Media.Color.Parse(color) : null);

    private static Geometry? ParseIcon(string? icon)
    {
        // 先用插件檢查的同一套規則，只讓寫對的進到 Avalonia
        if (icon is null || icon.Length > MaxIconLength || IconPath.FindProblem(icon) is not null) return null;
        try
        {
            return Geometry.Parse(icon);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 規則沒擋到的寫法。Avalonia 丟的例外種類不一定，例如 M0 0 L1e 是 IndexOutOfRangeException。
            // 這是插件寫壞了，主視窗還是要打得開，所以一律改用鈴鐺
            return null;
        }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorFormat();
}
