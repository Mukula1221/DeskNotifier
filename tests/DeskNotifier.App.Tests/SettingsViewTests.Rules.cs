using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.Tests;

// 「設定」畫面的「通知規則」
public sealed partial class SettingsViewTests
{
    private const string QuietOutsideWorkHours = "下班時間和週末不跳通知";

    private static TextBox Box(Visual root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<TextBox>(), b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    private static ComboBox Hours(Visual root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<ComboBox>(), b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    [Fact]
    public Task Rules_HasRowsAndNoSaveButton() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        var texts = Texts(page);
        foreach (var text in new[] { "通知規則", QuietOutsideWorkHours, "上班時間", "到", "有這些字才跳", "有這些字就不跳", "一定要跳的人" })
            Assert.Contains(text, texts);
        Assert.False(HasButton(page, "儲存"));
        Assert.Equal("09:00", Hours(page, "上班時間從").SelectedItem);
        Assert.Equal("18:00", Hours(page, "上班時間到").SelectedItem);
        Assert.Equal(24, Hours(page, "上班時間從").ItemCount);
        Assert.False(Option(page, QuietOutsideWorkHours).IsChecked);
    });

    // 每一項名稱下面一行小灰字，講看哪裡、多個怎麼打。一般寬度的視窗一行排得下，右邊的控制項置中不被撐高
    [Fact]
    public Task Rules_ExplainEachRow_AndHowToTypeSeveral() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        window.UpdateLayout();

        var captions = page.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("caption")).ToList();
        string[] expected = ["所有插件共用", "通知照樣收進清單", "週一到週五", "看標題和內文，多個用頓號隔開", "看標題和內文，多個用頓號隔開", "看標題，多個用頓號隔開"];
        var rules = captions.SkipWhile(t => t.Text != expected[0]).Take(expected.Length).ToList();
        Assert.Equal(expected, rules.Select(t => t.Text));

        var oneLine = rules[0].Bounds.Height;
        Assert.All(rules, t => Assert.Equal(oneLine, t.Bounds.Height, 0.5));
        foreach (var name in new[] { "有這些字才跳", "有這些字就不跳", "一定要跳的人" })
        {
            var box = Box(page, name);
            var row = (Control)box.GetVisualParent()!;
            Assert.True(box.Bounds.Height < row.Bounds.Height, $"{name} 的輸入框被撐高了");
            Assert.Equal(row.Bounds.Height / 2, box.Bounds.Center.Y, 0.5);
        }

        Assert.Equal("例如：緊急、當機", Box(page, "有這些字才跳").PlaceholderText);
        Assert.Equal("例如：電子報、廣告", Box(page, "有這些字就不跳").PlaceholderText);
        Assert.Equal("例如：王小明、陳大華", Box(page, "一定要跳的人").PlaceholderText);
        Assert.False(Option(page, QuietOutsideWorkHours).IsChecked);

        // 視窗最窄時字換行，不會被切掉，也不會和輸入框疊在一起
        window.Width = window.MinWidth;
        window.UpdateLayout();
        foreach (var name in new[] { "有這些字才跳", "有這些字就不跳", "一定要跳的人" })
        {
            var box = Box(page, name);
            var label = ((Panel)box.GetVisualParent()!).Children.OfType<StackPanel>().Single();
            Assert.True(label.Bounds.Right <= box.Bounds.Left, $"{name} 的說明和輸入框疊在一起");
            Assert.All(label.Children.OfType<TextBlock>(), t => Assert.True(t.DesiredSize.Width <= label.Bounds.Width + 0.5, $"{t.Text} 被切掉了"));
        }
        Box(page, "一定要跳的人").BringIntoView();
        window.UpdateLayout();
        HeadlessApp.SaveLook(window, "settings-rules-narrow.png");
    });

    // 打到一半的頓號不能被吃掉，存的是拆好的詞
    [Fact]
    public Task Rules_TypingSavesWords_AndKeepsTheText() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Click(window, Box(page, "有這些字就不跳"));
        window.KeyTextInput("電子報、");

        await HeadlessApp.Until(() => desk.Services.Settings.Current.ToastRules.MutedWords.SequenceEqual(["電子報"]), "打完字沒有存");
        Assert.Equal("電子報、", Box(page, "有這些字就不跳").Text);

        window.KeyTextInput(" 廣告");
        await HeadlessApp.Until(() => desk.Services.Settings.Current.ToastRules.MutedWords.SequenceEqual(["電子報", "廣告"]), "第二個詞沒有存");

        Box(page, "有這些字才跳").Text = "緊急";
        Box(page, "一定要跳的人").Text = "王小明，李大同";
        Assert.Equal(["緊急"], desk.Services.Settings.Current.ToastRules.OnlyWithWords);
        Assert.Equal(["王小明", "李大同"], desk.Services.Settings.Current.ToastRules.AlwaysFrom);
        Assert.Same(desk.Services.Settings.Current.ToastRules, desk.Services.Notifications.Rules);
    });

    // 稍後提醒的「今天下班前」和「上班時」也用這個時間，所以開關關著也能改
    [Fact]
    public Task Rules_WorkHours_CanChangeWithTheSwitchOff() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);
        Assert.False(Option(page, QuietOutsideWorkHours).IsChecked);
        Assert.True(Hours(page, "上班時間從").IsEffectivelyEnabled);
        Assert.True(Hours(page, "上班時間到").IsEffectivelyEnabled);

        Hours(page, "上班時間到").SelectedItem = "17:00";

        var rules = desk.Services.Settings.Current.ToastRules;
        Assert.Equal((false, 9, 17), (rules.QuietOutsideWorkHours, rules.WorkStartHour, rules.WorkEndHour));
    });

    [Fact]
    public Task Rules_QuietHours_SwitchAndHoursSaved() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync())
        {
            var window = desk.Window;
            var page = ShowPage(window);

            Click(window, Option(page, QuietOutsideWorkHours));
            await HeadlessApp.Until(() => desk.Services.Settings.Current.ToastRules.QuietOutsideWorkHours, "打開開關沒有存");
            Assert.True(Hours(page, "上班時間從").IsEffectivelyEnabled);

            Hours(page, "上班時間從").SelectedItem = "08:00";
            Hours(page, "上班時間到").SelectedItem = "17:00";
            var rules = desk.Services.Settings.Current.ToastRules;
            Assert.Equal((true, 8, 17), (rules.QuietOutsideWorkHours, rules.WorkStartHour, rules.WorkEndHour));
            Assert.Same(rules, desk.Services.Notifications.Rules);
            Box(page, "有這些字就不跳").Text = "電子報、廣告";
            Box(page, "一定要跳的人").BringIntoView();
            window.UpdateLayout();
            HeadlessApp.SaveLook(window, "settings-rules.png");
        }

        // 重開後保留
        await using (var reopened = await OpenAsync())
        {
            var page = ShowPage(reopened.Window);
            Assert.True(Option(page, QuietOutsideWorkHours).IsChecked);
            Assert.Equal("08:00", Hours(page, "上班時間從").SelectedItem);
            Assert.Equal("17:00", Hours(page, "上班時間到").SelectedItem);
            Assert.Equal(reopened.Services.Settings.Current.ToastRules, reopened.Services.Notifications.Rules);
        }
    });

    // 設定被匯入改掉時，輸入框跟著變
    [Fact]
    public Task Rules_ChangedElsewhere_UpdatesTheBoxes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        desk.Services.Settings.Update(s => s with
        {
            ToastRules = new ToastRules { OnlyWithWords = ["專案"], MutedWords = ["廣告", "電子報"], AlwaysFrom = ["主管"], WorkStartHour = 7, WorkEndHour = 20 },
        });

        await HeadlessApp.Until(() => Box(page, "有這些字就不跳").Text == "廣告、電子報", "輸入框沒有跟著變");
        Assert.Equal("專案", Box(page, "有這些字才跳").Text);
        Assert.Equal("主管", Box(page, "一定要跳的人").Text);
        Assert.Equal("07:00", Hours(page, "上班時間從").SelectedItem);
        Assert.Equal("20:00", Hours(page, "上班時間到").SelectedItem);
    });
}
