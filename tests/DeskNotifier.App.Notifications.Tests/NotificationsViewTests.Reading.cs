using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.PluginSdk;
using Page = DeskNotifier.App.ViewModels.Page;

namespace DeskNotifier.App.Tests;

public sealed partial class NotificationsViewTests
{
    private static readonly MessageContent Report = new("測試環境好了，可以看了\n\n說明在 https://docs.example.com/guide 裡面", ContentFormat.PlainText)
    {
        Attachments = [new ContentAttachment("報表.xlsx", 1536), new ContentAttachment("照片.png", null)],
    };

    [Fact]
    public Task Reading_ShowsTheHeader_TheWholeContent_AndTheAttachments() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", Report);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: 2 }, "內文沒有讀出來");
        var reading = ReadingOf(window);
        reading.UpdateLayout();

        Assert.Empty(Items(window));
        Assert.Equal(["同事 A"], TextsWithClass(reading, "title"));
        Assert.Contains("今天 09:58", Texts(reading));
        Assert.Equal(["測試環境好了，可以看了", "說明在 https://docs.example.com/guide 裡面"], BodyTexts(reading));
        Assert.Equal(["報表.xlsx", "照片.png"], AttachmentNames(reading));
        Assert.Contains("2 KB", Texts(reading));
        Assert.Equal("附件", AutomationProperties.GetName(reading.FindControl<StackPanel>("Attachments")!));
        Assert.DoesNotContain("內容太長，只顯示開頭", Texts(reading));
        Assert.DoesNotContain("只列出前 50 個附件", Texts(reading));
        Assert.True(HasButton(reading, "打開網頁"));
    });

    // 舊的通知、外掛沒給內文的通知，用清單上的那段文字當內文
    [Fact]
    public Task Reading_WithoutContent_ShowsThePreview() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: 1 }, "沒有用清單上的文字");

        var reading = ReadingOf(window);
        Assert.Equal(["測試環境好了，可以看了"], BodyTexts(reading));
        Assert.Empty(AttachmentNames(reading));
    });

    [Fact]
    public Task Reading_TooLong_SaysOnlyTheStartIsShown() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var attachments = Enumerable.Range(1, 60).Select(i => new ContentAttachment($"附件{i}.txt", i)).ToList();
        PublishContent(desk, "1", "同事 A", new MessageContent(new string('字', 25_000), ContentFormat.PlainText) { Attachments = attachments });
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        var reading = ReadingOf(window);
        reading.UpdateLayout();
        Assert.Contains("內容太長，只顯示開頭", Texts(reading));
        Assert.Contains("只列出前 50 個附件", Texts(reading));
        Assert.Equal(50, AttachmentNames(reading).Count);
        Assert.Equal(20_000, BodyTexts(reading).Sum(t => t.Length));
    });

    // http 的網址可能被改掉，不給打開，和清單上不給點的規則一樣
    [Fact]
    public Task Reading_UnsafeAddress_HasNoOpenInBrowser() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        desk.Services.Notifications.Publish("demo", "示範插件", new NotificationItem(
            "1", "同事 A", "測試環境好了", _time.GetUtcNow(), new Uri("http://demo.example.com/messages/1"), new NotificationKind("則", "私訊"), IsCatchUp: false));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        Assert.False(HasButton(ReadingOf(window), "打開網頁"));
    });

    [Fact]
    public Task Reading_OpenInBrowser_OpensTheAddress_AndStays() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        Click(window, ButtonWith(ReadingOf(window), "打開網頁"));

        await HeadlessApp.Until(() => !_opened.IsEmpty, "沒有打開瀏覽器");
        Assert.Equal([new Uri("https://demo.example.com/messages/1")], _opened);
        Assert.NotNull(ListOf(desk).Reading);
    });

    public static TheoryData<string> WaysBack => ["按鈕", "Esc", "Alt+Left"];

    // 用鍵盤打開的，回到清單時焦點回到那一則，外框看得到
    [Theory]
    [MemberData(nameof(WaysBack))]
    public Task Keyboard_Back_ReturnsToTheItem(string way) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        TabTo(window, Item(window, "同事 A"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點沒有放在標頭");
        var header = (Border)Focused(window)!;
        Assert.Equal("同事 A", AutomationProperties.GetName(header));
        Assert.Contains(":focus-visible", header.Classes);

        switch (way)
        {
            case "按鈕":
                TabTo(window, ReadingOf(window).FindControl<Button>("Back")!);
                Press(window, PhysicalKey.Enter);
                break;
            case "Esc":
                Press(window, PhysicalKey.Escape);
                break;
            default:
                Press(window, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                break;
        }

        await HeadlessApp.Until(() => IsItem(Focused(window), "1"), "焦點沒有回到那一則");
        Assert.Null(ListOf(desk).Reading);
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Contains(":focus-visible", ((Control)Focused(window)!).Classes);
    });

    [Fact]
    public Task MouseBackButton_ReturnsToTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        var body = ReadingOf(window).FindControl<RichTextView>("Body")!;
        var center = body.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseDown(center, MouseButton.XButton1);
        window.MouseUp(center, MouseButton.XButton1);

        await HeadlessApp.Until(() => ListOf(desk).Reading is null, "側鍵沒有回到清單");
        // 用滑鼠打開的，回來時焦點在那一則上但不畫外框
        await HeadlessApp.Until(() => IsItem(Focused(window), "1"), "焦點沒有回到那一則");
        Assert.DoesNotContain(":focus-visible", ((Control)Focused(window)!).Classes);
    });

    [Fact]
    public Task Back_RestoresTheScrollPosition() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(inbox: 80, trash: 0, body: "內容");
        await using var desk = Open();
        var window = desk.Window;
        await HeadlessApp.Until(() => Items(window).Any(), "清單沒有準備好");
        var list = ListViewer(window);
        list.Offset = new Avalonia.Vector(0, 1500);
        window.UpdateLayout();
        var offset = list.Offset;
        var item = Items(window).First(IsInView);
        var itemId = ((NotificationItemViewModel)item.DataContext!).ItemId;

        Click(window, item);
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");
        ListOf(desk).Reading!.BackCommand.Execute(null);

        await HeadlessApp.Until(() => IsItem(Focused(window), itemId), "焦點沒有回到那一則");
        window.UpdateLayout();
        Assert.Equal(offset, list.Offset);
    });

    // 那一則在閱讀畫面刪掉了，回到清單時焦點放在原本位置的下一則
    [Fact]
    public Task Reading_Delete_GoesBack_AndOffersUndo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "午餐訂好了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Click(window, Item(window, "同事 B"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        Click(window, ReadingButton(window, "刪除"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C", "同事 A"]), "那一則沒有從清單拿掉");
        Assert.Null(ListOf(desk).Reading);
        Assert.True(UndoBar(window).IsOpen);
        await HeadlessApp.Until(() => IsItem(Focused(window), "1"), "焦點沒有放在下一則");

        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "復原沒有放回來");
        Assert.Empty(desk.Services.Notifications.Trash);
    });

    [Fact]
    public Task Reading_ToggleRead_FollowsTheState() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsRead: true }, "打開的那一則沒有變成已讀");

        Click(window, ReadingButton(window, "標成未讀"));

        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsRead: false }, "沒有標成未讀");
        Assert.Equal(1, desk.Services.Notifications.UnreadCount);

        Click(window, ReadingButton(window, "標成已讀"));

        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsRead: true }, "沒有標成已讀");
        Assert.Equal(0, desk.Services.Notifications.UnreadCount);
        Assert.NotNull(ReadingButton(window, "標成未讀"));
    });

    // 例如在信箱裡永久刪除了那封信。正在看的那一則已經不在了，要回到清單
    [Fact]
    public Task Reading_ItemDeletedAtItsSource_GoesBackToTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        desk.Services.Notifications.Delete("demo", "1");

        await HeadlessApp.Until(() => ListOf(desk).Reading is null, "那一則不在了，還停在閱讀畫面");
        Assert.Equal(["同事 B"], Titles(window));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Reading_InTrash_RestoreOrDeleteForever(bool deleteForever) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "回收桶沒有準備好");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsInTrash: true }, "沒有打開閱讀畫面");
        var reading = ReadingOf(window);
        Assert.False(HasButton(reading, "標成未讀"));
        Assert.Null(ReadingButtonOrNull(window, "刪除"));

        if (deleteForever)
        {
            Click(window, ReadingButton(window, "永久刪除"));
            var dialog = await DialogAsync<ConfirmDialog>(window);
            Assert.Contains("要永久刪除這則通知嗎？", Texts(dialog));
            Click(dialog, ButtonWith(dialog, "刪除"));
            await HeadlessApp.Until(() => center.Trash.Count == 0, "沒有永久刪除");
            Assert.Empty(center.Inbox);
        }
        else
        {
            Click(window, ReadingButton(window, "移回收件夾"));
            await HeadlessApp.Until(() => center.Inbox.Count == 1, "沒有移回收件夾");
            Assert.Empty(center.Trash);
        }

        await HeadlessApp.Until(() => ListOf(desk).Reading is null, "沒有回到回收桶");
        Assert.Empty(Titles(window));
    });

    [Fact]
    public Task Reading_DeleteForever_Cancel_StaysOnTheReadingScreen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "回收桶沒有準備好");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        var button = ReadingButton(window, "永久刪除");
        button.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
        await HeadlessApp.Until(() => Focused(window) == button, "焦點沒有回到「永久刪除」");
        Assert.NotNull(ListOf(desk).Reading);
        Assert.Single(center.Trash);
    });

    // http 的連結可能被改掉，打開前要問
    [Theory]
    [InlineData("https://docs.example.com/guide", false)]
    [InlineData("http://docs.example.com/guide", true)]
    public Task Reading_Link_OpensOrAsksFirst(string text, bool asks) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", new MessageContent($"說明在 {text} 裡面", ContentFormat.PlainText));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        var link = ReadingOf(window).GetVisualDescendants().OfType<SelectableTextBlock>().Single(IsLinkText);
        link.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        if (asks)
        {
            var dialog = await DialogAsync<ConfirmDialog>(window);
            Assert.Contains("要打開沒有加密的網址嗎？", Texts(dialog));
            Assert.Empty(_opened);
            Click(dialog, ButtonWith(dialog, "打開"));
        }

        await HeadlessApp.Until(() => !_opened.IsEmpty, "沒有打開連結");
        Assert.Equal([new Uri(text)], _opened);
    });

    // 文字裡寫的網站不是真正打開的那個
    [Fact]
    public Task Reading_LinkThatMentionsAnotherSite_AsksFirst() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", new MessageContent("[登入 bank.example](https://evil.example/login)", ContentFormat.Markdown));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        var link = ReadingOf(window).GetVisualDescendants().OfType<SelectableTextBlock>().Single(IsLinkText);
        link.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("連結上寫的是 bank.example，實際會打開 evil.example。", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
        Assert.Empty(_opened);
    });

    // 點系統通知打開的那一則不在目前的清單上，換到「所有通知」
    [Fact]
    public Task ShowItem_FromAnotherPlace_SwitchesToAll_AndKeepsItWhenShowingUnread() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "2", "信件 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        Click(window, NavRow(window, "信箱"));
        ListOf(desk).Filter = ReadFilter.Unread;
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["信件 B"]), "插件的清單沒有準備好");

        // 通知中心已經先標成已讀
        desk.Services.Notifications.MarkRead("demo", "1");
        window.ViewModel.ShowItem("demo", "1");

        await HeadlessApp.Until(() => ListOf(desk).Reading?.Title == "同事 A", "沒有打開閱讀畫面");
        Assert.Equal(ListPlace.All, ListOf(desk).Place);
        ListOf(desk).Reading!.BackCommand.Execute(null);
        await HeadlessApp.Until(() => Titles(window).Count == 2, "回到清單時那一則不見了");
    });

    // 點左側選單的通知地方，連同已經選到的那一列，都關掉閱讀畫面；「設定」不關
    [Fact]
    public Task Nav_ClosesTheReadingScreen_ButSettingsDoesNot() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");

        Click(window, NavRow(window, "設定"));
        await HeadlessApp.Until(() => window.ViewModel.CurrentPage == Page.Settings, "沒有換到設定");
        Assert.NotNull(ListOf(desk).Reading);

        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => window.ViewModel.CurrentPage == Page.Notifications, "沒有換回通知");
        Assert.Null(ListOf(desk).Reading);

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");
        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is null, "點已經選到的那一列沒有關掉閱讀畫面");
    });

    // 閱讀畫面上的 Tab 不會跑進後面藏起來的清單
    [Fact]
    public Task Keyboard_Tab_StaysOnTheReadingScreen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", Report);
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, Item(window, "同事 A"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點沒有放在標頭");

        // 內文在背景讀，還沒出來的話 Tab 走不到內文裡的連結
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: 2 }, "內文沒有讀出來");
        var reading = ReadingOf(window);
        var visited = new List<IInputElement?>();
        for (var i = 0; i < 12; i++)
        {
            Press(window, PhysicalKey.Tab);
            visited.Add(Focused(window));
        }

        Assert.DoesNotContain(visited, f => f is Control { DataContext: NotificationItemViewModel });
        Assert.Contains(visited, f => f is SelectableTextBlock t && IsLinkText(t));
        Assert.Contains(visited, f => f is Control c && c.FindAncestorOfType<ReadingView>() == reading);
    });

    // Mail2000 的內文是主旨和信件內文的開頭，標頭各放一行
    [Fact]
    public Task Reading_Header_ShowsTwoLines() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var subject = string.Concat(Enumerable.Repeat("很長的主旨", 40));
        Publish(desk, Mail, "1", "同事 A", $"{subject}\n內文開頭", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "沒有打開閱讀畫面");
        var reading = ReadingOf(window);
        reading.UpdateLayout();

        var preview = reading.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("preview") && t.IsEffectivelyVisible);
        Assert.Equal($"{subject}\n內文開頭", preview.Text);
        Assert.Equal(2, preview.TextLayout.TextLines.Count);
        Assert.True(preview.TextLayout.TextLines[0].HasCollapsed, "第一行太長，應該用「…」截掉");
        HeadlessApp.SaveLook(window, "reading-two-lines.png");
    });

    // 由上到下：標題（和大標題一樣大）、內文開頭、來源和時間、線、內文。右上角最右邊是實心的「打開網頁」
    [Fact]
    public Task Reading_Header_SaysWhatWhoAndWhen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", Report);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        await OpenReadingAsync(desk, "同事 A");
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            var reading = ReadingOf(window);
            TextBlock Text(string text) => reading.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == text);
            var (title, preview, source) = (Text("同事 A"), reading.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("preview")), Text("示範插件"));
            var (time, ago) = (Text("今天 09:58"), Text("2 分鐘前"));
            var line = reading.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("line") && b.IsEffectivelyVisible);
            Control[] inOrder = [title, preview, source, line, reading.FindControl<RichTextView>("Body")!];
            Assert.Equal(inOrder, inOrder.OrderBy(Top));
            Assert.Equal(20, title.FontSize);
            Assert.Equal(CenterOf(window, source).Y, CenterOf(window, time).Y, 2.0);
            Assert.True(Left(source) < Left(time) && Left(time) < Left(ago), $"{look}：來源、時間、多久之前沒有由左到右排");

            // 圖示和清單上的同一個顏色
            var icon = reading.FindControl<Border>("Header")!.GetVisualDescendants().OfType<LineIcon>().Single(i => i.IsEffectivelyVisible);
            Assert.Equal(Palette.WithAccent(Palette.Get(look.Mode == ColorMode.Dark, look.Accent), Avalonia.Media.Color.Parse(Demo.AccentColor)).Accent, ((Avalonia.Media.ISolidColorBrush)icon.Foreground!).Color);

            var open = ButtonWith(reading, "打開網頁");
            Assert.Contains("primary", open.Classes);
            Assert.All(new[] { "加星號", "標成未讀", "稍後提醒", "刪除" }, name => Assert.True(Left(ReadingButton(window, name)) < Left(open), $"「{name}」在「打開網頁」右邊"));
        }

        double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
        double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
    });

    // 開著的時候每分鐘更新，超過一天就只寫日期時間。改了插件的名稱也跟著變
    [Fact]
    public Task Reading_SourceAndTime_KeepUp() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        await OpenReadingAsync(desk, "同事 A");
        Assert.Contains("2 分鐘前", Texts(ReadingOf(window)));

        _time.Advance(TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Texts(ReadingOf(window)).Contains("3 分鐘前"), "過了一分鐘，沒有變成 3 分鐘前");

        var demo = desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), "公司的帳號"));
        await HeadlessApp.Until(() => Texts(ReadingOf(window)).Contains("公司的帳號"), "改了插件的名稱，閱讀畫面沒有跟著變");

        // 昨天的只寫「昨天 09:58」，不會再寫一次一樣的
        _time.Advance(TimeSpan.FromHours(23));
        await HeadlessApp.Until(() => Texts(ReadingOf(window)).Contains("昨天 09:58"), "過了一天，沒有變成昨天");
        Assert.Single(Texts(ReadingOf(window)), t => t.Contains("09:58", StringComparison.Ordinal));
        Assert.DoesNotContain(Texts(ReadingOf(window)), t => t.EndsWith('前'));
    });

    // 視窗拉寬之後一行不會無限長，眼睛才找得到下一行的開頭。字比清單大一點
    [Fact]
    public Task Reading_Body_HasAComfortableLineLength() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", new MessageContent(string.Concat(Enumerable.Repeat("很長的一段內文，", 60)), ContentFormat.PlainText));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        await OpenReadingAsync(desk, "同事 A");
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        window.Width = 1400;
        await HeadlessApp.Until(() => window.Bounds.Width == 1400, "視窗沒有變寬");
        window.UpdateLayout();
        var reading = ReadingOf(window);
        var body = reading.FindControl<RichTextView>("Body")!;
        var header = reading.FindControl<Border>("Header")!;
        Assert.Equal(720, body.Bounds.Width, 1.0);

        // 靠左，和標題對齊，不是放在中間
        var title = reading.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("title") && t.IsEffectivelyVisible);
        Assert.Equal(title.TranslatePoint(default, window)!.Value.X, body.TranslatePoint(default, window)!.Value.X, 0.5);

        var text = body.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        Assert.Equal((15.0, 25.0), (text.FontSize, text.LineHeight));
        Assert.Equal(25, text.TextLayout.TextLines[1].Height, 0.5);
    });

    // 標頭、內文、附件之間各有一條線
    [Fact]
    public Task Reading_LinesSeparateHeaderBodyAndAttachments() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        PublishContent(desk, "1", "同事 A", new MessageContent("內文", ContentFormat.PlainText) { Attachments = Report.Attachments });
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        await OpenReadingAsync(desk, "同事 A");
        await HeadlessApp.Until(() => ListOf(desk).Reading?.HasAttachments == true, "附件沒有讀出來");
        window.UpdateLayout();

        var lines = ReadingOf(window).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("line") && b.IsEffectivelyVisible && b.Bounds.Height > 0).ToList();
        Assert.Equal(2, lines.Count);
    });

    // 標題最後是寄件人的 email，切掉的話看不到真正的網域，認不出釣魚信
    [Fact]
    public Task Reading_LongTitle_IsNotCutOffAtTheMinimumWindowWidth() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        // 標題最長 200 字，寄件人的 email 長到把 200 字用完也要看得到結尾
        var sender = $"示範銀行信用卡服務中… <service@{string.Join('.', Enumerable.Repeat("bank.example.com", 9))}.verify-login.bad.example>";
        Assert.InRange(sender.Length, 190, 200);
        Publish(desk, Mail, "1", sender, "信用卡異常通知\n親愛的客戶您好", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, sender));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "沒有打開閱讀畫面");

        window.Width = window.MinWidth;
        await HeadlessApp.Until(() => window.Bounds.Width == window.MinWidth, "視窗沒有縮小");
        window.UpdateLayout();

        var reading = ReadingOf(window);
        var title = reading.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("title") && t.IsEffectivelyVisible);
        var right = title.TranslatePoint(new Point(title.TextLayout.Width, 0), reading)!.Value.X;
        Assert.True(right <= reading.Bounds.Width, $"標題的右邊在 {right}，畫面只有 {reading.Bounds.Width} 寬");
        Assert.DoesNotContain(title.TextLayout.TextLines, line => line.HasCollapsed);
        HeadlessApp.SaveLook(window, "reading-long-title.png");
    });

    [Fact]
    public Task Reading_EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        const string text = "**測試環境**好了，可以看了。\n\n- 登入頁\n- 報表\n\n> 有問題再找我\n\n```\ndotnet test\n```\n\n| 環境 | 狀態 |\n|---|---|\n| 測試 | 好了 |\n\n說明在 [文件](https://docs.example.com/guide)";
        PublishContent(desk, "1", "同事 A", new MessageContent(text, ContentFormat.Markdown) { Attachments = Report.Attachments });
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Blocks is { Count: > 0 }, "內文沒有讀出來");

        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Teal);
                desk.Services.Settings.Update(s => s with { Appearance = look });
                await HeadlessApp.Until(() => window.Classes.Contains(style.ToString().ToLowerInvariant()), $"{look} 沒有套用");
                window.UpdateLayout();

                HeadlessApp.SaveLook(window, $"reading-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(window, look);
            }
        }
    });

    private void PublishContent(Desk desk, string id, string title, MessageContent content) =>
        desk.Services.Notifications.Publish(Demo.Id, Demo.Name, new NotificationItem(
            id, title, content.Text.Split('\n')[0], _time.GetUtcNow() - TimeSpan.FromMinutes(2), new Uri($"https://demo.example.com/messages/{id}"),
            new NotificationKind("則", "私訊"), IsCatchUp: false) { Content = content });

    // LinkText 是 DeskKit.UI 裡面的類別，測試看不到
    private static bool IsLinkText(SelectableTextBlock text) => text.GetType().Name == "LinkText";

    private static ReadingView ReadingOf(MainWindow window) => window.GetVisualDescendants().OfType<ReadingView>().Single(r => r.IsEffectivelyVisible);

    private static Button? ReadingButtonOrNull(MainWindow window, string name) =>
        ReadingOf(window).GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    private static Button ReadingButton(MainWindow window, string name) =>
        ReadingButtonOrNull(window, name) ?? throw new InvalidOperationException($"閱讀畫面沒有「{name}」");

    // 有連結的段落是 Inlines，沒有 Text
    private static List<string> BodyTexts(ReadingView reading) =>
        [.. reading.FindControl<RichTextView>("Body")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Run>().Select(r => r.Text)) : t.Text ?? "")];

    private static List<string> AttachmentNames(ReadingView reading) =>
        [.. reading.FindControl<StackPanel>("Attachments")!.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("accent")).Select(b => AutomationProperties.GetName(b)!)];
}
