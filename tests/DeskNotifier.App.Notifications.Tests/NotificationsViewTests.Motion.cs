using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskKit.UI.Look;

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
        var shifts = RecordShifts(ListArea(window), TranslateTransform.YProperty);

        Click(window, NavRow(window, "示範插件"));

        HeadlessApp.PlayAnimationsUntil(() => shifts is [> 0, .., 0]);
        Assert.False(ListOf(desk).IsReading);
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
