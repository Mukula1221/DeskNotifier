using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskNotifier.Release;

/// <summary><c>CHANGELOG.md</c> 裡的一版。</summary>
/// <param name="Version">版本，三段。</param>
/// <param name="Date">發布日期。</param>
/// <param name="Items">這一版改了什麼，一行一件事。主程式索引的 <c>notes</c> 抄這些。</param>
/// <param name="Notices">「### 要注意」底下的條列，只放 Release 說明。</param>
internal sealed record ChangelogEntry(Version Version, DateOnly Date, IReadOnlyList<string> Items, IReadOnlyList<string> Notices);

/// <summary>
/// 讀 <c>CHANGELOG.md</c>，檢查它和版本號對不對得上。規則照 PasswordKeeperExtension 的 <c>tools/check.js</c>（設計第 17、18 節）：
/// 版本是 X.Y.Z、最上面一版等於版本號、新的在前、日期是 YYYY-MM-DD、給了標籤時等於 v 加版本號、每一版至少一行。
/// </summary>
internal static partial class Changelog
{
    /// <summary>版本紀錄的檔名，放在 repo 最上層。</summary>
    public const string FileName = "CHANGELOG.md";

    // 主程式索引的 notes 最多收 20 行、每行 200 字，多的主程式會丟掉
    private const int MaxItems = 20;
    private const int MaxItemLength = 200;

    // 1.3.0 以前的版本，按「檢查更新」跳出的視窗不能捲，說明太長就看不到「下載並更新」。
    // 1920×1080、縮放 150% 的螢幕放得下 23 行，一行 30 個中文字
    private const int MaxDialogLines = 23;
    private const int DialogLineLength = 30;
    private const string Notice = "### 要注意";

    /// <summary>讀出每一版，順序和檔案裡一樣。格式不對的地方略過，要知道哪裡不對用 <see cref="Problems"/>。</summary>
    public static IReadOnlyList<ChangelogEntry> Parse(string text) => Read(text).Entries;

    /// <summary>檢查 <paramref name="text"/> 和版本號、標籤對不對得上。</summary>
    /// <param name="text"><c>CHANGELOG.md</c> 的內容。</param>
    /// <param name="version"><c>Directory.Build.props</c> 的 <c>&lt;Version&gt;</c>。</param>
    /// <param name="tag">要打的標籤，沒有的話不檢查。</param>
    /// <returns>每個問題一句話，給維護者看。沒有問題是空的。</returns>
    public static IReadOnlyList<string> Problems(string text, string version, string? tag)
    {
        var (entries, problems, headingsBroken) = Read(text);
        var current = ThreePart(version);
        if (current is null) problems.Add($"版本號 {version} 不是 X.Y.Z 三段，例如 0.5.1。");
        if (tag is not null && tag != $"v{version}") problems.Add($"標籤 {tag} 要等於 v 加版本號，也就是 v{version}。");

        // 標題壞掉時，前後順序和最上面一版都可能是錯的，先修標題
        if (headingsBroken) return problems;

        if (entries.Count == 0)
        {
            problems.Add($"{FileName} 裡沒有任何版本，要寫「## 版本 - 日期」。");
            return problems;
        }

        if (current is not null && entries[0].Version != current)
            problems.Add($"{FileName} 最上面一版是 {entries[0].Version}，和版本號 {version} 不一樣。");
        if (entries[0].Items.Sum(DialogLines) is var lines and > MaxDialogLines)
        {
            problems.Add(
                $"「## {entries[0].Version}」的說明在更新的視窗裡大約 {lines} 行，最多 {MaxDialogLines} 行（一行算 {DialogLineLength} 個字）。" +
                "1.3.0 以前的視窗不能捲，太長會看不到「下載並更新」。寫短一點，或把幾件事併成一件。");
        }

        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Version >= entries[i - 1].Version)
                problems.Add($"{FileName} 新的版本要寫在前面：{entries[i - 1].Version} 後面接著 {entries[i].Version}。");
        }

        return problems;
    }

    // 視窗裡每件事前面多「· 」
    private static int DialogLines(string item) => (item.Length + 2 + DialogLineLength - 1) / DialogLineLength;

    private static (List<ChangelogEntry> Entries, List<string> Problems, bool HeadingsBroken) Read(string text)
    {
        var entries = new List<ChangelogEntry>();
        var problems = new List<string>();
        var headingsBroken = false;
        (Version Version, DateOnly Date, List<string> Items, List<string> Notices)? open = null;
        var inNotices = false;

        void Close()
        {
            if (open is not { } entry) return;
            if (entry.Items.Count == 0) problems.Add($"「## {entry.Version}」底下至少要有一行這一版改了什麼。");
            if (entry.Items.Count > MaxItems) problems.Add($"「## {entry.Version}」最多 {MaxItems} 行，主程式只顯示前 {MaxItems} 行。");
            foreach (var item in entry.Items.Concat(entry.Notices).Where(item => item.Length > MaxItemLength))
                problems.Add($"「## {entry.Version}」每行最多 {MaxItemLength} 個字，這一行太長：{item[..20]}…");
            entries.Add(new ChangelogEntry(entry.Version, entry.Date, entry.Items, entry.Notices));
            open = null;
        }

        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                inNotices = false;
                var heading = Heading().Match(line);
                var version = heading.Success ? ThreePart(heading.Groups["version"].Value) : null;
                if (version is null)
                {
                    problems.Add($"「{line}」的版本不是 X.Y.Z 三段，標題要寫成「## 版本 - 日期」，例如「## 0.5.1 - 2026-12-20」。");
                    headingsBroken = true;
                    continue;
                }

                var date = DateOnly.MinValue;
                if (!heading.Groups["date"].Success)
                {
                    problems.Add($"「{line}」沒有日期，標題要寫成「## 版本 - 日期」，例如「## 0.5.1 - 2026-12-20」。");
                    headingsBroken = true;
                }
                else if (!DateOnly.TryParseExact(heading.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                {
                    problems.Add($"「{line}」的日期要寫成 YYYY-MM-DD，而且是真的日期。");
                    headingsBroken = true;
                }

                open = (version, date, [], []);
                continue;
            }

            // 第一版之前是標題和說明
            if (open is not { } current || line.Length == 0) continue;

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (line != Notice) problems.Add($"「## {current.Version}」底下的「{line}」看不懂，只認得「{Notice}」。");
                inNotices = true;
                continue;
            }

            var list = inNotices ? current.Notices : current.Items;
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                list.Add(line[2..].Trim());
            }
            else
            {
                // 還是算一行，才不會又多報一次「至少要有一行」
                problems.Add($"「## {current.Version}」底下每行要用「- 開頭」，一行一件事：{line}");
                list.Add(line.Trim());
            }
        }

        Close();
        return (entries, problems, headingsBroken);
    }

    // 只收寫成最簡形式的三段，和主程式索引的 version 一樣
    private static Version? ThreePart(string text) =>
        VersionPattern().IsMatch(text) && Version.TryParse(text, out var version) && version.ToString() == text ? version : null;

    [GeneratedRegex(@"^## (?<version>\S+)(?: - (?<date>\S+))?$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex VersionPattern();
}
