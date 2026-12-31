using System.Globalization;
using System.Text;
using DeskKit.Core.Text;
using DeskNotifier.PluginSdk;
using Markdig;
using Markdig.Extensions.AutoLinks;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DeskNotifier.Core.Notifications;

/// <summary>把 Markdown 轉成閱讀畫面畫的區塊。只轉白名單上的寫法，其他的留成文字。可以從多個執行緒呼叫。</summary>
/// <remarks>
/// <list type="bullet">
/// <item>段落、標題、清單、引言、程式碼、表格、分隔線轉成對應的區塊。粗體、斜體、刪除線、行內程式碼轉成文字的樣式。</item>
/// <item>連結和裸網址照 <see cref="RichLinks.TryCreate"/> 的規則變成連結，不合規則的只留文字。圖片變成「圖片：替代文字」的連結，不載入。</item>
/// <item>下載好的圖片和影片自己一塊，把前後的文字分成兩段，還在下載的寫「圖片載入中…」。標題和表格裡的維持連結。</item>
/// <item>HTML 標籤原樣當文字。單一換行當成換行，和 Mattermost 網頁版一樣。</item>
/// <item>最多 <see cref="MaxBlocks"/> 個區塊，剩下的原文併成最後一段。超過 <see cref="MaxTableColumns"/> 欄或 <see cref="MaxTableRows"/> 列的表格用程式碼區塊顯示原文。</item>
/// </list>
/// </remarks>
public static class MarkdownBlocks
{
    /// <summary>一則最多幾個區塊，清單和引言裡面的也算。</summary>
    public const int MaxBlocks = PlainTextBlocks.MaxBlocks;

    /// <summary>表格最多幾欄。</summary>
    public const int MaxTableColumns = 20;

    /// <summary>表格最多幾列，包含標題列。</summary>
    public const int MaxTableRows = 200;

    private const string ImagePrefix = "圖片：";
    private const string VideoPrefix = "影片：";
    private const string Loading = "圖片載入中…";

    private static readonly MarkdownPipeline Pipeline = BuildPipeline();

    /// <summary>Markdown 轉成區塊。</summary>
    /// <param name="markdown">Markdown 原文，應該先用 <see cref="MultilineText.Clean"/> 整理過。</param>
    /// <param name="media">可以直接顯示的圖片和影片，key 是 Markdown 裡寫的網址。沒有的變成連結。</param>
    /// <returns>區塊。空的原文回傳空的清單。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="markdown"/> 是 null。</exception>
    public static IReadOnlyList<RichBlock> Parse(string markdown, IReadOnlyDictionary<string, ShownMedia>? media = null)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        var converter = new Converter(markdown, media ?? new Dictionary<string, ShownMedia>());
        var blocks = converter.Blocks(Markdown.Parse(markdown, Pipeline));
        if (converter.RestFrom is { } rest && markdown[rest..].Trim() is { Length: > 0 } leftover)
            blocks.Add(new RichParagraph(Lines(leftover)));
        return blocks;
    }

    // HTML 不解析，原樣留著。只開表格、刪除線和裸網址
    private static MarkdownPipeline BuildPipeline()
    {
        var builder = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough);

        // 要排在最前面，不然底線、星號這些會先把網址拆開
        builder.InlineParsers.Insert(0, new BareLinkParser());
        return builder.Build();
    }

    private static List<RichSpan> Lines(string text)
    {
        var spans = new List<RichSpan>();
        foreach (var line in text.Split('\n'))
        {
            if (spans.Count > 0) spans.Add(new RichLineBreak());
            if (line.Length > 0) spans.Add(new RichTextSpan(line));
        }

        return spans;
    }

    // Markdig 內建的只認前面是空白或 *_~( 的網址，而且只有空白才算結束。中文訊息寫「網址：https://…，再說下去」時，
    // 不會變成連結，前面有空白的話又會把後面整句當成網址。所以從哪裡開始、到哪裡結束改用純文字內文的規則，其他的照內建的
    private sealed class BareLinkParser() : AutoLinkParser(new AutoLinkOptions())
    {
        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            var length = PlainTextBlocks.LinkLengthAt(slice.Text.AsSpan(0, slice.End + 1), slice.Start, RichLinks.MaxTargetLength);
            if (length == 0) return base.Match(processor, ref slice);

            var link = new StringSlice(slice.Text.Substring(slice.Start, length));
            if (!base.Match(processor, ref link)) return false;

            // 粗體裡的網址，內建的會把結尾的 ** 還回來，所以不能直接加 length
            slice.Start += link.Start;
            return true;
        }
    }

    // 段落裡要換成圖片或影片的位置，分段之後就不見了
    private sealed record MediaSpan(RichBlock Block) : RichSpan;

    private sealed class Converter(string markdown, IReadOnlyDictionary<string, ShownMedia> media)
    {
        // 同一張圖可以出現好幾次，只解開一次。解不開的是 null
        private readonly Dictionary<string, byte[]?> _pixels = [];
        private int _blocks;
        private int _links;

        /// <summary>區塊數到了上限時，還沒轉的原文從哪裡開始。</summary>
        public int? RestFrom { get; private set; }

        public List<RichBlock> Blocks(ContainerBlock container)
        {
            var result = new List<RichBlock>();
            foreach (var block in container)
            {
                if (RestFrom is not null) break;
                if (_blocks >= MaxBlocks)
                {
                    RestFrom = block.Span.Start;
                    break;
                }

                result.AddRange(Convert(block));
            }

            return result;
        }

        private IReadOnlyList<RichBlock> Convert(Block block)
        {
            switch (block)
            {
                // 連結的定義只是給別的地方參照，本身不顯示
                case LinkReferenceDefinitionGroup or LinkReferenceDefinition or BlankLineBlock:
                    return [];
                case Table table:
                    return [Count(TableOf(table))];
                case ListBlock list:
                    _blocks++;
                    var items = new List<IReadOnlyList<RichBlock>>();
                    foreach (var item in list)
                    {
                        if (RestFrom is not null) break;
                        if (_blocks >= MaxBlocks)
                        {
                            // 從「- 」開始併進最後一段，看得出是清單的下一項
                            RestFrom = item.Span.Start;
                            break;
                        }

                        items.Add(item is ContainerBlock inner ? Blocks(inner) : []);
                    }

                    return [new RichList(list.IsOrdered, StartOf(list), items)];
                case QuoteBlock quote:
                    _blocks++;
                    return [new RichQuote(Blocks(quote))];
                case HeadingBlock heading:
                    return [Count(new RichHeading(Spans(heading.Inline)))];
                case CodeBlock code:
                    return [Count(new RichCode(code.Lines.ToString()))];
                case ThematicBreakBlock:
                    return [Count(new RichRule())];
                case ParagraphBlock paragraph:
                    return Paragraphs(Spans(paragraph.Inline, showsMedia: true));
                case ContainerBlock other:
                    // 白名單外的容器，把裡面的區塊攤平成一段一段
                    var inside = Blocks(other);
                    return inside.Count <= 1 || inside.Any(b => b is RichImage or RichVideo) ? inside : [new RichParagraph(Flatten(inside))];
                case LeafBlock leaf:
                    return [Count(new RichParagraph(leaf.Inline is { } inline ? Spans(inline) : Lines(leaf.Lines.ToString())))];
                default:
                    return [];
            }
        }

        // 圖片和影片自己一塊，前後的文字各自一段
        private List<RichBlock> Paragraphs(List<RichSpan> spans)
        {
            if (!spans.OfType<MediaSpan>().Any()) return [Count(new RichParagraph(spans))];

            var blocks = new List<RichBlock>();
            var text = new List<RichSpan>();
            foreach (var span in spans)
            {
                if (span is not MediaSpan shown)
                {
                    text.Add(span);
                    continue;
                }

                EndText();
                blocks.Add(Count(shown.Block));
            }

            EndText();
            return blocks;

            void EndText()
            {
                // 圖片前後的換行已經是分段了
                while (text is [RichLineBreak, ..]) text.RemoveAt(0);
                while (text is [.., RichLineBreak]) text.RemoveAt(text.Count - 1);
                if (text.Any(s => s is not RichTextSpan t || !string.IsNullOrWhiteSpace(t.Text))) blocks.Add(Count(new RichParagraph([.. text])));
                text.Clear();
            }
        }

        // 不能直接顯示的是 null，維持連結
        private MediaSpan? Shown(LinkInline image)
        {
            if (image.Url is not { } address || !media.TryGetValue(address, out var found)) return null;

            var text = DisplayText.CleanFragment(TextOf(image));
            if (found.Media.Kind == ContentMediaKind.Video) return new MediaSpan(new RichVideo(found.Media.Name.Length > 0 ? found.Media.Name : text) { Key = found.Media.Reference });
            if (found.IsLoading) return new MediaSpan(new RichParagraph([new RichTextSpan(Loading)]));
            if (found.Pixels is not { } ready) return null;
            if (!_pixels.TryGetValue(address, out var pixels)) _pixels[address] = pixels = ready.Unpack();
            return pixels is null ? null : new MediaSpan(new RichImage(text, ready.Width, ready.Height, pixels) { Key = found.Media.Reference });
        }

        private string PrefixOf(LinkInline image) =>
            image.Url is { } address && media.TryGetValue(address, out var found) && found.Media.Kind == ContentMediaKind.Video ? VideoPrefix : ImagePrefix;

        private RichBlock Count(RichBlock block)
        {
            _blocks++;
            return block;
        }

        private static int StartOf(ListBlock list) =>
            list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : 1;

        private RichBlock TableOf(Table table)
        {
            var rows = table.OfType<TableRow>().ToList();
            if (rows.Count > MaxTableRows || rows.Any(r => r.Count > MaxTableColumns))
                return new RichCode(markdown.Substring(table.Span.Start, table.Span.Length).TrimEnd());

            var cells = rows.Select(row => (IReadOnlyList<IReadOnlyList<RichSpan>>)[.. row.OfType<TableCell>().Select(CellOf)]).ToList();
            return new RichTable(cells, rows.Count > 0 && rows[0].IsHeader);
        }

        private List<RichSpan> CellOf(TableCell cell)
        {
            var spans = new List<RichSpan>();
            foreach (var leaf in cell.OfType<LeafBlock>())
            {
                if (spans.Count > 0) spans.Add(new RichLineBreak());
                if (leaf.Inline is { } inline) spans.AddRange(Spans(inline));
            }

            return spans;
        }

        private static List<RichSpan> Flatten(List<RichBlock> blocks)
        {
            var spans = new List<RichSpan>();
            foreach (var block in blocks)
            {
                if (spans.Count > 0) spans.Add(new RichLineBreak());
                spans.AddRange(block switch
                {
                    RichParagraph p => p.Spans,
                    RichHeading h => h.Spans,
                    RichCode c => [new RichTextSpan(c.Text, RichStyle.Code)],
                    _ => [],
                });
            }

            return spans;
        }

        private List<RichSpan> Spans(ContainerInline? container, bool showsMedia = false)
        {
            var spans = new List<RichSpan>();
            if (container is not null) Add(spans, container, showsMedia);
            return [.. spans.Select(Cleaned).Where(span => span is not RichTextSpan { Text.Length: 0 })];
        }

        // 整篇原文先整理過了，但是 &#x202E; 這種寫法要等 Markdown 解開才變成真正的字元，所以解開之後再整理一次。
        // 相鄰的文字併好才整理，不然一次寫一個組合符號就躲得過數量的上限
        private static RichSpan Cleaned(RichSpan span) => span is RichTextSpan text ? text with { Text = DisplayText.CleanFragment(text.Text) } : span;

        // 不用遞迴：沒有關起來的 [ 會一層包一層，有人故意送幾千個時會把堆疊用完，整個程式跟著結束
        private void Add(List<RichSpan> spans, ContainerInline container, bool showsMedia)
        {
            var (next, style) = (container.FirstChild, RichStyle.None);

            // 進到裡面那一層之前，記下外面做到哪裡
            var outside = new Stack<(Inline? Next, RichStyle Style)>();
            while (next is not null || outside.Count > 0)
            {
                if (next is not { } inline)
                {
                    (next, style) = outside.Pop();
                    continue;
                }

                next = inline.NextSibling;
                switch (inline)
                {
                    case LiteralInline literal:
                        AddText(spans, literal.Content.ToString(), style);
                        break;
                    case CodeInline code:
                        AddText(spans, code.Content, style | RichStyle.Code);
                        break;
                    case LineBreakInline:
                        spans.Add(new RichLineBreak());
                        break;
                    case HtmlEntityInline entity:
                        AddText(spans, entity.Transcoded.ToString(), style);
                        break;
                    case HtmlInline html:
                        AddText(spans, html.Tag, style);
                        break;
                    case AutolinkInline auto:
                        AddLink(spans, auto.Url, auto.IsEmail ? null : auto.Url, style);
                        break;
                    case LinkInline { IsImage: true } image when showsMedia && Shown(image) is { } shown:
                        spans.Add(shown);
                        break;
                    // 縮圖外面包著連到原圖的連結，按了放大就好
                    case LinkInline { FirstChild: LinkInline { IsImage: true, NextSibling: null } thumbnail } when showsMedia && Shown(thumbnail) is { } shown:
                        spans.Add(shown);
                        break;
                    case LinkInline { IsImage: true } image:
                        AddLink(spans, PrefixOf(image) + TextOf(image), image.Url, style);
                        break;
                    case LinkInline link:
                        AddLink(spans, TextOf(link), link.Url, style);
                        break;
                    case ContainerInline inside:
                        // 沒有配對的 [ 和 ![，Markdig 留給畫的人自己寫出來
                        if (inside is DelimiterInline unmatched) AddText(spans, unmatched.ToLiteral(), style);
                        outside.Push((next, style));
                        next = inside.FirstChild;
                        if (inside is EmphasisInline emphasis) style |= StyleOf(emphasis);
                        break;
                }
            }
        }

        private static RichStyle StyleOf(EmphasisInline emphasis) => (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
        {
            ('~', 2) => RichStyle.Strikethrough,
            ('*' or '_', 1) => RichStyle.Italic,
            ('*' or '_', _) => RichStyle.Bold,
            _ => RichStyle.None,
        };

        private void AddLink(List<RichSpan> spans, string text, string? target, RichStyle style)
        {
            // 看不見的字元留著的話，LinkCheck 認不出文字寫的是網址，打開別的網站之前就不會先問
            text = DisplayText.CleanFragment(text);
            if (string.IsNullOrWhiteSpace(text)) text = DisplayText.CleanFragment(target ?? "");
            if (_links < RichLinks.MaxLinks && RichLinks.TryCreate(target, out var link))
            {
                spans.Add(new RichLink(text, link));
                _links++;
                return;
            }

            AddText(spans, text, style);
        }

        private static void AddText(List<RichSpan> spans, string text, RichStyle style)
        {
            if (text.Length == 0) return;

            // 相鄰同樣式的文字併成一段，畫面上少建一些物件
            if (spans.Count > 0 && spans[^1] is RichTextSpan last && last.Style == style)
                spans[^1] = last with { Text = last.Text + text };
            else
                spans.Add(new RichTextSpan(text, style));
        }

        // 連結裡的字只取文字，樣式不留
        private static string TextOf(ContainerInline container)
        {
            var text = new StringBuilder();
            foreach (var inline in container.Descendants<Inline>())
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        text.Append(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        text.Append(code.Content);
                        break;
                    case HtmlEntityInline entity:
                        text.Append(entity.Transcoded.ToString());
                        break;
                    case LineBreakInline:
                        text.Append(' ');
                        break;
                }
            }

            return text.ToString();
        }
    }
}
