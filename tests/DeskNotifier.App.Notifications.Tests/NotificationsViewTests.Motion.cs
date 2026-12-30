using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.Views;

namespace DeskNotifier.App.Tests;

// 設計：docs/superpowers/specs/2026-12-29-smooth-look-design.md，換地方的過渡、底色的漸變、標題的筆畫
public sealed partial class NotificationsViewTests
{
    // 三則都是示範插件的，所以「所有通知」和「示範插件」的清單一模一樣。稍後提醒、已加星號、回收桶都是空的
    [Fact]
    public Task SwitchingPlaces_MovesTheWholeListIn_EveryTime() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        var (area, list) = (ListArea(window), window.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "List"));
        var isLaidOut = true;
        var shifts = RecordShifts(area, TranslateTransform.YProperty, onEach: () => isLaidOut &= list.IsArrangeValid);

        foreach (var place in new[] { "示範插件", "所有通知", "稍後提醒", "回收桶", "已加星號", "示範插件", "回收桶", "所有通知" })
        {
            shifts.Clear();
            Click(window, NavRow(window, place));
            HeadlessApp.PlayAnimationsUntil(() => shifts is [.., 0] && area.Opacity == 1);

            Assert.True(shifts is [> 0, ..], $"換到「{place}」，清單沒有從下面移上來：{string.Join("、", shifts)}");
            Assert.True(isLaidOut, $"換到「{place}」，清單還沒排好就開始動，列多的時候會掉格");
            Assert.Contains(place, Texts(area));
        }

        // 整個畫面已經在動，清單整份換掉時不用再淡入一次
        Assert.Null(list.RenderTransform);
    });

    [Fact]
    public Task SwitchingPlaces_DoesNotMove_WithoutMotion() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        foreach (var place in new[] { "示範插件", "稍後提醒", "回收桶", "所有通知" })
        {
            Click(window, NavRow(window, place));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.Null(ListArea(window).RenderTransform);
            Assert.Equal(1, ListArea(window).Opacity);
        }
    });

    // 使用者 2026-12-30 回報：滑鼠在通知之間移動時，圖示和勾選框互換會閃。原本很快掃過去的那幾則，圖示會整個不見再回來
    [Fact]
    public Task SweepingOverRows_LeavesTheIconsAlone() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        RunJobs(window);
        var icons = Three.Select(title => Item(window, title).GetVisualDescendants().OfType<Panel>().Single(p => p.Classes.Contains("badge"))).ToList();
        var checkboxes = Three.Select(title => SelectBox(window, title)).ToList();
        var points = Three.Select(title => CenterOf(window, Item(window, title))).Append(new Point(1, 1)).ToList();

        // 第一次滑過去要編譯程式，會慢很多，先走一趟
        Sweep();
        var (faintestIcon, strongestCheckbox) = (1.0, 0.0);
        foreach (var icon in icons) icon.PropertyChanged += (_, e) => { if (e.Property == Visual.OpacityProperty) faintestIcon = Math.Min(faintestIcon, icon.Opacity); };
        foreach (var checkbox in checkboxes) checkbox.PropertyChanged += (_, e) => { if (e.Property == Visual.OpacityProperty) strongestCheckbox = Math.Max(strongestCheckbox, checkbox.Opacity); };
        Sweep();

        // CI 很忙時，滑鼠還沒離開可能就等夠久而開始換了，所以不要求完全沒動
        Assert.True(faintestIcon > 0.5, $"掃過去的時候，圖示淡到只剩 {faintestIcon:0.00}");
        Assert.True(strongestCheckbox < 0.5, $"掃過去的時候，勾選框跳出來，濃度 {strongestCheckbox:0.00}");

        // 掃完再等動畫跑完。原本是滑鼠離開之後才開始淡掉
        void Sweep()
        {
            foreach (var point in points) window.MouseMove(point);
            var frames = 0;
            HeadlessApp.PlayAnimationsUntil(() => ++frames > 30);
        }
    });

    // 停一下才換，慢慢換，兩個一起
    [Fact]
    public Task IconAndCheckbox_WaitBeforeSwapping_AndFadeTogether() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        RunJobs(window);

        var icon = Item(window, "同事 B").GetVisualDescendants().OfType<Panel>().Single(p => p.Classes.Contains("badge"));
        var checkbox = SelectBox(window, "同事 B");
        var (first, second) = (Fade(icon), Fade(checkbox));
        Assert.Equal((first.Delay, first.Duration), (second.Delay, second.Duration));
        Assert.True(first.Delay >= TimeSpan.FromMilliseconds(100), $"只等 {first.Delay.TotalMilliseconds} ms 就換");
        Assert.True(first.Duration >= TimeSpan.FromMilliseconds(200), $"只花 {first.Duration.TotalMilliseconds} ms 換完");

        // 停在上面照樣會換完，中間一直看得到其中一個
        var faintest = 2.0;
        foreach (var control in new Control[] { icon, checkbox })
            control.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.OpacityProperty) faintest = Math.Min(faintest, Math.Max(icon.Opacity, checkbox.Opacity));
            };
        Hover(window, Item(window, "同事 B"));
        HeadlessApp.PlayAnimationsUntil(() => (icon.Opacity, checkbox.Opacity) == (0, 1));
        Assert.True(faintest >= 0.4, $"換到一半兩個都快看不到，只剩 {faintest:0.00}");

        window.MouseMove(new Point(1, 1));
        HeadlessApp.PlayAnimationsUntil(() => (icon.Opacity, checkbox.Opacity) == (1, 0));

        static FadeTransition Fade(Control control) =>
            Assert.Single(control.Transitions!.OfType<FadeTransition>(), t => t.Property == Visual.OpacityProperty);
    });

    // 圖示還沒換成勾選框時，按那個位置就勾得起來，不用等動畫
    [Fact]
    public Task Checkbox_CanBeClicked_BeforeItShows() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        RunJobs(window);

        Click(window, SelectBox(window, "同事 B"));

        Assert.Equal(["同事 B"], Selected(desk));
        Assert.False(ListOf(desk).IsReading);
    });

    // 從「設定」回來時整頁已經從下面移上來，清單再移一次的話會晃兩下
    [Fact]
    public Task ComingBackFromSettings_MovesOnlyOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, NavRow(window, "設定"));
        window.Classes.Add("motion");
        var page = ListArea(window).GetVisualAncestors().OfType<Panel>().Single(p => Entrance.GetKind(p) == EntranceKind.Up);
        var (pageShifts, listShifts) = (RecordShifts(page, TranslateTransform.YProperty), RecordShifts(ListArea(window), TranslateTransform.YProperty));

        Click(window, NavRow(window, "回收桶"));

        HeadlessApp.PlayAnimationsUntil(() => pageShifts is [> 0, .., 0]);
        Assert.Empty(listShifts);
    });

    // 閱讀畫面開著時點左側選單，回到那裡的清單，和從清單換過去一樣
    [Fact]
    public Task SwitchingPlaces_WhileReading_MovesTheListIn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");
        window.Classes.Add("motion");
        var (shifts, sideways) = (RecordShifts(ListArea(window), TranslateTransform.YProperty), RecordShifts(ListArea(window)));

        Click(window, NavRow(window, "示範插件"));

        HeadlessApp.PlayAnimationsUntil(() => shifts is [> 0, .., 0]);
        Assert.False(ListOf(desk).IsReading);
        Assert.All(sideways, x => Assert.Equal(0, x));
    });

    // 點一則是進到下一層：閱讀畫面從右邊進來，返回時清單從左邊回來
    [Fact]
    public Task OpeningAndGoingBack_SlideLikeALevel() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        var reading = window.GetVisualDescendants().OfType<ReadingView>().Single();
        var (readingShifts, listShifts) = (RecordShifts(reading), RecordShifts(ListArea(window)));

        await OpenReadingAsync(desk, "同事 A");
        HeadlessApp.PlayAnimationsUntil(() => readingShifts is [> 0, .., 0] && reading.Opacity == 1);
        Assert.Empty(listShifts);

        readingShifts.Clear();
        Press(window, PhysicalKey.Escape);
        HeadlessApp.PlayAnimationsUntil(() => listShifts is [< 0, .., 0] && ListArea(window).Opacity == 1);
        Assert.Empty(readingShifts);
        Assert.Equal(Three, Titles(window));
    });

    [Fact]
    public Task OpeningAndGoingBack_DoNotMove_WithoutMotion() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        await OpenReadingAsync(desk, "同事 A");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Null(ReadingOf(window).RenderTransform);

        Press(window, PhysicalKey.Escape);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Null(ListArea(window).RenderTransform);
        Assert.Equal((1, 1), (ListArea(window).Opacity, window.GetVisualDescendants().OfType<ReadingView>().Single().Opacity));
    });

    // 點系統通知時人在「設定」：整頁已經從下面移上來，閱讀畫面不再從右邊滑一次
    [Fact]
    public Task OpeningFromAnotherPage_MovesOnlyOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, NavRow(window, "設定"));
        window.Classes.Add("motion");
        var reading = window.GetVisualDescendants().OfType<ReadingView>().Single();
        var page = ListArea(window).GetVisualAncestors().OfType<Panel>().Single(p => Entrance.GetKind(p) == EntranceKind.Up);
        var (pageShifts, readingShifts) = (RecordShifts(page, TranslateTransform.YProperty), RecordShifts(reading));

        window.ViewModel.ShowItem("demo", "1");
        HeadlessApp.PlayAnimationsUntil(() => pageShifts is [> 0, .., 0]);
        Assert.Equal("同事 A", ListOf(desk).Reading?.Title);
        Assert.Empty(readingShifts);

        // 已經在看通知時點另一則，閱讀畫面自己滑進來
        window.ViewModel.ShowItem("demo", "2");
        HeadlessApp.PlayAnimationsUntil(() => readingShifts is [> 0, .., 0]);
    });

    // 清單先捲回原本的位置再開始動，不會動到一半跳一下
    [Fact]
    public Task GoingBack_IsAlreadyScrolledBack_WhenItStartsToMove() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(inbox: 80, trash: 0, body: "內容");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => Items(window).Any(), "清單沒有準備好");
        var list = ListViewer(window);
        list.Offset = new Vector(0, 1500);
        window.UpdateLayout();
        var offset = list.Offset;
        window.Classes.Add("motion");
        var seen = new List<(double Offset, bool IsLaidOut)>();
        var shifts = RecordShifts(ListArea(window), onEach: () => seen.Add((list.Offset.Y, list.IsArrangeValid)));

        Click(window, Items(window).First(IsInView));
        await HeadlessApp.Until(() => ListOf(desk).IsReading, "沒有打開閱讀畫面");
        Press(window, PhysicalKey.Escape);

        HeadlessApp.PlayAnimationsUntil(() => shifts is [< 0, .., 0]);
        Assert.All(seen, s => Assert.Equal((offset.Y, true), s));
    });

    [Fact]
    public Task RenamingThePlugin_DoesNotMoveTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, NavRow(window, "示範插件"));
        window.Classes.Add("motion");
        var shifts = RecordShifts(ListArea(window), TranslateTransform.YProperty);

        var demo = desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), "示範插件二"));

        await HeadlessApp.Until(() => Texts(ListArea(window)).Contains("示範插件二"), "改了名稱，標題沒有跟著變");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.Empty(shifts);
    });

    // DeskKit 的測試看不到主程式自己寫的漸變。用 Avalonia 的 BrushTransition 的話，深色主題會先變成一大塊亮灰色
    [Fact]
    public Task EveryBackgroundTransition_IsTheOneWithoutAFlash() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        window.UpdateLayout();

        var fading = window.GetVisualDescendants().OfType<TemplatedControl>()
            .SelectMany(c => (c.Transitions ?? []).OfType<TransitionBase>().Where(t => t.Property == TemplatedControl.BackgroundProperty).Select(t => (Control: c, Transition: t))).ToList();

        Assert.Contains(fading, f => f.Control == ActionButton(window, "同事 A", "刪除"));
        Assert.All(fading, f => Assert.IsType<BackgroundTransition>(f.Transition));
    });

    // 粗體字用 TextBlock 的話，125% 縮放時有的字每一筆會變細，看起來像缺了像素
    [Fact]
    public Task BoldTexts_AreDrawnWithEvenStrokes_OnEveryPage() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var page in new[] { "所有通知", "插件", "設定" })
        {
            Click(window, NavRow(window, page));
            window.UpdateLayout();
            ExpectEvenBoldTexts(page);
        }

        Click(window, NavRow(window, "所有通知"));
        await OpenReadingAsync(desk, "同事 A");
        window.UpdateLayout();
        ExpectEvenBoldTexts("閱讀畫面");

        void ExpectEvenBoldTexts(string where)
        {
            // 內文的字可以選取，不能用 EvenTextBlock
            var bold = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 } && t.FontWeight >= FontWeight.SemiBold && t is not SelectableTextBlock).ToList();
            Assert.NotEmpty(bold);
            Assert.All(bold, t => Assert.True(t is EvenTextBlock, $"「{where}」的「{t.Text}」是粗體，要用 EvenTextBlock"));
        }
    });

    private static Grid ListArea(Visual window) => window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "ListArea");
}
