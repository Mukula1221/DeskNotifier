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

    [Fact]
    public Task Rules_QuietHours_SwitchAndHoursSaved() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync())
        {
            var window = desk.Window;
            var page = ShowPage(window);
            Assert.False(Hours(page, "上班時間從").IsEffectivelyEnabled);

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

        desk.Services.Settings.Update(s => s with { ToastRules = new ToastRules { MutedWords = ["廣告", "電子報"], WorkStartHour = 7 } });

        await HeadlessApp.Until(() => Box(page, "有這些字就不跳").Text == "廣告、電子報", "輸入框沒有跟著變");
        Assert.Equal("07:00", Hours(page, "上班時間從").SelectedItem);
        Assert.Equal("", Box(page, "有這些字才跳").Text ?? "");
    });
}
