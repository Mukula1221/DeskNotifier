using DeskKit.Core.Text;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class MarkdownImagesTests
{
    private const string Address = "/uploads/a.png";

    private static readonly Dictionary<string, ShownMedia> Media = new[]
    {
        Image(Address, Picture(10)), Image("https://example.com/b.png", Picture(20)), Image("/uploads/broken.png", Picture(30) with { Width = 9 }),
        Image("/uploads/slow.png", null, isLoading: true), Image("/uploads/gone.png", null),
        new ShownMedia(new ContentMedia("/uploads/v.mp4", "ref-v", "操作過程.mp4", ContentMediaKind.Video), null, false),
        new ShownMedia(new ContentMedia("https://example.com/w", "ref-w", "", ContentMediaKind.Video), null, false),
    }.ToDictionary(m => m.Media.Address);

    private static ShownMedia Image(string address, ImagePixels? pixels, bool isLoading = false) =>
        new(new ContentMedia(address, $"ref {address}", "", ContentMediaKind.Image), pixels, isLoading);

    private static ImagePixels Picture(byte color) => ImagePixels.Pack([color, color, color, color, color, color], 2, 1);

    // 圖片寫成「[替代文字 顏色]」，比較看得出排在哪裡
    private static List<string> Show(IEnumerable<RichBlock> blocks) => [.. blocks.Select(b => b switch
    {
        RichParagraph p => string.Concat(p.Spans.Select(s => s switch { RichTextSpan t => t.Text, RichLink l => $"<{l.Text}>", _ => "/" })),
        RichHeading h => $"# {string.Concat(h.Spans.Select(s => s is RichTextSpan t ? t.Text : s is RichLink l ? $"<{l.Text}>" : "/"))}",
        RichImage i => $"[{i.Text} {i.Pixels.Span[0]}]",
        RichVideo v => $"▶ {v.Text} {v.Key}",
        RichList l => $"- {string.Join(" | ", l.Items.Select(item => string.Join(" ", Show(item))))}",
        RichQuote q => $"> {string.Join(" ", Show(q.Blocks))}",
        RichTable t => $"表格 {string.Join(" ", t.Rows.SelectMany(r => r).Select(c => string.Concat(c.Select(s => s is RichTextSpan x ? x.Text : s is RichLink l ? $"<{l.Text}>" : "/"))))}",
        _ => b.GetType().Name,
    })];

    private static List<string> Parse(string markdown) => Show(MarkdownBlocks.Parse(markdown, Media));

    [Theory]
    [InlineData("前面\n\n![截圖](/uploads/a.png)\n\n後面", new[] { "前面", "[截圖 10]", "後面" })]
    [InlineData("前面 ![截圖](/uploads/a.png) 後面", new[] { "前面 ", "[截圖 10]", " 後面" })]
    [InlineData("前面\n![截圖](/uploads/a.png)\n後面", new[] { "前面", "[截圖 10]", "後面" })]
    [InlineData("![一](/uploads/a.png)\n![二](https://example.com/b.png)", new[] { "[一 10]", "[二 20]" })]
    [InlineData("![一](/uploads/a.png) ![一](/uploads/a.png)", new[] { "[一 10]", "[一 10]" })]
    [InlineData("- 第一項 ![截圖](/uploads/a.png)\n- 第二項", new[] { "- 第一項  [截圖 10] | 第二項" })]
    [InlineData("> ![截圖](/uploads/a.png)", new[] { "> [截圖 10]" })]
    [InlineData("![](/uploads/a.png)", new[] { "[ 10]" })]
    public void Images_SplitTheParagraph(string markdown, string[] expected) => Assert.Equal(expected, Parse(markdown));

    [Fact]
    public void Images_KnowWhichOneTheyAre() => Assert.Equal("ref /uploads/a.png", Assert.IsType<RichImage>(Assert.Single(MarkdownBlocks.Parse("![截圖](/uploads/a.png)", Media))).Key);

    [Fact]
    public void ImagesStillLoading_SaySo() => Assert.Equal(["前面 ", "圖片載入中…", " 後面"], Parse("前面 ![截圖](/uploads/slow.png) 後面"));

    [Fact]
    public void Videos_AreABox_WithTheFileNameOrTheText() =>
        Assert.Equal(["看 ", "▶ 操作過程.mp4 ref-v", "▶ 示範 ref-w"], Parse("看 ![示範](/uploads/v.mp4)\n![示範](https://example.com/w)"));

    // Jira 的縮圖外面包著連結
    [Fact]
    public void ImageInsideALink_IsShown() => Assert.Equal(["看 ", "[截圖 10]"], Parse("看 [![截圖](/uploads/a.png)](https://example.com/big.png)"));

    // 欄位很窄，圖片放進去看不清楚。標題也維持一行
    [Fact]
    public void TablesAndHeadings_KeepTheLink() => Assert.Equal(
        ["# <圖片：截圖>", "表格 圖 <圖片：截圖> <影片：示範>"],
        Parse("# ![截圖](https://example.com/b.png)\n\n| 圖 |\n|---|\n| ![截圖](https://example.com/b.png) ![示範](https://example.com/w) |"));

    [Theory]
    [InlineData("![沒抓到](/uploads/c.png)", "圖片：沒抓到")]
    [InlineData("![沒抓到](https://example.com/c.png)", "<圖片：沒抓到>")]
    [InlineData("![沒抓到](/uploads/gone.png)", "圖片：沒抓到")]
    [InlineData("![壞掉](/uploads/broken.png)", "圖片：壞掉")]
    public void ImagesThatAreNotThere_StayAsTheyWere(string markdown, string expected) => Assert.Equal([expected], Parse(markdown));

    [Fact]
    public void TheAltText_IsCleaned() => Assert.Equal(["[photogpj 10]"], Parse("![photo&#x202E;gpj](/uploads/a.png)"));

    [Fact]
    public void PlainText_HasNoImages()
    {
        var content = new StoredContent("![截圖](/uploads/a.png)", ContentFormat.PlainText, [], false, false);

        Assert.Equal(["![截圖](/uploads/a.png)"], Show(ContentBlocks.Of(content, Media)));
        Assert.Equal(["[截圖 10]"], Show(ContentBlocks.Of(content with { Format = ContentFormat.Markdown }, Media)));
    }
}
