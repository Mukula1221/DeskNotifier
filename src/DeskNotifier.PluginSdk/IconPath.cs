using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskNotifier.PluginSdk;

/// <summary>
/// 檢查圖示是不是畫得出來的 24x24 SVG path。SVG 允許、但是 Avalonia 讀不懂的寫法也算問題，因為主程式用 Avalonia 畫。
/// 只看線的端點有沒有超出範圍，曲線中間凸出去看不出來。插件的約定檢查和主程式用同一份，主程式不能假設插件作者跑過檢查。
/// </summary>
internal static class IconPath
{
    private const double Size = 24;

    // 相對座標一直加下去會有一點誤差
    private const double Tolerance = 0.01;

    // 每個指令後面要接幾個數字。A 的第 4 和第 5 個是旗標，只能是 0 或 1
    private static readonly Dictionary<char, int> NumbersOf = new()
    {
        ['M'] = 2, ['L'] = 2, ['H'] = 1, ['V'] = 1, ['C'] = 6, ['S'] = 4, ['Q'] = 4, ['T'] = 2, ['A'] = 7, ['Z'] = 0,
    };

    private static readonly Regex Space = new(@"\G\s*", RegexOptions.CultureInvariant);
    private static readonly Regex Separator = new(@"\G\s*,?\s*", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new(@"\G-?([0-9]+(\.[0-9]+)?|\.[0-9]+)([eE][-+][0-9]+)?", RegexOptions.CultureInvariant);
    private static readonly Regex Flag = new(@"\G[01]", RegexOptions.CultureInvariant);

    /// <summary>找出圖示的問題，沒有問題就是 null。</summary>
    public static string? FindProblem(string path)
    {
        var at = Skip(Space, path, 0);
        if (at == path.Length) return "是空的";
        if (path[at] is not ('M' or 'm')) return "開頭要是 M，先移到起點";

        double x = 0, y = 0, startX = 0, startY = 0;
        while (at < path.Length)
        {
            var command = path[at];
            if (!NumbersOf.TryGetValue(char.ToUpperInvariant(command), out var count)) return $"第 {at + 1} 個字「{command}」不是 SVG path 的指令";
            at = Skip(Space, path, at + 1);

            if (count == 0)
            {
                (x, y) = (startX, startY);
                continue;
            }

            // 一個指令後面可以接好幾組數字，M 的第二組開始是畫線
            var isFirst = true;
            do
            {
                var numbers = new double[count];
                for (var i = 0; i < count; i++)
                {
                    if (!isFirst || i > 0) at = Skip(Separator, path, at);
                    var match = (command is 'A' or 'a' && i is 3 or 4 ? Flag : Number).Match(path, at);
                    if (!match.Success || !double.TryParse(match.Value, CultureInfo.InvariantCulture, out numbers[i]) || !double.IsFinite(numbers[i]))
                        return $"第 {at + 1} 個字開始，指令 {command} 的數字讀不懂或不夠";
                    at += match.Length;
                }

                var isRelative = char.IsLower(command);
                if (char.ToUpperInvariant(command) != 'V') x = numbers[char.ToUpperInvariant(command) == 'H' ? 0 : count - 2] + (isRelative ? x : 0);
                if (char.ToUpperInvariant(command) != 'H') y = numbers[count - 1] + (isRelative ? y : 0);
                if (x is < -Tolerance or > Size + Tolerance || y is < -Tolerance or > Size + Tolerance)
                    return $"畫到 ({x:0.##}, {y:0.##})，超出 24x24 的範圍";

                if (isFirst && command is 'M' or 'm') (startX, startY) = (x, y);
                isFirst = false;
                at = Skip(Space, path, at);
            }
            while (at < path.Length && !char.IsAsciiLetter(path[at]));
        }

        return null;
    }

    private static int Skip(Regex what, string path, int at) => at + what.Match(path, at).Length;
}
