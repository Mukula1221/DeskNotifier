using DeskKit.Core.Text;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class MarkdownBlocksTests
{
    private static readonly Uri Guide = new("https://docs.example.com/guide");

    [Fact]
    public void Paragraphs_AndSingleLineBreaks()
    {
        var blocks = MarkdownBlocks.Parse("第一行\n第二行\n\n第二段");

        Assert.Equal(
            [
                new RichParagraph([new RichTextSpan("第一行"), new RichLineBreak(), new RichTextSpan("第二行")]),
                new RichParagraph([new RichTextSpan("第二段")]),
            ],
            blocks,
            Same);
    }

    [Fact]
    public void Headings_AreHeadings_OfAnyLevel()
    {
        var blocks = MarkdownBlocks.Parse("# 大標\n\n###### 小標");

        Assert.Equal([new RichHeading([new RichTextSpan("大標")]), new RichHeading([new RichTextSpan("小標")])], blocks, Same);
    }

    [Fact]
    public void Emphasis_BecomesStyles()
    {
        var blocks = MarkdownBlocks.Parse("**粗** *斜* ~~刪~~ `碼` ***又粗又斜***");

        Assert.Equal(
            [
                new RichParagraph(
                [
                    new RichTextSpan("粗", RichStyle.Bold), new RichTextSpan(" "),
                    new RichTextSpan("斜", RichStyle.Italic), new RichTextSpan(" "),
                    new RichTextSpan("刪", RichStyle.Strikethrough), new RichTextSpan(" "),
                    new RichTextSpan("碼", RichStyle.Code), new RichTextSpan(" "),
                    new RichTextSpan("又粗又斜", RichStyle.Bold | RichStyle.Italic),
                ]),
            ],
            blocks,
            Same);
    }

    [Fact]
    public void CodeBlocks_KeepTheTextAsItIs_AndIgnoreTheLanguage()
    {
        var blocks = MarkdownBlocks.Parse("```csharp\nvar a = 1;\n  **不是粗體**\n```\n\n    縮排的程式碼");

        Assert.Equal([new RichCode("var a = 1;\n  **不是粗體**"), new RichCode("縮排的程式碼")], blocks, Same);
    }

    [Fact]
    public void Lists_KeepTheirNumbers_AndNesting()
    {
        var blocks = MarkdownBlocks.Parse("3. 第三\n4. 第四\n   - 裡面\n\n- 沒編號");

        var ordered = Assert.IsType<RichList>(blocks[0]);
        Assert.True(ordered.IsOrdered);
        Assert.Equal(3, ordered.Start);
        Assert.Equal(2, ordered.Items.Count);
        var inner = Assert.IsType<RichList>(ordered.Items[1][1]);
        Assert.False(inner.IsOrdered);
        Assert.Equal([new RichParagraph([new RichTextSpan("裡面")])], inner.Items[0], Same);

        var bullets = Assert.IsType<RichList>(blocks[1]);
        Assert.False(bullets.IsOrdered);
        Assert.Equal(1, bullets.Start);
    }

    [Fact]
    public void Quotes_AndRules()
    {
        var blocks = MarkdownBlocks.Parse("> 引言\n\n---\n\n後面");

        Assert.Equal(
            [new RichQuote([new RichParagraph([new RichTextSpan("引言")])]), new RichRule(), new RichParagraph([new RichTextSpan("後面")])],
            blocks,
            Same);
    }

    // 太深的部分畫面會放在第 8 層，這裡照原樣留著
    [Fact]
    public void DeepQuotes_AreKept()
    {
        var blocks = MarkdownBlocks.Parse(new string('>', 12) + " 最裡面");

        var depth = 0;
        RichBlock block = Assert.Single(blocks);
        while (block is RichQuote quote)
        {
            depth++;
            block = Assert.Single(quote.Blocks);
        }

        Assert.Equal(12, depth);
        Assert.Equal(new RichParagraph([new RichTextSpan("最裡面")]), block, Same);
    }

    [Fact]
    public void Tables_HaveAHeaderRow()
    {
        var blocks = MarkdownBlocks.Parse("| 欄位 | 值 |\n|---|---|\n| **狀態** | 正常 |");

        var table = Assert.IsType<RichTable>(Assert.Single(blocks));
        Assert.True(table.HasHeader);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal([new RichTextSpan("欄位")], table.Rows[0][0], SameSpan);
        Assert.Equal([new RichTextSpan("狀態", RichStyle.Bold)], table.Rows[1][0], SameSpan);
        Assert.Equal([new RichTextSpan("正常")], table.Rows[1][1], SameSpan);
    }

    [Fact]
    public void TableWith21Columns_IsShownAsCode()
    {
        var header = "|" + string.Concat(Enumerable.Range(1, 21).Select(i => $" {i} |"));
        var line = "|" + string.Concat(Enumerable.Repeat("---|", 21));
        var markdown = $"{header}\n{line}";

        var code = Assert.IsType<RichCode>(Assert.Single(MarkdownBlocks.Parse(markdown)));

        Assert.Equal(markdown, code.Text);
    }

    [Fact]
    public void TableWith201Rows_IsShownAsCode()
    {
        var rows = string.Concat(Enumerable.Range(1, 200).Select(i => $"\n| {i} |"));

        Assert.IsType<RichCode>(Assert.Single(MarkdownBlocks.Parse("| 編號 |\n|---|" + rows)));
        Assert.IsType<RichTable>(Assert.Single(MarkdownBlocks.Parse("| 編號 |\n|---|" + string.Concat(Enumerable.Range(1, 199).Select(i => $"\n| {i} |")))));
    }

    [Fact]
    public void Links_InEveryForm()
    {
        var blocks = MarkdownBlocks.Parse("[說明](https://docs.example.com/guide) <https://docs.example.com/guide> https://docs.example.com/guide");

        Assert.Equal(
            [
                new RichParagraph(
                [
                    new RichLink("說明", Guide), new RichTextSpan(" "),
                    new RichLink("https://docs.example.com/guide", Guide), new RichTextSpan(" "),
                    new RichLink("https://docs.example.com/guide", Guide),
                ]),
            ],
            blocks,
            Same);
    }

    // 中文訊息常寫成「網址：https://…，再說下去」，網址前後都沒有空白。規則和純文字的內文一樣
    [Theory]
    [InlineData("網址：https://docs.example.com/guide", "網址：", "")]
    [InlineData("請看https://docs.example.com/guide，下午回我", "請看", "，下午回我")]
    [InlineData("文件（https://docs.example.com/guide）更新了", "文件（", "）更新了")]
    [InlineData("看 https://docs.example.com/guide。", "看 ", "。")]
    [InlineData("看 (https://docs.example.com/guide).", "看 (", ").")]
    [InlineData("abchttps://docs.example.com/guide", "abchttps://docs.example.com/guide", null)]
    public void BareAddress_NextToOtherText_IsALink(string markdown, string before, string? after)
    {
        RichSpan[] expected = after is null ? [new RichTextSpan(before)] : [new RichTextSpan(before), new RichLink("https://docs.example.com/guide", Guide), new RichTextSpan(after)];

        Assert.Equal([new RichParagraph([.. expected.Where(s => s is not RichTextSpan { Text: "" })])], MarkdownBlocks.Parse(markdown), Same);
    }

    [Fact]
    public void BareAddress_InsideBold_EndsBeforeTheMark()
    {
        var blocks = MarkdownBlocks.Parse("**網址：https://docs.example.com/guide**，先看");

        Assert.Equal([new RichParagraph([new RichTextSpan("網址：", RichStyle.Bold), new RichLink("https://docs.example.com/guide", Guide), new RichTextSpan("，先看")])], blocks, Same);
    }

    // 太長的整個留成文字，不能只拿前面一段當連結，那會打開別的網頁
    [Fact]
    public void TooLongBareAddress_IsAllText()
    {
        var text = "網址：https://docs.example.com/" + new string('a', 1975) + ".bbb 好";

        Assert.Equal([new RichParagraph([new RichTextSpan(text)])], MarkdownBlocks.Parse(text), Same);
    }

    // 有人故意送一長串時，每一個網址都一路看到最後的話，會卡住十幾秒
    [Theory]
    [InlineData("https://")]
    [InlineData("https://a.b/)))))))")]
    public void ManyBareAddresses_AreFast(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 120_000 / piece.Length));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        MarkdownBlocks.Parse(text);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    // 連結的文字裡寫的網址不能自己變成連結，不然看起來是一個連結，按下去是另一個
    [Fact]
    public void BareAddress_InsideLinkText_IsPartOfThatLink()
    {
        var blocks = MarkdownBlocks.Parse("[網址：https://bank.example](https://evil.example)");

        Assert.Equal([new RichParagraph([new RichLink("網址：https://bank.example", new Uri("https://evil.example"))])], blocks, Same);
    }

    // GitHub、GitLab 的留言常把檔名寫成程式碼再加連結
    [Theory]
    [InlineData("[`README.md`](https://docs.example.com/guide)", "README.md")]
    [InlineData("[安裝\n說明](https://docs.example.com/guide)", "安裝 說明")]
    public void LinkText_KeepsCode_AndJoinsLines(string markdown, string shown)
    {
        Assert.Equal([new RichParagraph([new RichLink(shown, Guide)])], MarkdownBlocks.Parse(markdown), Same);
    }

    // 文字寫的網址和實際網址不一樣，照樣顯示文字。打開前要問的是 LinkCheck
    [Fact]
    public void LinkWhoseTextIsAnotherAddress_ShowsTheText()
    {
        var blocks = MarkdownBlocks.Parse("[https://bank.example](https://evil.example)");

        Assert.Equal([new RichParagraph([new RichLink("https://bank.example", new Uri("https://evil.example"))])], blocks, Same);
    }

    [Theory]
    [InlineData("[看這裡](javascript:alert(1))")]
    [InlineData("[看這裡](file:///C:/Windows)")]
    [InlineData("[看這裡](/relative)")]
    [InlineData("[看這裡](mailto:someone@example.com)")]
    public void LinkThatCannotBeOpened_KeepsOnlyTheText(string markdown)
    {
        Assert.Equal([new RichParagraph([new RichTextSpan("看這裡")])], MarkdownBlocks.Parse(markdown), Same);
    }

    [Fact]
    public void Images_AreLinks_NotLoaded()
    {
        var blocks = MarkdownBlocks.Parse("![logo](https://tracker.example/p.gif) ![壞掉](javascript:x)");

        Assert.Equal(
            [
                new RichParagraph(
                [
                    new RichLink("圖片：logo", new Uri("https://tracker.example/p.gif")), new RichTextSpan(" 圖片：壞掉"),
                ]),
            ],
            blocks,
            Same);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("一段 <b>粗體</b> 文字")]
    [InlineData(":smile: @someone ~town-square")]
    public void Html_AndMattermostWords_StayAsText(string markdown)
    {
        var paragraph = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(markdown)));

        Assert.Equal(markdown, string.Concat(paragraph.Spans.Select(s => Assert.IsType<RichTextSpan>(s).Text)));
    }

    [Fact]
    public void HtmlEntities_AreDecoded()
    {
        Assert.Equal([new RichParagraph([new RichTextSpan("A & B © C")])], MarkdownBlocks.Parse("A &amp; B &copy; C"), Same);
    }

    // 整篇原文整理過了也不夠：&#x202E; 解開之前是一般的文字，Markdown 解開之後才變成反過來顯示的字元
    [Theory]
    [InlineData("photo&#x202E;gpj.exe", "photogpj.exe")]
    [InlineData("報價&#x200B;&#xAD;單&#7;", "報價單")]
    [InlineData("第一段&#10;&#x2028;還是第一段", "第一段  還是第一段")]
    [InlineData("**photo&#x202E;gpj**", "photogpj")]
    public void HiddenCharacters_WrittenAsEntities_AreRemoved(string markdown, string shown)
    {
        var paragraph = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(markdown)));

        Assert.Equal(shown, Assert.IsType<RichTextSpan>(Assert.Single(paragraph.Spans)).Text);
    }

    [Theory]
    [InlineData("[photo&#x202E;gpj.exe](https://docs.example.com/guide)", "photogpj.exe")]
    [InlineData("[&#x200B;](https://docs.example.com/guide)", "https://docs.example.com/guide")]
    [InlineData("[&#x3000;](https://docs.example.com/guide)", "https://docs.example.com/guide")]
    [InlineData("![photo&#x202E;gpj](https://docs.example.com/guide)", "圖片：photogpj")]
    public void HiddenCharacters_InLinkText_AreRemoved(string markdown, string shown)
    {
        var paragraph = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(markdown)));

        Assert.Equal(new RichLink(shown, Guide), Assert.Single(paragraph.Spans));
    }

    // 看不見的字元留在連結文字裡的話，LinkCheck 認不出寫的是網址，就不會先問
    [Fact]
    public void LinkTextWithHiddenCharacters_StillAsksBeforeOpeningAnotherSite()
    {
        var paragraph = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse("[bank.example&#x200B;](https://evil.example/)")));
        var link = Assert.IsType<RichLink>(Assert.Single(paragraph.Spans));

        Assert.True(LinkCheck.Check(link.Text, link.Target)!.NeedsConfirmation);
    }

    // 丟例外的話整則內文都看不到，只剩清單那一行預覽
    [Theory]
    [InlineData("[說明](//&#x202E;)")]
    [InlineData("[說明](https://ü-.example/)")]
    public void AddressesThatBreakUri_AreText(string markdown)
    {
        var paragraph = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(markdown)));

        Assert.Equal(new RichTextSpan("說明"), Assert.Single(paragraph.Spans));
    }

    [Fact]
    public void LinkDefinitions_AreNotShown_ButUsed()
    {
        var blocks = MarkdownBlocks.Parse("看[說明][1]\n\n[1]: https://docs.example.com/guide");

        Assert.Equal([new RichParagraph([new RichTextSpan("看"), new RichLink("說明", Guide)])], blocks, Same);
    }

    [Fact]
    public void MoreThan2000Blocks_TheRestIsOneParagraph()
    {
        var markdown = string.Join("\n\n", Enumerable.Range(1, 2005).Select(i => $"第 {i} 段"));

        var blocks = MarkdownBlocks.Parse(markdown);

        Assert.Equal(2001, blocks.Count);
        Assert.Equal(new RichParagraph([new RichTextSpan("第 2000 段")]), blocks[1999], Same);
        var rest = Assert.IsType<RichParagraph>(blocks[^1]);
        var texts = rest.Spans.OfType<RichTextSpan>().Select(s => s.Text).ToList();
        Assert.Equal(["第 2001 段", "第 2002 段", "第 2003 段", "第 2004 段", "第 2005 段"], texts);
    }

    [Fact]
    public void ListWithTooManyItems_StopsAt2000Blocks()
    {
        var markdown = string.Join("\n", Enumerable.Range(1, 3000).Select(i => $"- 第 {i} 項"));

        var blocks = MarkdownBlocks.Parse(markdown);

        var list = Assert.IsType<RichList>(blocks[0]);
        Assert.Equal(1999, list.Items.Count);
        var rest = Assert.IsType<RichParagraph>(Assert.Single(blocks.Skip(1)));
        Assert.Equal("- 第 2000 項", Assert.IsType<RichTextSpan>(rest.Spans[0]).Text);
    }

    [Fact]
    public void MoreThan500Links_TheRestAreText()
    {
        var markdown = string.Join(" ", Enumerable.Range(1, 501).Select(i => $"[{i}](https://docs.example.com/{i})"));

        var spans = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(markdown))).Spans;

        Assert.Equal(500, spans.OfType<RichLink>().Count());
        Assert.Equal(" 501", Assert.IsType<RichTextSpan>(spans[^1]).Text);
    }

    [Fact]
    public void TooLongAddress_IsText()
    {
        var target = "https://docs.example.com/" + new string('a', 2000);

        Assert.Equal([new RichParagraph([new RichTextSpan("長")])], MarkdownBlocks.Parse($"[長]({target})"), Same);
    }

    [Theory]
    [InlineData("陣列 list[0 是第一個")]
    [InlineData("回覆 [急件 明天要")]
    [InlineData("圖 ![這裡")]
    [InlineData("[甲 [乙 丙")]
    public void UnmatchedBracket_IsKept(string text)
    {
        Assert.Equal([new RichParagraph([new RichTextSpan(text)])], MarkdownBlocks.Parse(text), Same);
    }

    // 沒有關起來的 [ 會一層包一層。用遞迴轉的話，幾千個就把堆疊用完，整個程式跟著結束
    [Theory]
    [InlineData("[a")]
    [InlineData("![")]
    public void ManyOpenBrackets_StayText(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, ContentCleaner.MaxTextLength / piece.Length));

        var spans = Assert.IsType<RichParagraph>(Assert.Single(MarkdownBlocks.Parse(text))).Spans;

        Assert.Equal(text, Assert.IsType<RichTextSpan>(Assert.Single(spans)).Text);
    }

    [Fact]
    public void Empty_IsNothing()
    {
        Assert.Empty(MarkdownBlocks.Parse(""));
        Assert.Empty(MarkdownBlocks.Parse("\n\n   \n"));
    }

    [Fact]
    public void ContentBlocks_PicksByFormat()
    {
        const string text = "**粗**";

        Assert.Equal(
            [new RichParagraph([new RichTextSpan("粗", RichStyle.Bold)])],
            ContentBlocks.Of(new StoredContent(text, ContentFormat.Markdown, [], false, false)),
            Same);
        Assert.Equal(
            [new RichParagraph([new RichTextSpan("**粗**")])],
            ContentBlocks.Of(new StoredContent(text, ContentFormat.PlainText, [], false, false)),
            Same);
    }

    // record 裡的清單比的是參考，要自己逐項比
    private static readonly IEqualityComparer<RichBlock> Same = new BlockComparer();

    private static readonly IEqualityComparer<RichSpan> SameSpan = new BlockComparer();

    private sealed class BlockComparer : IEqualityComparer<RichBlock>, IEqualityComparer<RichSpan>
    {
        public bool Equals(RichBlock? x, RichBlock? y) => (x, y) switch
        {
            (RichParagraph a, RichParagraph b) => a.Spans.SequenceEqual(b.Spans, this),
            (RichHeading a, RichHeading b) => a.Spans.SequenceEqual(b.Spans, this),
            (RichQuote a, RichQuote b) => a.Blocks.SequenceEqual(b.Blocks, this),
            (RichList a, RichList b) => a.IsOrdered == b.IsOrdered && a.Start == b.Start
                && a.Items.Count == b.Items.Count && a.Items.Zip(b.Items).All(p => p.First.SequenceEqual(p.Second, this)),
            (RichTable a, RichTable b) => a.HasHeader == b.HasHeader && a.Rows.Count == b.Rows.Count
                && a.Rows.Zip(b.Rows).All(r => r.First.Count == r.Second.Count && r.First.Zip(r.Second).All(c => c.First.SequenceEqual(c.Second, this))),
            _ => Equals((object?)x, y),
        };

        public bool Equals(RichSpan? x, RichSpan? y) => Equals((object?)x, y);

        public int GetHashCode(RichBlock obj) => obj.GetType().GetHashCode();

        public int GetHashCode(RichSpan obj) => obj.GetType().GetHashCode();
    }
}
