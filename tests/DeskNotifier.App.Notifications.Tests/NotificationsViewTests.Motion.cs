using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskKit.UI.Look;

namespace DeskNotifier.App.Tests;

// 設計：docs/superpowers/specs/2026-12-29-smooth-look-design.md，換地方的過渡、底色的漸變、標題的筆畫
public sealed partial class NotificationsViewTests
{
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
}
