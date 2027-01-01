using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Forms;
using DeskKit.UI;
using DeskKit.UI.Forms;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.Tests;

// 右欄的版面：標題改名、分卡片、浮在下面的長條
public sealed partial class PluginsViewTests
{
    [Fact]
    public Task Rename_StartsFromTheHeading_AndCanBeCancelled() => HeadlessApp.RunAsync(async () =>
    {
        var folder = Named(("beta", "Beta"));
        folder.Add("Alpha", () => new FakePlugin
        {
            Info = Mail with { Id = "alpha", Name = "Alpha" },
            Fields = [new SettingField("server", "網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
        });
        await using var desk = await OpenAsync(folder, services => services.Plugins.SetEnabledAsync("alpha", true));
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.False(HasInput(page, "名稱"));

        Click(window, RenameButton());
        var box = Input<TextBox>(page, "名稱");
        Assert.True(box.IsFocused);
        Assert.Equal(("Alpha", "Alpha"), (box.Text, box.SelectedText));

        // 打字的時候長條就出來了，左欄等存好才變
        window.KeyTextInput("Gamma");
        window.UpdateLayout();
        Assert.Equal("有還沒儲存的修改", BarText(page));
        Assert.Equal(["Alpha", "Beta"], PluginNames(page));
        Press(window, PhysicalKey.Escape);
        window.UpdateLayout();
        Assert.Equal("Alpha", TitleOf(page));
        Assert.Null(BarText(page));
        Assert.Same(RenameButton(), Focused(window));

        // 按了別的地方就是打好了
        Click(window, RenameButton());
        window.KeyTextInput("Gamma");
        Click(window, Input<TextBox>(page, "網址（必填）"));
        window.UpdateLayout();
        Assert.Equal("Gamma", TitleOf(page));
        Assert.False(HasInput(page, "名稱"));

        // 再改一次按 Esc，回到剛才打的
        Click(window, RenameButton());
        window.KeyTextInput("Delta");
        Press(window, PhysicalKey.Escape);
        Assert.Equal("Gamma", TitleOf(page));

        // 清空就是用插件自己的名稱
        Rename(window, page, "  ");
        Assert.Equal("Alpha", TitleOf(page));
        Assert.Null(BarText(page));

        // 還在打字就按儲存，打到一半的也算
        Click(window, RenameButton());
        window.KeyTextInput("Gamma");
        Click(window, ButtonWith(page, "儲存"));
        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["Beta", "Gamma"]), "左欄沒有換成新名稱");
        Assert.Equal("Gamma", TitleOf(page));

        Button RenameButton() => Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "RenameButton" && b.IsEffectivelyVisible);
    });

    // 在輸入框按右鍵是要貼上，不是打好了
    [Fact]
    public Task Rename_StaysOpen_WhileItsMenuIsOpen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(Named(("alpha", "Alpha")));
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RenameButton" && b.IsEffectivelyVisible));
        var box = Input<TextBox>(page, "名稱");
        var at = Area(box, window).Center;
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();

        Assert.True(box.ContextFlyout is { IsOpen: true }, "右鍵選單沒有打開");
        Assert.True(HasInput(page, "名稱"), "選單一打開，輸入框就不見了");
        box.ContextFlyout!.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(box, Focused(window));
    });

    [Fact]
    public Task Fields_AreInTwoCards_WithTheTestButtonInTheFirst() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        window.Height = 1400;
        await HeadlessApp.Until(() => window.ClientSize.Height == 1400, "視窗沒有變高");
        window.UpdateLayout();

        var cards = page.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("settings") && b.IsEffectivelyVisible).Select(b => Area(b, page)).ToList();
        Assert.Equal(2, cards.Count);
        foreach (var label in new[] { "Server 網址（必填）", "帳號（必填）", "密碼（必填）" })
            Assert.True(cards[0].Contains(Area(Input<TextBox>(page, label), page)), $"「{label}」不在第一張卡片");
        Assert.True(cards[0].Contains(Area(ButtonWith(page, "測試連線"), page)));
        Assert.True(cards[1].Contains(Area(Input<ToggleSwitch>(page, "私訊"), page)));
        Assert.Equal(["連線", "通知"], page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Classes.Contains("subheading")).Select(t => t.Text));

        // 結果寫在按鈕旁邊，不寫在長條
        Click(window, ButtonWith(page, "測試連線"));
        await HeadlessApp.Until(() => ProblemTexts(page).Count > 0, "沒有說測試連線的結果");
        var result = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == ProblemTexts(page)[0]);
        Assert.True(cards[0].Inflate(20).Contains(Area(result, page)));
        Assert.Equal("還沒啟用", BarText(page));
    });

    // 填到一半按儲存，畫面不能跳走。最後一項也不能被長條蓋住
    [Fact]
    public Task Bar_FloatsAboveTheForm_AndSavingKeepsThePlace() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(LongForm(), services => services.Plugins.SetEnabledAsync("long", true));
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "很多項"));
        window.Height = 560;
        await HeadlessApp.Until(() => window.ClientSize.Height == 560, "視窗沒有變矮");
        window.UpdateLayout();
        var scroll = page.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "DetailScroll" && s.IsEffectivelyVisible);
        var header = page.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "DetailHeader");
        Assert.Null(BarText(page));
        Assert.DoesNotContain("scrolled", header.Classes);

        scroll.ScrollToEnd();
        window.UpdateLayout();
        Click(window, Input<ToggleSwitch>(page, "第 20 項"));
        window.UpdateLayout();
        Assert.Contains("scrolled", header.Classes);
        Assert.Equal("有還沒儲存的修改", BarText(page));

        // 滑鼠在長條上也捲得動
        var bar = Area(Bar(page), window);
        window.MouseMove(bar.Center);
        window.MouseWheel(bar.Center, new Vector(0, -20));
        window.UpdateLayout();
        Assert.Equal(scroll.ScrollBarMaximum.Y, scroll.Offset.Y);
        Assert.True(Area(Input<ToggleSwitch>(page, "第 20 項"), window).Bottom <= bar.Top, "最後一項被長條蓋住");

        scroll.Offset = new Vector(0, 200);
        window.UpdateLayout();
        Click(window, ButtonWith(page, "儲存"));
        await HeadlessApp.Until(() => SavedText(page) == "已儲存", "沒有說存好了");
        window.UpdateLayout();
        Assert.Null(BarText(page));
        Assert.Equal(200, scroll.Offset.Y);

        // 馬上又改一項，長條和「已儲存」不能疊在一起
        Click(window, Input<ToggleSwitch>(page, "第 5 項"));
        window.UpdateLayout();
        Assert.Equal("有還沒儲存的修改", BarText(page));
        Assert.Null(SavedText(page));
        Click(window, ButtonWith(page, "儲存"));
        await HeadlessApp.Until(() => SavedText(page) == "已儲存", "沒有說存好了");

        // 換一個插件就從頭開始，上一個的「已儲存」也收起來
        Click(window, PluginButton(page, "信箱"));
        window.UpdateLayout();
        Assert.Equal(0, page.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "DetailScroll" && s.IsEffectivelyVisible).Offset.Y);
        Assert.Null(SavedText(page));
        Assert.Equal("還沒啟用", BarText(page));
    });

    // 焦點走到的欄位、沒填的欄位，都要露在長條上面
    [Fact]
    public Task FocusedField_IsNeverBehindTheBar() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(LongForm(), services => services.Plugins.SetEnabledAsync("long", true));
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "很多項"));
        window.Height = 560;
        await HeadlessApp.Until(() => window.ClientSize.Height == 560, "視窗沒有變矮");
        window.UpdateLayout();
        Replace(window, Input<TextBox>(page, "網址（必填）"), "");

        for (var i = 1; i <= 20; i++)
        {
            TabTo(window, Input<ToggleSwitch>(page, $"第 {i} 項"));
            window.UpdateLayout();
            Assert.True(Area(Input<ToggleSwitch>(page, $"第 {i} 項"), window).Bottom <= Area(Bar(page), window).Top, $"「第 {i} 項」被長條蓋住");
        }

        // 沒填的那一格在最上面，按了儲存要捲回去
        TabTo(window, ButtonWith(page, "儲存"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Problems(page).Count == 1, "沒有說還沒填");
        window.UpdateLayout();
        var url = Input<TextBox>(page, "網址（必填）");
        Assert.Same(url, Focused(window));
        Assert.True(Area(url, window).Top >= Area(page.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "DetailHeader"), window).Bottom, "沒填的那一格沒有捲回來");
    });

    [Fact]
    public Task Bar_PutsTheButtonsBelowTheText_WhenNarrow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(seenWelcome: true);
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");

        await ResizeAsync(1100);
        Assert.True(Area(ButtonWith(page, "放棄修改"), page).Left > TextArea().Right);
        ExpectInside();
        await ResizeAsync(window.MinWidth);
        Assert.True(Area(ButtonWith(page, "放棄修改"), page).Top >= TextArea().Bottom);
        Assert.Single(ActionButtons(page).Skip(1).Select(text => Area(ButtonWith(page, text), page).Center.Y).Distinct());
        ExpectInside();

        // 只有兩個按鈕的時候，中間藏著一個
        await desk.Services.Plugins.SetEnabledAsync("demo", true);
        await HeadlessApp.Until(() => ActionButtons(page).SequenceEqual(["測試連線", "放棄修改", "儲存"]), "啟用之後按鈕沒有變");
        ExpectInside();
        await ResizeAsync(1100);
        ExpectInside();

        void ExpectInside()
        {
            window.UpdateLayout();
            foreach (var text in ActionButtons(page).Skip(1))
                Assert.True(Area(Bar(page), page).Contains(Area(ButtonWith(page, text), page)), $"「{text}」超出長條");
        }

        Rect TextArea() => Area(Bar(page).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "有還沒儲存的修改"), page);

        async Task ResizeAsync(double width)
        {
            window.Width = width;
            await HeadlessApp.Until(() => window.ClientSize.Width == width, "視窗沒有變寬");
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });

    private static PluginFolder LongForm()
    {
        var folder = new PluginFolder();
        folder.Add("Long", () => new FakePlugin
        {
            Info = Mail with { Id = "long", Name = "很多項" },
            Fields =
            [
                new SettingField("server", "網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" },
                .. Enumerable.Range(1, 20).Select(i => new SettingField($"option{i}", $"第 {i} 項", FieldKind.Toggle)),
            ],
        });
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        return folder;
    }

    private static Border Bar(PluginsView page) => Assert.Single(page.GetVisualDescendants().OfType<Border>(), b => b.Name == "ActionBar");

    // 長條上的字，沒有長條是 null
    private static string? BarText(PluginsView page) =>
        Bar(page) is { IsEffectivelyVisible: true } bar ? bar.GetVisualDescendants().OfType<TextBlock>().First(t => t.FindAncestorOfType<Button>() is null).Text : null;

    private static string? SavedText(PluginsView page) => Assert.Single(page.GetVisualDescendants().OfType<MessageBar>()).Text;
}
