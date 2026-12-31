using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using DeskKit.Core.Text;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.Tests;

public sealed partial class NotificationsViewTests
{
    private static readonly byte[] Chart = ReadChart();
    private static readonly byte[] Clip = [.. Enumerable.Range(0, 300_000).Select(i => (byte)i)];
    private static readonly byte[] Sheet = [.. "假的報表"u8];

    private static readonly MessageContent WithMedia = new("畫面如下：\n\n![登入畫面](/a.png)\n\n操作過程：\n\n![操作](/v.mp4)\n\n不見了：\n\n![錯誤](https://example.com/gone.png)", ContentFormat.Markdown)
    {
        Media = [new("/a.png", "chart", "登入.png", ContentMediaKind.Image), new("/v.mp4", "clip", "操作過程.mp4", ContentMediaKind.Video), new("https://example.com/gone.png", "gone", "", ContentMediaKind.Image)],
        Attachments =
        [
            new("報表.xlsx", Sheet.Length) { Reference = "sheet" }, new("登入.png", Chart.Length) { Reference = "chart" }, new("另一張.png", null) { Reference = "other" },
            new("舊的.txt", 10) { Checksum = new ContentChecksum("MD5", "9e107d9d372bb6826bd81d3542a419d6") },
        ],
    };

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _loaded = [];

    // 不是 null 的話，下載要等測試放行
    private TaskCompletionSource? _hold;

    private static byte[] ReadChart()
    {
        using var stream = typeof(DeskNotifier.Samples.DemoPlugin).Assembly.GetManifestResourceStream("chart.png")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    // 圖片的控制項是 DeskKit 內部的類別，用名稱找
    private static List<Control> PicturesIn(Visual root) => [.. root.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "RichPicture")];

    private static Control VideoIn(Visual root) => root.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "RichVideoBox");

    private static MediaView MediaOf(MainWindow window) => window.GetVisualDescendants().OfType<MediaView>().Single();

    // 切換時舊的還在滑出去，最後面的才是現在這一頁
    private static MediaSlide SlideOf(MainWindow window) => MediaOf(window).GetVisualDescendants().OfType<MediaSlide>().Last();

    private static Image ShownIn(MainWindow window) => SlideOf(window).FindControl<Image>("Shown")!;

    private static bool HasPicture(MainWindow window) => MediaOf(window).IsEffectivelyVisible && ShownIn(window).Source is not null;

    private static string ProblemOf(MainWindow window) => SlideOf(window).FindControl<TextBlock>("ProblemText")!.Text ?? "";

    private static List<string?> CardTexts(MainWindow window) =>
        [.. SlideOf(window).FindControl<StackPanel>("Card")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0).Select(t => t.Text)];

    private static List<Button> DownloadButtons(MainWindow window) => [.. ReadingOf(window).GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("download") && b.IsEffectivelyVisible)];

    private static List<string?> AttachmentTexts(MainWindow window) =>
        [.. ReadingOf(window).FindControl<StackPanel>("Attachments")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0).Select(t => t.Text)];

    // 附件在最下面，要捲下去才按得到
    private static void ScrollAndClick(MainWindow window, Control control)
    {
        control.BringIntoView();
        window.UpdateLayout();
        Click(window, control);
    }

    private Desk OpenWithFiles()
    {
        var plugins = new PluginFolder();
        plugins.Add("Files", () => new FakePlugin
        {
            Info = Demo,
            File = async (reference, _, to, ct) =>
            {
                _loaded.Enqueue(reference);
                if (_hold is { } hold) await hold.Task.WaitAsync(ct);
                var file = reference switch { "chart" or "other" => Chart, "clip" => Clip, "sheet" => Sheet, _ => null };
                if (file is null) return false;
                await to.WriteAsync(file, ct);
                return true;
            },
        });
        return Open(plugins);
    }

    private async Task<ReadingView> ReadAsync(Desk desk, bool waitsForImages = true)
    {
        PublishContent(desk, "1", "同事 A", WithMedia);
        await HeadlessApp.Until(() => Titles(desk.Window).Count == 1, "清單沒有那一則");
        Click(desk.Window, Item(desk.Window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.HasAttachments == true, "內文沒有讀出來");
        if (waitsForImages) await HeadlessApp.Until(() => PicturesIn(desk.Window).Count == 1 && BodyTexts(ReadingOf(desk.Window)).Contains("圖片：錯誤"), "圖片沒有出現");
        desk.Window.UpdateLayout();
        return ReadingOf(desk.Window);
    }

    [Fact]
    public Task Images_AreLoadedAfterTheText_AndTheMissingOneBecomesALink() => HeadlessApp.RunAsync(async () =>
    {
        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var desk = OpenWithFiles();

        var reading = await ReadAsync(desk, waitsForImages: false);
        Assert.Equal(["畫面如下：", "圖片載入中…", "操作過程：", "不見了：", "圖片載入中…"], BodyTexts(reading));
        _hold.SetResult();
        await HeadlessApp.Until(() => PicturesIn(desk.Window).Count == 1 && !BodyTexts(reading).Contains("圖片載入中…"), "圖片沒有出現");

        Assert.Equal(["畫面如下：", "操作過程：", "不見了：", "圖片：錯誤"], BodyTexts(reading));
        Assert.Equal(["RichParagraph", "RichImage", "RichParagraph", "RichVideo", "RichParagraph", "RichParagraph"], ListOf(desk).Reading!.Blocks!.Select(b => b.GetType().Name));

        // 影片和附件要按了才下載
        Assert.Equal(["chart", "gone"], _loaded.Order());
    });

    // 圖片不存在電腦上，但是回上一則不用再等
    [Fact]
    public Task ImagesSeenBefore_ComeFromMemory_AndNothingIsWritten() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        await ReadAsync(desk);
        var before = Directory.GetFiles(Data, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length >= Chart.Length / 2 && !f.Contains("logs", StringComparison.Ordinal)).ToList();

        ListOf(desk).CloseReading();
        ListOf(desk).Read("demo", "1", () => { });
        await HeadlessApp.Until(() => PicturesIn(desk.Window).Count == 1, "圖片沒有出現");

        Assert.Equal(1, _loaded.Count(r => r == "chart"));
        Assert.DoesNotContain(before, f => f.Contains("images", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(Data, "images")));
    });

    [Fact]
    public Task ClosingTheItem_StopsLoadingItsImages() => HeadlessApp.RunAsync(async () =>
    {
        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var desk = OpenWithFiles();
        await ReadAsync(desk, waitsForImages: false);
        await HeadlessApp.Until(() => _loaded.Count == 2, "沒有開始下載");

        ListOf(desk).CloseReading();

        // 上一次的停掉了，再打開才會重新下載，不會等在後面
        ListOf(desk).Read("demo", "1", () => { });
        await HeadlessApp.Until(() => _loaded.Count == 4, "舊的下載佔著位置");
        _hold.SetResult();
        await HeadlessApp.Until(() => PicturesIn(desk.Window).Count == 1, "圖片沒有出現");
    });

    public static TheoryData<string> WaysToCloseTheViewer => ["Esc", "叉叉", "空白", "側鍵"];

    [Theory]
    [MemberData(nameof(WaysToCloseTheViewer))]
    public Task Viewer_CoversTheWindow_AndClosingReturnsToTheText(string way) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        var picture = PicturesIn(window).Single();
        TabTo(window, picture);

        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => HasPicture(window) && Focused(window) is Button, "圖片沒有放大");
        var shown = ShownIn(window);
        window.UpdateLayout();

        // 蓋住選單和內容，圖片放得下就照原本的大小
        var view = MediaOf(window);
        Assert.Equal((window.ClientSize.Width, 0), (view.Bounds.Width, view.TranslatePoint(default, window)!.Value.X));
        Assert.InRange(shown.Bounds.Width, 300, 640);

        switch (way)
        {
            case "Esc":
                Press(window, PhysicalKey.Escape);
                break;
            case "叉叉":
                Click(window, view.FindControl<Button>("CloseButton")!);
                break;
            case "空白":
                window.MouseDown(new Point(6, window.ClientSize.Height - 6), MouseButton.Left);
                window.MouseUp(new Point(6, window.ClientSize.Height - 6), MouseButton.Left);
                break;
            default:
                var center = CenterOf(window, shown);
                window.MouseDown(center, MouseButton.XButton1);
                window.MouseUp(center, MouseButton.XButton1);
                break;
        }

        await HeadlessApp.Until(() => !MediaOf(window).IsEffectivelyVisible, "放大的圖片沒有關掉");
        Assert.NotNull(ListOf(desk).Reading);
        Assert.Same(picture, Focused(window));
        Assert.Null(shown.Source);
    });

    // 內文的和附件的分開，附件不會混進來
    [Fact]
    public Task Viewer_OpenedFromTheText_GoesThroughTheTextOnly() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        Click(window, PicturesIn(window).Single());
        var view = MediaOf(window);
        var viewer = ListOf(desk).Reading!.Viewer!;
        await HeadlessApp.Until(() => HasPicture(window), "圖片沒有放大");
        window.UpdateLayout();
        Assert.Equal(("1 / 3", false, true), (viewer.Position, view.FindControl<Button>("PreviousButton")!.IsEffectivelyVisible, view.FindControl<Button>("NextButton")!.IsEffectivelyVisible));
        Assert.Equal(new Size(64, 128), view.FindControl<Button>("NextButton")!.Bounds.Size);

        // 同一個檔案也列在附件時就知道多大，讀取中才寫得出百分比
        Assert.Equal(("登入.png", ListOf(desk).Reading!.Attachments[1].Size), (viewer.Current.Name, viewer.Current.Size));

        Click(window, view.FindControl<Button>("NextButton")!);
        await HeadlessApp.Until(() => _players[0].IsPlaying, "影片沒有播放");
        Assert.Equal(("2 / 3", false), (viewer.Position, HasPicture(window)));
        Assert.Equal(Clip, _players[0].Played);
        Assert.Contains(view.GetVisualDescendants(), v => v == _players[0].View);

        Press(window, PhysicalKey.ArrowRight);
        await HeadlessApp.Until(() => ProblemOf(window).StartsWith("這張圖片沒有辦法顯示", StringComparison.Ordinal), "沒有說不能顯示");
        Assert.True(_players[0].IsDisposed);

        // 到底了就停，焦點不會跑掉
        Press(window, PhysicalKey.ArrowRight);
        Assert.Equal("3 / 3", viewer.Position);
        Assert.False(view.FindControl<Button>("NextButton")!.IsEffectivelyVisible);
        Press(window, PhysicalKey.ArrowLeft);
        Assert.Equal("2 / 3", viewer.Position);
    });

    // 每一種附件都能放大看，不能直接看的顯示檔案的資訊。第幾個和清單上的一樣
    [Fact]
    public Task Viewer_OpenedFromAnAttachment_GoesThroughTheAttachments() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);

        ScrollAndClick(window, ReadingButton(window, "報表.xlsx"));
        await HeadlessApp.Until(() => MediaOf(window).IsEffectivelyVisible, "附件沒有放大");
        window.UpdateLayout();
        var viewer = ListOf(desk).Reading!.Viewer!;
        Assert.Equal("1 / 4", viewer.Position);
        Assert.Equal(["XLSX", "報表.xlsx", "1 KB"], CardTexts(window));

        // 按檔案的資訊不會關掉。下載完資訊不變
        Click(window, SlideOf(window).FindControl<StackPanel>("Card")!);
        Assert.True(MediaOf(window).IsEffectivelyVisible);
        var path = Path.Combine(Data, "報表.xlsx");
        ListOf(desk).SavePicker = new FakeSavePicker(path);
        Click(window, MediaOf(window).FindControl<Button>("DownloadButton")!);
        await HeadlessApp.Until(() => File.Exists(path) && !viewer.Current.IsDownloading, "沒有下載完");
        window.UpdateLayout();
        Assert.Equal(Sheet, await File.ReadAllBytesAsync(path));
        Assert.Equal(["XLSX", "報表.xlsx", "1 KB"], CardTexts(window));
        Assert.DoesNotContain("problem", Assert.Single(MediaOf(window).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "已下載" && t.IsEffectivelyVisible).Classes);

        Press(window, PhysicalKey.ArrowRight);
        await HeadlessApp.Until(() => HasPicture(window), "附件的圖片沒有出現");
        Assert.Equal(("2 / 4", "登入.png"), (viewer.Position, AutomationProperties.GetName(ShownIn(window))));

        // 以前收到的沒有代號，看得到資訊，不能下載
        Press(window, PhysicalKey.ArrowRight);
        Press(window, PhysicalKey.ArrowRight);
        window.UpdateLayout();
        Assert.Equal(["TXT", "舊的.txt", "1 KB", "MD5 9e107d9d…19d6"], CardTexts(window));
        Assert.False(MediaOf(window).FindControl<Button>("DownloadButton")!.IsEffectivelyVisible);
    });

    // 使用者 2027-01-01 決定：放大時檔名固定在左上角。很長的不能把右邊的按鈕擠出去
    [Fact]
    public Task Viewer_ShowsTheFileName_InTheTopLeft_ForEveryKindOfFile() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        window.Width = window.MinWidth;
        string[] names = ["報表.xlsx", new string('長', 150) + ".png", "操作過程.mp4"];
        PublishContent(desk, "1", "同事 A", new MessageContent("報表", ContentFormat.PlainText)
        {
            Attachments = [new(names[0], Sheet.Length) { Reference = "sheet" }, new(names[1], Chart.Length) { Reference = "chart" }, new(names[2], Clip.Length) { Reference = "clip" }],
        });
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.HasAttachments == true, "內文沒有讀出來");
        window.UpdateLayout();
        ScrollAndClick(window, ReadingButton(window, names[0]));
        await HeadlessApp.Until(() => MediaOf(window).IsEffectivelyVisible, "附件沒有放大");
        var shown = MediaOf(window).FindControl<TextBlock>("FileName")!;
        var download = MediaOf(window).FindControl<Button>("DownloadButton")!;

        foreach (var name in names)
        {
            window.UpdateLayout();
            Assert.Equal((name, name), (shown.Text, ToolTip.GetTip(shown)));
            var left = shown.TranslatePoint(default, window)!.Value.X;
            Assert.InRange(left, 0, 32);
            Assert.True(left + shown.Bounds.Width <= download.TranslatePoint(default, window)!.Value.X, $"{name}：檔名蓋到下載的按鈕");
            Assert.True(MediaOf(window).FindControl<Button>("CloseButton")!.TranslatePoint(default, window)!.Value.X < window.Width - 32, $"{name}：關閉的按鈕被擠出去");
            Assert.Equal(CenterOf(window, download).Y, CenterOf(window, shown).Y, 2.0);
            if (name != names[^1]) Press(window, PhysicalKey.ArrowRight);
        }

        // 按檔名不會關掉
        Click(window, shown);
        Assert.True(MediaOf(window).IsEffectivelyVisible);
    });

    // 讀取的時候要看得到圖示，不能只有一片黑
    [Fact]
    public Task Viewer_ShowsALoadingRing_UntilThereIsSomethingToSee() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _players[0].Hold = new TaskCompletionSource();

        ScrollAndClick(window, VideoIn(window));
        await HeadlessApp.Until(() => IsLoading() && _loaded.Contains("clip"), "沒有顯示讀取中");
        Assert.Equal("讀取中…", LoadingText());

        // 下載完了，播放元件還在準備，圖示要繼續轉，元件放在看不到的地方
        _hold.SetResult();
        await HeadlessApp.Until(() => _players[0].Played is not null, "影片沒有交給播放元件");
        window.UpdateLayout();
        Assert.True(IsLoading());
        Assert.True(_players[0].View.TranslatePoint(default, window)!.Value.X < -1000);
        Assert.False(_players[0].IsPlaying);

        _players[0].Hold!.SetResult();
        await HeadlessApp.Until(() => _players[0].IsPlaying, "影片沒有播放");
        window.UpdateLayout();
        Assert.False(IsLoading());
        Assert.True(_players[0].View.TranslatePoint(default, window)!.Value.X >= 0);

        // 離開時播放元件會先不見，要有第一格畫面跟著滑出去
        Assert.NotNull(SlideOf(window).FindControl<Image>("FirstFrame")!.Source);

        // 切走再切回來，影片不用再下載，但是播放元件要重新準備
        _players.Add(new FakeVideoPlayer { Hold = new TaskCompletionSource() });
        Press(window, PhysicalKey.ArrowRight);
        Press(window, PhysicalKey.ArrowLeft);
        await HeadlessApp.Until(() => _players[1].Played is not null, "影片沒有再交給播放元件");
        window.UpdateLayout();
        Assert.True(IsLoading());
        _players[1].Hold!.SetResult();
        await HeadlessApp.Until(() => _players[1].IsPlaying && !IsLoading(), "影片沒有再播放");

        bool IsLoading() => MediaOf(window).IsEffectivelyVisible && SlideOf(window).FindControl<StackPanel>("Loading")!.IsEffectivelyVisible;
        string? LoadingText() => SlideOf(window).FindControl<StackPanel>("Loading")!.GetVisualDescendants().OfType<TextBlock>().Single().Text;
    });

    [Fact]
    public Task Viewer_SlidesTheOldPageOut_WhileTheNewOneComesIn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        window.Classes.Add("motion");
        ScrollAndClick(window, ReadingButton(window, "登入.png"));
        await HeadlessApp.Until(() => HasPicture(window), "附件沒有放大");
        var old = SlideOf(window);

        // 下一張已經先讀好了，切過去馬上有圖片
        await HeadlessApp.Until(() => _loaded.Contains("other"), "下一張沒有先讀");
        await HeadlessApp.Until(() => ListOf(desk).Reading!.Viewer is { } v && v.Current.Image is not null && !IsReading(v), "下一張沒有讀好");
        ListOf(desk).Reading!.Viewer!.NextCommand.Execute(null);

        var slides = MediaOf(window).GetVisualDescendants().OfType<MediaSlide>().ToList();
        Assert.Equal(2, slides.Count);
        Assert.Same(old, slides[0]);
        Assert.True(HasPicture(window));
        Assert.NotNull(old.FindControl<Image>("Shown")!.Source);
        await HeadlessApp.Until(() => Tick() && MediaOf(window).GetVisualDescendants().OfType<MediaSlide>().Count() == 1, "舊的沒有拿掉");
        await HeadlessApp.Until(() => Tick() && SlideOf(window).TranslatePoint(default, window)!.Value.X >= 0 && SlideOf(window).RenderTransform!.Value.M31 == 0, "新的沒有滑到定位");

        static bool Tick()
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return true;
        }

        // 等背景把下一張解開
        static bool IsReading(MediaViewerViewModel viewer) => viewer.NextImageIsMissing;
    });

    [Fact]
    public Task Viewer_TabStaysInside_AndThereIsNoWebPageButton() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        Click(window, PicturesIn(window).Single());
        await HeadlessApp.Until(() => HasPicture(window), "圖片沒有放大");

        for (var i = 0; i < 6; i++)
        {
            Press(window, PhysicalKey.Tab);
            Assert.True(((Visual)Focused(window)!).FindAncestorOfType<MediaView>() is not null, $"第 {i + 1} 次 Tab 跑到圖片後面的 {Focused(window)}");
        }

        // 按圖片本身不會關掉
        Click(window, ShownIn(window));
        Assert.True(MediaOf(window).IsEffectivelyVisible);
        Assert.Equal(["下載", "關閉", "下一個"], MediaOf(window).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(AutomationProperties.GetName));
    });

    [Fact]
    public Task Viewer_DownloadsTheOriginalFile() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        var path = Path.Combine(Data, "存到這裡.png");
        var picker = new FakeSavePicker(path);
        ListOf(desk).SavePicker = picker;
        Click(window, PicturesIn(window).Single());
        await HeadlessApp.Until(() => HasPicture(window), "圖片沒有放大");

        Click(window, MediaOf(window).FindControl<Button>("DownloadButton")!);
        await HeadlessApp.Until(() => File.Exists(path), "沒有存檔");

        Assert.Equal(["登入.png"], picker.Suggested);
        Assert.Equal(Chart, await File.ReadAllBytesAsync(path));
    });

    [Fact]
    public Task Video_OpensFromTheText_AndSaysWhenItCannotBePlayed() => HeadlessApp.RunAsync(async () =>
    {
        _players[0].CanPlay = false;
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);

        ScrollAndClick(window, VideoIn(window));
        await HeadlessApp.Until(() => ProblemOf(window) == "這部影片在這裡播不了，請下載之後再看", "沒有說播不了");
        Assert.True(_players[0].IsDisposed);
        Press(window, PhysicalKey.Escape);
        await HeadlessApp.Until(() => !MediaOf(window).IsEffectivelyVisible, "沒有關掉");

        _players.Add(new FakeVideoPlayer());
        ScrollAndClick(window, VideoIn(window));
        await HeadlessApp.Until(() => _players[1].Played is not null, "影片沒有播放");

        // 焦點在播放元件裡時，按鍵由元件轉過來
        _players[1].PressEscape();
        await HeadlessApp.Until(() => !MediaOf(window).IsEffectivelyVisible, "沒有關掉");
        Assert.True(_players[1].IsDisposed);
    });

    // 放大的時候按了別則的系統通知
    [Fact]
    public Task Viewer_ClosesWhenAnotherItemIsOpened() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        PublishContent(desk, "2", "同事 B", Report);
        Click(window, PicturesIn(window).Single());
        await HeadlessApp.Until(() => MediaOf(window).IsEffectivelyVisible, "圖片沒有放大");

        ListOf(desk).Read("demo", "2", () => { });
        await HeadlessApp.Until(() => ListOf(desk).Reading?.ItemId == "2", "沒有換到另一則");
        window.UpdateLayout();

        Assert.False(MediaOf(window).IsEffectivelyVisible);
    });

    [Fact]
    public Task Viewer_FadesInAndOut_WhenAnimationsAreOn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        var root = MediaOf(window).FindControl<Grid>("Root")!;
        Assert.Null(root.Transitions);
        window.Classes.Add("motion");

        Click(window, PicturesIn(window).Single());
        Assert.Equal(["Opacity", "RenderTransform"], root.Transitions!.OfType<Avalonia.Animation.TransitionBase>().Select(t => t.Property!.Name));
        await HeadlessApp.Until(() => Tick() && root.Opacity == 1, "沒有淡入");

        // 淡出跑完才藏起來，圖片跑完之前還在
        ListOf(desk).Reading!.Viewer!.CloseCommand.Execute(null);
        Assert.True(MediaOf(window).IsVisible);
        Assert.True(HasPicture(window));
        await HeadlessApp.Until(() => Tick() && !MediaOf(window).IsVisible, "沒有關掉");
        Assert.Empty(MediaOf(window).GetVisualDescendants().OfType<MediaSlide>());

        static bool Tick()
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return true;
        }
    });

    // 用系統自己的工具讀，才知道 macOS 認得
    private static string QuarantineOf(string path)
    {
        using var xattr = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/xattr", ["-p", "com.apple.quarantine", path]) { RedirectStandardOutput = true })!;
        return xattr.StandardOutput.ReadToEnd().Trim();
    }

    // 使用者 2027-01-01 決定：雜湊碼只顯示服務或信件本來就有的，下載完不自己算
    [Fact]
    public Task Attachments_CanBeDownloaded_AndOnlyShowTheChecksumsThatCameWithThem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        string[] texts = ["附件（4）", "報表.xlsx", "1 KB", "登入.png", "3 KB", "另一張.png", "舊的.txt", "1 KB", "MD5 9e107d9d…19d6"];
        Assert.Equal(texts, AttachmentTexts(window));

        // 以前收到的沒有代號，不能下載
        Assert.Equal(3, DownloadButtons(window).Count);

        var path = Path.Combine(Data, "報表.xlsx");
        await File.WriteAllTextAsync(path, "原本的");
        ListOf(desk).SavePicker = new FakeSavePicker(path);
        ScrollAndClick(window, DownloadButtons(window)[0]);
        await HeadlessApp.Until(() => !ListOf(desk).Reading!.Attachments[0].IsDownloading && new FileInfo(path).Length == Sheet.Length, "沒有下載完");
        window.UpdateLayout();

        Assert.Equal(Sheet, await File.ReadAllBytesAsync(path));
        Assert.Equal([.. texts[..3], "已下載", .. texts[3..]], AttachmentTexts(window));
        if (OperatingSystem.IsWindows()) Assert.Contains("ZoneId=3", await File.ReadAllTextAsync($"{path}:Zone.Identifier"), StringComparison.Ordinal);
        if (OperatingSystem.IsMacOS()) Assert.Matches("^0081;[0-9a-f]{8};Desk Notifier;[0-9A-F-]{36}$", QuarantineOf(path));
        Assert.Empty(Directory.GetFiles(Data, "*.part"));

        ScrollAndClick(window, ReadingOf(window).GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == "複製雜湊碼"));
        await HeadlessApp.Until(() => ReadingOf(window).GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("copied")), "看不出有複製到");
        Assert.Equal("9e107d9d372bb6826bd81d3542a419d6", await window.Clipboard!.TryGetTextAsync());
    });

    // 附上的 MD5 是寄信的程式寫的，對不上時要說，不能讓人以為比對過了
    [Fact]
    public Task DownloadedFile_IsComparedWithTheChecksumThatCameWithIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", new MessageContent("報表", ContentFormat.PlainText)
        {
            Attachments =
            [
                new("對的.xlsx", Sheet.Length) { Reference = "sheet", Checksum = new ContentChecksum("MD5", Convert.ToHexString(MD5.HashData(Sheet))) },
                new("錯的.mp4", Clip.Length) { Reference = "clip", Checksum = new ContentChecksum("MD5", "9e107d9d372bb6826bd81d3542a419d6") },
                new("不認得.png", Chart.Length) { Reference = "chart", Checksum = new ContentChecksum("CRC32", "9e107d9d") },
            ],
        });
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.HasAttachments == true, "內文沒有讀出來");
        window.UpdateLayout();
        var attachments = ListOf(desk).Reading!.Attachments;

        for (var i = 0; i < attachments.Count; i++)
        {
            ListOf(desk).SavePicker = new FakeSavePicker(Path.Combine(Data, attachments[i].Name));
            ScrollAndClick(window, DownloadButtons(window)[i]);
            await HeadlessApp.Until(() => File.Exists(Path.Combine(Data, attachments[i].Name)) && !attachments[i].IsDownloading, "沒有下載完");
        }

        window.UpdateLayout();
        Assert.Equal([("已下載", false), ("和附上的 MD5 不一樣，檔案可能不完整，或被換過了", true), ("已下載", false)], attachments.Select(a => (a.Status, a.StatusIsProblem)));
        var warning = Assert.Single(ReadingOf(window).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == attachments[1].Status);
        Assert.Contains("problem", warning.Classes);

        // 檔案還是存著，要不要用由使用者決定
        Assert.Equal(Clip, await File.ReadAllBytesAsync(Path.Combine(Data, "錯的.mp4")));
        ScrollAndClick(window, ReadingButton(window, "錯的.mp4"));
        await HeadlessApp.Until(() => MediaOf(window).IsEffectivelyVisible, "附件沒有放大");
        window.UpdateLayout();
        Assert.Contains("problem", Assert.Single(MediaOf(window).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == attachments[1].Status).Classes);

        // 離開再回來還看得到
        ListOf(desk).CloseReading();
        ListOf(desk).Read("demo", "1", () => { });
        await HeadlessApp.Until(() => ListOf(desk).Reading?.HasAttachments == true, "內文沒有讀出來");
        Assert.Equal((attachments[1].Status, true), (ListOf(desk).Reading!.Attachments[1].Status, ListOf(desk).Reading!.Attachments[1].StatusIsProblem));
    });

    [Fact]
    public Task CancelledOrFailedDownload_LeavesTheOldFileAlone() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = OpenWithFiles();
        var window = desk.Window;
        await ReadAsync(desk);
        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var path = Path.Combine(Data, "報表.xlsx");
        await File.WriteAllTextAsync(path, "原本的");
        ListOf(desk).SavePicker = new FakeSavePicker(path);
        var attachment = ListOf(desk).Reading!.Attachments[0];

        ScrollAndClick(window, DownloadButtons(window)[0]);
        await HeadlessApp.Until(() => attachment.IsDownloading && attachment.Status == "下載中…", "沒有開始下載");
        Assert.Equal("取消下載", AutomationProperties.GetName(DownloadButtons(window)[0]));
        ScrollAndClick(window, DownloadButtons(window)[0]);
        await HeadlessApp.Until(() => !attachment.IsDownloading, "沒有取消");
        Assert.Equal((null, 0), (attachment.Status, attachment.Checksums.Count));

        ListOf(desk).SavePicker = new FakeSavePicker(Path.Combine(Data, "沒有這個資料夾", "報表.xlsx"));
        _hold = null;
        ScrollAndClick(window, DownloadButtons(window)[0]);
        await HeadlessApp.Until(() => attachment.Status == "下載失敗：檔案存不進去，請確認空間和權限", "沒有說存不進去");

        Assert.Equal("原本的", await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(Data, "*.part"));
    });
}
