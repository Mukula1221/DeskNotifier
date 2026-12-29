using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

public sealed class ChangelogTests
{
    private const string Good = """
        # 版本紀錄

        版本號照[語意化版本](https://semver.org/lang/zh-TW/)：只修問題加第三碼，加功能加第二碼。

        ## 0.5.1 - 2026-12-20

        - 修正搜尋有時候找不到剛收到的通知。

        ## 0.5.0 - 2026-12-18

        - 可以用安裝檔安裝，之後自己更新。
        - 解除安裝時保留設定、通知、插件和密碼。

        ### 要注意

        - 用解壓縮版的人，先從常駐圖示按「結束」，再跑安裝檔。
        """;

    [Fact]
    public void Parse_ReadsEveryVersion_NewestFirst()
    {
        var entries = Changelog.Parse(Good);

        Assert.Equal([new Version(0, 5, 1), new Version(0, 5, 0)], entries.Select(e => e.Version));
        Assert.Equal(new DateOnly(2026, 12, 18), entries[1].Date);
        Assert.Equal(["可以用安裝檔安裝，之後自己更新。", "解除安裝時保留設定、通知、插件和密碼。"], entries[1].Items);
        Assert.Equal(["用解壓縮版的人，先從常駐圖示按「結束」，再跑安裝檔。"], entries[1].Notices);
        Assert.Empty(entries[0].Notices);
    }

    [Fact]
    public void Problems_ForAGoodChangelog_IsEmpty()
    {
        Assert.Empty(Changelog.Problems(Good, "0.5.1", tag: null));
        Assert.Empty(Changelog.Problems(Good, "0.5.1", tag: "v0.5.1"));
        Assert.Empty(Changelog.Problems(Good.ReplaceLineEndings("\r\n"), "0.5.1", tag: null));
    }

    // PasswordKeeperExtension 的 tools/check.js 的規則，每一條一個不合格的例子
    [Theory]
    [InlineData("0.5", null, "版本號")]
    [InlineData("0.5.1.0", null, "版本號")]
    [InlineData("0.5.01", null, "版本號")]
    [InlineData("0.5.2", null, "最上面")]
    [InlineData("0.5.1", "0.5.1", "標籤")]
    [InlineData("0.5.1", "v0.5.2", "標籤")]
    public void Problems_VersionOrTagNotMatching(string version, string? tag, string expected)
    {
        Assert.Contains(expected, Assert.Single(Changelog.Problems(Good, version, tag)));
    }

    [Theory]
    [InlineData("## 0.5.1 - 2026-12-20", "## 0.5.1 - 2026/12/20", "日期")]
    [InlineData("## 0.5.1 - 2026-12-20", "## 0.5.1 - 2026-02-30", "日期")]
    [InlineData("## 0.5.1 - 2026-12-20", "## 0.5.1", "## 版本 - 日期")]
    [InlineData("## 0.5.1 - 2026-12-20", "## 0.5.1-beta - 2026-12-20", "## 版本 - 日期")]
    [InlineData("## 0.5.0 - 2026-12-18", "## 0.6.0 - 2026-12-18", "新的版本")]
    [InlineData("## 0.5.0 - 2026-12-18", "## 0.5.1 - 2026-12-18", "新的版本")]
    [InlineData("- 修正搜尋有時候找不到剛收到的通知。", "", "至少")]
    [InlineData("- 修正搜尋有時候找不到剛收到的通知。", "修正搜尋有時候找不到剛收到的通知。", "- 開頭")]
    [InlineData("### 要注意", "### 注意事項", "要注意")]
    public void Problems_FormatBroken(string from, string to, string expected)
    {
        var text = Good.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(Good, text);

        Assert.Contains(expected, Assert.Single(Changelog.Problems(text, "0.5.1", tag: null)));
    }

    [Fact]
    public void Problems_WithoutAnyVersion_IsReported()
    {
        Assert.Contains("沒有任何版本", Assert.Single(Changelog.Problems("# 版本紀錄\n", "0.5.1", tag: null)));
    }

    // 主程式索引的 notes 最多 20 行、每行 200 字，多的主程式會丟掉，發布時就要擋
    [Fact]
    public void Problems_TooManyOrTooLongItems_AreReported()
    {
        var many = Good.Replace("- 修正搜尋有時候找不到剛收到的通知。", string.Join('\n', Enumerable.Range(1, 21).Select(i => $"- 第 {i} 件事")), StringComparison.Ordinal);
        var longer = Good.Replace("- 修正搜尋有時候找不到剛收到的通知。", $"- {new string('長', 201)}", StringComparison.Ordinal);

        Assert.Contains("20", Assert.Single(Changelog.Problems(many, "0.5.1", tag: null)));
        Assert.Contains("200", Assert.Single(Changelog.Problems(longer, "0.5.1", tag: null)));
    }

    // 1.3.0 以前的確認視窗不能捲，說明太長就看不到「下載並更新」。1.3.0 寫了 39 行，縮放 125% 的螢幕就放不下
    [Fact]
    public void Problems_NotesTallerThanTheOldDialog_AreReported()
    {
        const string only = "- 修正搜尋有時候找不到剛收到的通知。";
        // 視窗裡每件事前面多「· 」，加起來剛好兩行
        var twoLines = $"- {new string('字', 58)}";
        var fits = Good.Replace(only, string.Join('\n', [.. Enumerable.Repeat(twoLines, 11), "- 一行"]), StringComparison.Ordinal);
        var tooTall = Good.Replace(only, string.Join('\n', Enumerable.Repeat(twoLines, 12)), StringComparison.Ordinal);
        // 發布過的版本改不了
        var published = Good.Replace("- 可以用安裝檔安裝，之後自己更新。", string.Join('\n', Enumerable.Repeat(twoLines, 12)), StringComparison.Ordinal);

        Assert.Empty(Changelog.Problems(fits, "0.5.1", tag: null));
        Assert.Contains("24 行", Assert.Single(Changelog.Problems(tooTall, "0.5.1", tag: null)));
        Assert.Empty(Changelog.Problems(published, "0.5.1", tag: null));
    }
}
