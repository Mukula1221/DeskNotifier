using System.Collections.Concurrent;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using IconPath = Avalonia.Controls.Shapes.Path;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;
using Page = DeskNotifier.App.ViewModels.Page;

namespace DeskNotifier.App.Tests;

public sealed partial class NotificationsViewTests : IDisposable
{
    private static readonly string Welcome = OperatingSystem.IsMacOS() ? "程式會在畫面上方的選單列繼續執行" : "圖示可能收在「^」裡面";
    private const string StartsWithWindows = "開機時會自動啟動";
    private const string TrashNotice = "超過 30 天的通知會自動刪除";

    private static readonly PluginInfo Demo = new(
        "demo", "示範插件", "測試用", new Version(0, 1, 0), new Version(0, 1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");

    // 圖示和代表色都讀不懂，要改用一般的
    private static readonly PluginInfo Mail = new(
        "mail", "信箱", "測試用", new Version(1, 0), new Version(0, 1), "不是圖示", "purple");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-view-");

    // 12/3 星期四上午十點，時區是 UTC
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly MemorySecretStore _secrets = new();
    private readonly ConcurrentQueue<Uri> _opened = new();

    private string Data => Path.Combine(_root.FullName, "data");

    public void Dispose()
    {
        // 防毒軟體還在掃剛寫好的檔案時刪不掉，等一下再試
        for (var tries = 0; ; tries++)
        {
            try
            {
                _root.Delete(recursive: true);
                return;
            }
            catch (IOException) when (tries < 50)
            {
                Thread.Sleep(20);
            }
        }
    }

    [Fact]
    public Task Window_HasTheProgramIcon_AndTheSystemTitleBar_InTests() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;

        Assert.NotNull(window.Icon);
        Assert.False(window.FindControl<Border>("TitleBar")!.IsVisible);
        Assert.DoesNotContain("mica", window.Classes);
        Assert.DoesNotContain("motion", window.Classes);
    });

    [Fact]
    public Task Window_WithEffects_DrawsItsOwnTitleBar_AndUsesMicaOnWindows11() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "自己畫的標題列只有 Windows 版");
        await using var desk = Open(effects: true);
        var window = desk.Window;

        Assert.True(window.ExtendClientAreaToDecorationsHint);
        var titleBar = window.FindControl<Border>("TitleBar")!;
        Assert.True(titleBar.IsVisible);
        Assert.Contains("Desk Notifier", titleBar.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.NotNull(window.FindControl<Image>("TitleIcon")!.Source);
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000), window.Classes.Contains("mica"));
    });

    [Fact]
    public Task Window_Nav_HasAllNotificationsPluginsTrashPluginsAndSettings() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;

        Assert.Equal(["所有通知", "示範插件", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(window));
        Assert.Equal("所有通知", window.ViewModel.SelectedNav?.Text);
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.Contains("未讀", Texts(window));

        // 最上層的列都有圖示，沒有圖示的話文字會和別列對不齊
        Assert.All(window.ViewModel.Nav, item => Assert.NotNull(item.Icon));

        Click(window, NavRow(window, "回收桶"));
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.Equal(ListPlace.Trash, ListOf(desk).Place);
        Assert.Contains("回收桶是空的", Texts(window));

        Click(window, NavRow(window, "插件"));
        Assert.Equal(Page.Plugins, window.ViewModel.CurrentPage);
        Assert.False(window.ViewModel.ShowsNotifications);
        Assert.DoesNotContain("回收桶是空的", Texts(window));

        Click(window, NavRow(window, "設定"));
        Assert.Equal(Page.Settings, window.ViewModel.CurrentPage);

        Click(window, NavRow(window, "所有通知"));
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.Equal(ListPlace.All, ListOf(desk).Place);
        Assert.Contains("未讀", Texts(window));

        // 插件的狀態只看「插件」畫面左欄，主視窗左側不再列
        Assert.Null(window.FindControl<Control>("StatusList"));
        Assert.DoesNotContain("示範插件 已停用", Texts(window));
        await EnableDemoAsync(desk.Services);
        await Task.Delay(200);
        Assert.Null(window.FindControl<Control>("StatusList"));
        Assert.DoesNotContain("示範插件 正常", Texts(window));
    });

    [Fact]
    public Task List_IsGroupedByDay_OrBySource() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;

        // 收到的順序和寫的時間不一樣：補漏的內容比較晚收到，但是寫得比較早
        Publish(desk, Mail, "1", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(15));
        Publish(desk, Demo, "2", "同事 C 在「專案公告」提到你", "這版的驗收清單麻煩看一下", TimeSpan.FromHours(1));
        Publish(desk, Demo, "3", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "4", "人事公告", "年底特休結算說明", TimeSpan.FromHours(16) + TimeSpan.FromMinutes(40));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");

        Assert.Equal(["今天", "昨天"], Groups(window));
        Assert.Equal(["同事 A", "同事 B", "同事 C 在「專案公告」提到你", "人事公告"], Titles(window));
        Assert.Equal(["2 分鐘前", "15 分鐘前", "1 小時前", "昨天 17:20"], Times(window));
        Assert.Contains("未讀 4", Texts(window));

        // 在設定畫面改了要馬上變。來源依最新的一則排
        desk.Services.Settings.Update(s => s with { GroupBySource = true });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["示範插件", "信箱"]), "改成依來源之後沒有馬上重排");
        Assert.Equal(["同事 A", "同事 C 在「專案公告」提到你", "同事 B", "人事公告"], Titles(window));

        desk.Services.Settings.Update(s => s with { GroupBySource = false });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["今天", "昨天"]), "改回依時間之後沒有馬上重排");
    });

    // 名稱只在後面加字，哪個語系排起來順序都不變，插件清單還是同一份
    [Fact]
    public Task SourceTitle_FollowsTheDisplayName_EvenWhenTheOrderStaysTheSame() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        desk.Services.Settings.Update(s => s with { GroupBySource = true });
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(15));
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["示範插件", "信箱"]), "沒有依來源分段");
        var before = desk.Services.Plugins.Plugins;

        var demo = before.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), "示範插件二"));

        Assert.Same(before, desk.Services.Plugins.Plugins);
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["示範插件二", "信箱"]), "改了顯示名稱，分段的標題沒有跟著變");
    });

    [Fact]
    public Task NewNotification_AppearsWithoutReopening() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Assert.Contains("未讀", Texts(window));

        // 插件在自己的執行緒上送通知
        await Task.Run(() => Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.Zero), TestContext.Current.CancellationToken);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "新的通知沒有出現在打開的視窗裡");
        Assert.Contains("未讀 1", Texts(window));
        Assert.Equal(["剛剛"], Times(window));

        // 時間每分鐘更新一次
        _time.Advance(TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Times(window).SequenceEqual(["1 分鐘前"]), "過了一分鐘，時間沒有更新");
    });

    [Fact]
    public Task Heading_ShowsThePlaceAndUnreadCount() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Assert.Contains("所有通知", Texts(window));
        Assert.Contains("未讀 2", Texts(window));

        desk.Services.Notifications.MarkAllRead(desk.Services.Notifications.Inbox);

        await HeadlessApp.Until(() => Texts(window).Contains("未讀"), "全部讀完了，「未讀」上還有數字");
        Assert.Contains("所有通知", Texts(window));
        Assert.DoesNotContain("未讀 2", Texts(window));
        Assert.Equal(2, Titles(window).Count);
    });

    [Fact]
    public Task ReadItem_StaysInTheList_WithNormalWeight() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        // 插件說在別的地方讀過了
        desk.Services.Notifications.MarkRead("demo", "2");

        await HeadlessApp.Until(() => IsRead(window, "同事 B"), "讀過的那一則沒有變成已讀");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Equal(FontWeight.SemiBold, TitleOf(window, "同事 A").FontWeight);
        Assert.Equal(FontWeight.Normal, TitleOf(window, "同事 B").FontWeight);
        Assert.Equal(Resource(window, "DeskKitSubtleBrush"), ((ISolidColorBrush)TitleOf(window, "同事 B").Foreground!).Color);

        // 已讀的圓點看不到，但是位置留著，標題才會對齊
        Assert.Equal(1, DotOf(window, "同事 A").Opacity);
        Assert.Equal(0, DotOf(window, "同事 B").Opacity);
        Assert.Equal(DotOf(window, "同事 A").Bounds.Size, DotOf(window, "同事 B").Bounds.Size);
    });

    [Fact]
    public Task ToggleRead_ButtonNameFollowsTheState() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var toggle = ActionButton(window, "同事 A", "標成已讀");
        Assert.Equal("標成已讀", ToolTip.GetTip(toggle));

        Click(window, toggle);

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "按了「標成已讀」沒有變成已讀");
        Assert.Equal("標成未讀", AutomationProperties.GetName(toggle));
        Assert.Equal("標成未讀", ToolTip.GetTip(toggle));
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Inbox, i => !i.IsRead).Item.Id);
        Assert.Empty(_opened);

        await WaitOutDoubleClick();
        Click(window, toggle);

        await HeadlessApp.Until(() => !IsRead(window, "同事 A"), "按了「標成未讀」沒有變回未讀");
        Assert.Equal("標成已讀", AutomationProperties.GetName(toggle));
        Assert.Equal(2, desk.Services.Notifications.UnreadCount);
    });

    [Fact]
    public Task Item_ScreenReaderNameSaysUnread() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有一則");
        Assert.Equal("未讀，同事 A，測試環境好了，可以看了，2 分鐘前", AutomationProperties.GetName(Item(window, "同事 A")));

        Click(window, ActionButton(window, "同事 A", "標成已讀"));

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "按了「標成已讀」沒有變成已讀");
        Assert.Equal("同事 A，測試環境好了，可以看了，2 分鐘前", AutomationProperties.GetName(Item(window, "同事 A")));
    });

    // 按鈕上看得到的是哪一個圖示，有沒有塗滿。名稱對了，圖示還是可能放反
    private static (string Icon, bool IsFilled) IconOn(Button button)
    {
        var shown = button.GetVisualDescendants().OfType<IconPath>().Single(p => p.IsEffectivelyVisible);
        var icon = new[] { "StarIcon", "MarkReadIcon", "MarkUnreadIcon", "TrashIcon" }.Single(key => ReferenceEquals(Application.Current!.FindResource(key), shown.Data));
        return (icon, shown.Fill is not null);
    }

    [Fact]
    public Task Row_Icons_FollowTheState() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Assert.Equal(("StarIcon", false), IconOn(ActionButton(window, "同事 A", "加星號")));
        Assert.Equal(("MarkReadIcon", false), IconOn(ActionButton(window, "同事 A", "標成已讀")));

        Star(desk, "1");
        desk.Services.Notifications.MarkRead("demo", "1");

        await HeadlessApp.Until(() => RowButtons(window, "同事 A").SequenceEqual(["移除星號", "標成未讀", "刪除"]), "加了星號、標成已讀，按鈕沒有跟著變");
        Assert.Equal(("StarIcon", true), IconOn(ActionButton(window, "同事 A", "移除星號")));
        Assert.Equal(("MarkUnreadIcon", false), IconOn(ActionButton(window, "同事 A", "標成未讀")));
    });

    [Fact]
    public Task Reading_Icons_FollowTheState() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");

        Assert.Equal(("StarIcon", false), IconOn(ReadingButton(window, "加星號")));
        Assert.Equal(("MarkUnreadIcon", false), IconOn(ReadingButton(window, "標成未讀")));

        Click(window, ReadingButton(window, "加星號"));
        Click(window, ReadingButton(window, "標成未讀"));

        await HeadlessApp.Until(() => ReadingButtonNames(window).SequenceEqual(["打開網頁", "移除星號", "標成已讀", "稍後提醒", "刪除", "返回"]), "加了星號、標成未讀，按鈕沒有跟著變");
        Assert.Equal(("StarIcon", true), IconOn(ReadingButton(window, "移除星號")));
        Assert.Equal(("MarkReadIcon", false), IconOn(ReadingButton(window, "標成已讀")));
    });

    [Fact]
    public Task Row_Delete_IsATrashCan() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();

        var delete = ActionButton(desk.Window, "同事 A", "刪除");

        Assert.Equal(("TrashIcon", false), IconOn(delete));
        Assert.Equal("刪除", ToolTip.GetTip(delete));
    });

    [Fact]
    public Task Reading_Delete_IsATrashCan() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        await OpenReadingAsync(desk, "同事 A");

        var delete = ReadingButton(desk.Window, "刪除");

        Assert.Equal(("TrashIcon", false), IconOn(delete));
        Assert.Equal("刪除", ToolTip.GetTip(delete));
    });

    [Fact]
    public Task ClickItem_OpensTheReadingScreen_AndMarksRead_AndStays() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Click(window, Item(window, "同事 A"));

        await HeadlessApp.Until(() => ListOf(desk).Reading?.Title == "同事 A", "沒有打開閱讀畫面");
        Assert.Empty(_opened);
        ListOf(desk).Reading!.BackCommand.Execute(null);
        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "打開的那一則沒有變成已讀");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Equal(2, desk.Services.Notifications.Inbox.Count);
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Inbox, i => !i.IsRead).Item.Id);
    });

    // 點開之後那一則留在原地，連點兩下的第二下也會點在同一則上
    [Fact]
    public Task DoubleClickItem_OpensTheReadingScreenOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        DoubleClick(window, Item(window, "同事 A"));

        await HeadlessApp.Until(() => ListOf(desk).Reading?.Title == "同事 A", "沒有打開閱讀畫面");
        Assert.Empty(_opened);
        Assert.True(ListOf(desk).Reading!.IsRead);
    });

    // 刪掉一則，下一則就補到滑鼠底下。通知很多時會停在原地一直點，每一下都要算
    [Fact]
    public Task ClickDeleteInPlace_DeletesOneAfterAnother() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        for (var i = 1; i <= 5; i++) Publish(desk, Demo, $"{i}", $"同事 {i}", "測試環境好了，可以看了", TimeSpan.FromMinutes(i));
        await HeadlessApp.Until(() => Titles(window).Count == 5, "清單沒有五則");

        ClickInPlace(window, ActionButton(window, "同事 1", "刪除"), times: 3);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 4", "同事 5"]), "停在原地點三下「刪除」，沒有刪掉三則");
        Assert.Equal(["1", "2", "3"], desk.Services.Notifications.Trash.Select(i => i.Item.Id).Order());
        await HeadlessApp.Until(() => IsItem(Focused(window), "4"), "刪完之後焦點沒有在補上來的那一則");

        // 多點了一下的話，「復原」救回最後刪掉的那一則
        Click(window, ButtonWith(window, "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 3", "同事 4", "同事 5"]), "「復原」救回來的不是最後刪掉的那一則");
    });

    // 今天的最後一則刪掉之後，補上來的是「昨天」的標題，下一則的「刪除」不在滑鼠底下。多點的那幾下不能打開下一則
    [Fact]
    public Task ClickDeleteInPlace_StopsWhenTheNextDeleteIsNotThere() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 1", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 2", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 3", "這版的驗收清單麻煩看一下", TimeSpan.FromDays(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3 && Groups(window).Count == 2, "清單沒有準備好");

        var trash = CenterOf(window, ActionButton(window, "同事 2", "刪除"));
        var first = ClickAndRecord(window, trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 1", "同事 3"]), "第一下沒有刪掉");

        foreach (var after in new ulong[] { 10, 20, 30 }) PressAgain(window, first, trash, after);

        Assert.Equal(["同事 1", "同事 3"], Titles(window));
    });

    // 清單最下面的一列常常只露出一半。用滑鼠刪掉之後清單不能自己捲動，不然下一則的「刪除」就不在滑鼠底下，再點會按到整則而打開
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClickDeleteInPlace_OnTheHalfHiddenLastRow_KeepsTheListStill(bool slowly) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var last = await HideHalfOfTheLastRowAsync(desk);
        var trash = CenterOf(window, ActionButton(window, last, "刪除"));

        for (var i = 1; i <= 3; i++)
        {
            ClickAt(window, trash);
            await HeadlessApp.Until(() => desk.Services.Notifications.Trash.Count == i && ListOf(desk).Groups.Sum(g => g.Items.Count) == 30 - i, $"第 {i} 下沒有刪掉滑鼠底下的那一則");
            if (slowly) await WaitOutDoubleClick();
        }

        Assert.Equal(0, ListViewer(window).Offset.Y);
        Assert.False(ListOf(desk).IsReading, "多點的那幾下打開了通知");
    });

    // 三十則通知，視窗的高度剛好讓最後看得到的那一則只露出一半多一點，按鈕的中心看得到。回傳那一則的標題
    private async Task<string> HideHalfOfTheLastRowAsync(Desk desk)
    {
        var window = desk.Window;
        for (var i = 1; i <= 30; i++) Publish(desk, Demo, $"{i}", $"同事 {i}", "測試環境好了，可以看了", TimeSpan.FromMinutes(i));
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 30, "清單沒有三十則");
        window.UpdateLayout();
        var viewer = ListViewer(window);
        var last = Items(window).Last();
        window.Height -= viewer.Viewport.Height - (last.TranslatePoint(default, viewer)!.Value.Y + last.Bounds.Height / 2 + 8);
        await HeadlessApp.Until(() =>
        {
            window.UpdateLayout();
            return !IsInView(last);
        }, "最後一列沒有只露出一半");
        return TextsWithClass(last, "title").Single();
    }

    // 滑鼠停半秒，提示文字會跳出來。視窗最下面放不下時不能蓋住滑鼠，不然再點下去，點到的是提示文字，按鈕沒有作用
    [Theory]
    [InlineData("刪除")]
    [InlineData("選取")]
    [InlineData("復原")]
    public Task TipAtTheBottom_DoesNotCoverTheMouse(string name) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var last = await HideHalfOfTheLastRowAsync(desk);
        if (name == "復原") Click(window, ActionButton(window, last, "刪除"));
        Control button = name switch
        {
            "刪除" => ActionButton(window, last, name),
            "選取" => SelectBox(window, last),
            _ => ButtonWith(window, name),
        };

        var at = CenterOf(window, button);
        window.MouseMove(at);
        await HeadlessApp.Until(() => ToolTip.GetIsOpen(button), "提示文字沒有跳出來");

        // 手會抖，偏幾點也要按得到
        Assert.All(new[] { -4, 0, 4 }, shift =>
        {
            window.MouseMove(at + new Point(shift, 0));
            var under = (Visual)window.InputHitTest(at + new Point(shift, 0))!;
            Assert.True(ReferenceEquals(under, button) || button.IsVisualAncestorOf(under), $"偏 {shift} 點，滑鼠底下是 {under.GetType().Name}，不是「{name}」");
        });
    });

    [Fact]
    public Task ClickDeleteInPlace_OnlyTheLeftButtonCounts() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var trash = CenterOf(window, ActionButton(window, "同事 A", "刪除"));

        ClickAt(window, trash);
        window.MouseDown(trash, MouseButton.Right);
        window.MouseUp(trash, MouseButton.Right);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal("1", Assert.Single(desk.Services.Notifications.Trash).Item.Id);
    });

    // 點到一半有新通知進來，清單往下推，滑鼠底下換成沒看過的那一則。停一下再點才算
    [Fact]
    public Task ClickDeleteInPlace_StopsWhenANewItemArrives() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var trash = CenterOf(window, ActionButton(window, "同事 A", "刪除"));

        var first = ClickAndRecord(window, trash);
        Publish(desk, Demo, "4", "同事 D", "剛到的，還沒看過", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D", "同事 B", "同事 C"]), "清單沒有跟上");

        foreach (var after in new ulong[] { 10, 20 }) PressAgain(window, first, trash, after);

        Assert.Equal("1", Assert.Single(desk.Services.Notifications.Trash).Item.Id);
        Assert.Equal(["同事 D", "同事 B", "同事 C"], Titles(window));

        await WaitOutDoubleClick();
        ClickAt(window, trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "停一下再點還是刪不掉");
    });

    // 清單剛重排、畫面還沒畫好時，Avalonia 照上一次畫的找按到什麼，會落在清單的空白處。測試環境每次都先畫好，所以直接送一個落在空白處的
    // 手抖了幾點，Avalonia 會重新算成第一下，一樣要算
    [Fact]
    public Task ClickDeleteInPlace_CountsEvenWhenTheScreenIsBehind() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var trash = CenterOf(window, ActionButton(window, "同事 A", "刪除"));
        var first = ClickAndRecord(window, trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "第一下沒有刪掉");

        PressAgain(window, first, trash + new Point(5, -4), after: 100, on: ListViewer(window).Presenter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "畫面還沒跟上時點的那一下沒有算");
    });

    // 第一下之後清單已經變成已讀，第二下會變成「標成未讀」
    [Fact]
    public Task DoubleClickMarkRead_LeavesItRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        DoubleClick(window, ActionButton(window, "同事 A", "標成已讀"));

        Assert.True(IsRead(window, "同事 A"), "連點兩下「標成已讀」，那一則變回未讀");
        Assert.Equal(0, desk.Services.Notifications.UnreadCount);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Delete_MovesToTrash_AndUndoRestoresTheReadState(bool wasRead) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        if (wasRead) center.MarkRead("demo", "1");
        await HeadlessApp.Until(() => Titles(window).Count == 2 && IsRead(window, "同事 A") == wasRead, "清單沒有準備好");

        Click(window, ActionButton(window, "同事 A", "刪除"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "刪除的那一則還在清單裡");
        var trashed = Assert.Single(center.Trash);
        Assert.Equal("1", trashed.Item.Id);
        Assert.Equal(wasRead, trashed.IsRead);
        Assert.Contains("已移到回收桶", Texts(window));

        Click(window, ButtonWith(window, "復原"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "按了「復原」沒有回到清單");
        Assert.Empty(center.Trash);
        Assert.Equal(wasRead, center.Inbox.Single(i => i.Item.Id == "1").IsRead);
        Assert.Equal(wasRead, IsRead(window, "同事 A"));
        Assert.DoesNotContain("已移到回收桶", Texts(window));
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "按了「復原」，焦點沒有移到移回來的那一則");
        Assert.DoesNotContain(":focus-visible", Item(window, "同事 A").Classes);
        Assert.Empty(_opened);
    });

    [Fact]
    public Task Keyboard_UndoFocusesTheRestoredItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, ActionButton(window, "同事 B", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "焦點沒有移到補上來的那一則");

        // 訊息列在清單下面，從清單往下按 Tab 就到：整則、勾選框、加星號、標成已讀、刪除，下一個是「復原」
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Tab);
        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "復原"), Focused(window));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "按了「復原」沒有回到清單");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 B"), "按了「復原」，焦點沒有移到移回來的那一則");
        Assert.Contains(":focus-visible", Item(window, "同事 B").Classes);
    });

    // 清單一長，用 Tab 走到清單下面的「復原」要按上百下，5 秒內走不到，所以 Ctrl+Z 等於按「復原」
    [Fact]
    public Task Keyboard_CtrlZ_UndoesTheDelete_InALongList() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(30, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 30, "收件夾沒有 30 則");
        center.MarkRead("demo", "i3");
        await HeadlessApp.Until(() => IsRead(window, "同事 i3"), "第 3 則沒有變成已讀");

        ActionButton(window, "同事 i3", "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => IsItem(Focused(window), "i4"), "焦點沒有移到補上來的那一則");
        Assert.Equal("i3", Assert.Single(center.Trash).Item.Id);
        Assert.True(UndoBar(window).IsOpen);

        Press(window, PhysicalKey.Z, Command);

        await HeadlessApp.Until(() => IsItem(Focused(window), "i3"), "按了 Ctrl+Z，焦點沒有移到移回來的那一則");
        Assert.False(UndoBar(window).IsOpen);
        Assert.Empty(center.Trash);
        Assert.Equal(30, center.Inbox.Count);
        Assert.True(center.Inbox.Single(i => i.Item.Id == "i3").IsRead);
        Assert.True(IsRead(window, "同事 i3"));
        Assert.Contains(":focus-visible", Item(window, "同事 i3").Classes);
        Assert.True(IsInView(Item(window, "同事 i3")), "移回來的那一則沒有捲進來");
        Assert.Equal(SystemText.Current.UndoKeys, UndoBar(window).ActionTip);
    });

    // 插件可以讓內文分兩行，清單上還是一行
    [Fact]
    public Task List_BodyWithALineBreak_StaysOneLine() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Mail, "1", "同事 A", "主旨\n內文開頭", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        window.UpdateLayout();

        var item = Item(window, "同事 A");
        var preview = item.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("preview"));
        Assert.Equal("主旨 內文開頭", preview.Text);
        Assert.Single(preview.TextLayout.TextLines);
        Assert.DoesNotContain("\n", AutomationProperties.GetName(item));
    });

    [Fact]
    public Task Search_MatchesTheBodyAsShown() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Mail, "1", "同事 A", "主旨\n內文開頭", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "2", "同事 B", "別的信", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Search(window, "主旨 內文");

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "照畫面上看到的文字搜尋，找不到那一則");
    });

    // 搜尋框自己的 Ctrl+Z 是復原打的字
    [Fact]
    public Task CtrlZ_InTheSearchBox_DoesNotUndoTheDelete() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "刪除的那一則還在清單裡");

        Search(window, "同事");
        Press(window, PhysicalKey.Z, Command);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Background);

        Assert.True(UndoBar(window).IsOpen);
        Assert.Equal("1", Assert.Single(center.Trash).Item.Id);
        Assert.Equal(["同事 B"], Titles(window));
    });

    // 按「刪除」的時候，那一則剛好在來源被刪掉了，清單還沒跟上。沒有東西移到回收桶，不能說「已移到回收桶」
    [Fact]
    public Task Delete_WhenNothingMoved_DoesNotSayItMoved() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var item = ListOf(desk).Rows.OfType<NotificationItemViewModel>().Single(i => i.ItemId == "1");

        center.Delete("demo", "1");
        item.DeleteCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.False(UndoBar(window).IsOpen);
        Assert.DoesNotContain("已移到回收桶", Texts(window));
        Assert.Empty(center.Trash);
        Assert.Equal(["同事 B"], Titles(window));
    });

    // 刪除之後、按「復原」之前，那一則在來源被刪掉了
    [Fact]
    public Task Undo_AfterTheItemIsGone_DoesNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "刪除的那一則還在清單裡");

        center.Delete("demo", "1");
        Click(window, ButtonWith(window, "復原"));
        await HeadlessApp.Until(() => !UndoBar(window).IsOpen, "按了「復原」，訊息列沒有關掉");

        Assert.DoesNotContain("已移到回收桶", Texts(window));
        Assert.Equal(["同事 B"], Titles(window));
        Assert.Empty(center.Trash);
        Assert.Equal("2", Assert.Single(center.Inbox).Item.Id);
    });

    [Fact]
    public Task MarkAllRead_MarksTheListRead_AndKeepsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Assert.DoesNotContain("未讀", Texts(window));

        Click(window, ButtonWith(window, "全部標成已讀"));

        await HeadlessApp.Until(() => Texts(window).Contains("未讀"), "全部標成已讀，「未讀」上還有數字");
        Assert.Equal(["同事 C", "同事 B", "同事 A"], Titles(window));
        Assert.All(["同事 A", "同事 B", "同事 C"], title => Assert.True(IsRead(window, title)));
        Assert.Equal(0, desk.Services.Notifications.UnreadCount);
        Assert.Empty(_opened);
        Assert.DoesNotContain("全部標成已讀", Texts(window));
    });

    // 按完「全部標成已讀」按鈕就藏起來，焦點要留在看得到的地方，下一次 Tab 才不會從視窗最前面開始
    [Fact]
    public Task Keyboard_MarkAllRead_FocusMovesToTheFirstItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        ButtonWith(window, "全部標成已讀").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Texts(window).Contains("未讀"), "全部標成已讀，「未讀」上還有數字");
        await HeadlessApp.Until(() => IsItem(Focused(window), "3"), "按了「全部標成已讀」，焦點沒有移到第一則");
        Assert.Contains(":focus-visible", Item(window, "同事 C").Classes);
        Assert.False(HasButton(window, "全部標成已讀"));
    });

    // 按下去的同時，清單上的通知都在來源被刪掉了
    [Fact]
    public Task Keyboard_MarkAllRead_EmptyList_FocusMovesToTheSearchBox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var markAllRead = ButtonWith(window, "全部標成已讀");
        markAllRead.Click += (_, _) =>
        {
            center.Delete("demo", "1");
            center.Delete("demo", "2");
        };

        markAllRead.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Texts(window).Contains("還沒有通知"), "清單沒有變成空的");
        await HeadlessApp.Until(() => Focused(window) == SearchBox(window), "按了「全部標成已讀」，清單是空的，焦點沒有移到搜尋框");
    });

    [Fact]
    public Task MarkAllRead_OnlyTheShownItems() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "3", "人事公告", "測試信箱的設定", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        ListOf(desk).Show(ListPlace.Plugin("demo", "示範插件"));
        Search(window, "測試");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "沒有只剩符合的那一則");

        Click(window, ButtonWith(window, "全部標成已讀"));

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "看得到的那一則沒有變成已讀");
        Assert.Equal(["2", "3"], center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());

        // 按下之後才到的
        Publish(desk, Demo, "4", "同事 D", "測試報告", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D", "同事 A"]), "新的通知沒有出現");
        Assert.False(IsRead(window, "同事 D"));

        // 按下去的瞬間剛到，畫面還來不及顯示的
        Publish(desk, Demo, "5", "同事 E", "測試結果", TimeSpan.Zero);
        ListOf(desk).MarkAllReadCommand.Execute(null);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 E", "同事 D", "同事 A"]), "剛到的通知沒有出現");
        Assert.True(IsRead(window, "同事 D"));
        Assert.False(IsRead(window, "同事 E"));
        Assert.Equal(["2", "3", "5"], center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());
    });

    [Fact]
    public Task OnlyUnread_HidesRead_ButKeepsWhatYouJustRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(4));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "4", "同事 D", "週報", TimeSpan.FromMinutes(1));
        center.MarkRead("demo", "4");
        await HeadlessApp.Until(() => Titles(window).Count == 4 && IsRead(window, "同事 D"), "清單沒有準備好");

        Click(window, FilterChip(window, ReadFilter.Unread));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C", "同事 B", "同事 A"]), "選了「未讀」，已讀的還在");

        // 自己標成已讀和點開的先留著，不然按下去那一則馬上不見
        Click(window, ActionButton(window, "同事 C", "標成已讀"));
        Click(window, Item(window, "同事 B"));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Title == "同事 B", "沒有打開閱讀畫面");
        ListOf(desk).Reading!.BackCommand.Execute(null);
        await HeadlessApp.Until(() => IsRead(window, "同事 C") && IsRead(window, "同事 B"), "沒有變成已讀");
        Assert.Equal(["同事 C", "同事 B", "同事 A"], Titles(window));

        // 插件說讀過的不算
        center.MarkRead("demo", "1");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C", "同事 B"]), "插件說讀過的那一則還在");

        ListOf(desk).Show(ListPlace.Plugin("demo", "示範插件"));
        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Titles(window).Count == 0, "換到別的地方再回來，剛讀過的還在");

        // 關掉再打開
        center.MarkUnread("demo", "4");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D"]), "變回未讀的那一則沒有出現");
        Click(window, ActionButton(window, "同事 D", "標成已讀"));
        await HeadlessApp.Until(() => IsRead(window, "同事 D"), "沒有變成已讀");
        Assert.Equal(["同事 D"], Titles(window));
        Click(window, FilterChip(window, ReadFilter.All));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "換回「全部」，已讀的沒有出現");
        Click(window, FilterChip(window, ReadFilter.Unread));
        await HeadlessApp.Until(() => Titles(window).Count == 0, "換回「全部」再選「未讀」，剛讀過的還在");
    });

    // 「已讀」只列已讀的。在這裡標成未讀的先留著，換選項才拿掉，不然按下去那一則馬上不見
    [Fact]
    public Task ReadFilter_ShowsOnlyRead_AndKeepsWhatYouMarkUnread() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        center.MarkRead("demo", "1");
        center.MarkRead("demo", "2");
        await HeadlessApp.Until(() => Titles(window).Count == 3 && IsRead(window, "同事 B"), "清單沒有準備好");
        Assert.True(FilterChip(window, ReadFilter.All).IsChecked);

        Click(window, FilterChip(window, ReadFilter.Read));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "選了「已讀」，未讀的還在");
        Assert.Equal(ReadFilter.Read, ListOf(desk).Filter);
        Assert.False(FilterChip(window, ReadFilter.All).IsChecked);
        Assert.False(HasButton(window, "全部標成已讀"));

        Click(window, ActionButton(window, "同事 B", "標成未讀"));
        await HeadlessApp.Until(() => !IsRead(window, "同事 B"), "沒有變成未讀");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));

        Click(window, FilterChip(window, ReadFilter.All));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "換回「全部」，沒有全部列出來");
        Click(window, FilterChip(window, ReadFilter.Read));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "換回「全部」再選「已讀」，剛標成未讀的還在");
    });

    // 和「設定」的 chip 一樣，三個選項 Tab 都會停
    [Fact]
    public Task Toolbar_TabOrder_FollowsWhatYouSee() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var selectAll = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ListSelectAll");

        SearchBox(window).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab);
        Assert.Same(selectAll, Focused(window));
        foreach (var filter in Enum.GetValues<ReadFilter>())
        {
            Press(window, PhysicalKey.Tab);
            Assert.Same(FilterChip(window, filter), Focused(window));
        }

        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "全部標成已讀"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 B"), Focused(window));

        FilterChip(window, ReadFilter.Unread).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Space);
        Assert.True(FilterChip(window, ReadFilter.Unread).IsChecked);
        Assert.Equal(ReadFilter.Unread, ListOf(desk).Filter);
    });

    // 和大部分 Windows 程式一樣，Ctrl+F 跳到搜尋框，已經打的字選起來，直接打就換掉。焦點在左側選單也可以
    [Fact]
    public Task CtrlF_GoesToTheSearchBox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "搜尋之後不是只有一則");

        Item(window, "同事 B").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(SearchBox(window), Focused(window));
        Assert.Equal("會議", SearchBox(window).SelectedText);

        NavRow(window, "所有通知").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(SearchBox(window), Focused(window));

        // 有勾選時搜尋框不能用
        Click(window, window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ListSelectAll"));
        var focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));
        ListOf(desk).ClearSelection();

        // 閱讀畫面開著時搜尋框藏起來了
        Click(window, Item(window, "同事 B"));
        await HeadlessApp.Until(() => ListOf(desk).IsReading, "沒有打開閱讀畫面");
        focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));

        // 在別的畫面不做事
        Click(window, NavRow(window, "設定"));
        focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));
    });

    // 「未讀」上是這個地方全部的未讀數，不管搜尋，沒有未讀就只寫「未讀」
    [Fact]
    public Task UnreadChip_CountsTheUnreadHere() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "3", "人事公告", "年底特休結算說明", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Assert.Equal("未讀 3", FilterChip(window, ReadFilter.Unread).Content);

        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "搜尋之後不是只有一則");
        Assert.Equal("未讀 3", FilterChip(window, ReadFilter.Unread).Content);

        ListOf(desk).Show(ListPlace.Plugin("mail", "信箱"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["人事公告"]), "信箱沒有那一則");
        Assert.Equal("未讀 1", FilterChip(window, ReadFilter.Unread).Content);

        Click(window, ButtonWith(window, "全部標成已讀"));
        await HeadlessApp.Until(() => Equals(FilterChip(window, ReadFilter.Unread).Content, "未讀"), "全部讀完了，「未讀」上還有數字");
    });

    [Fact]
    public Task OnlyUnread_MarkAllRead_KeepsThemInTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Click(window, FilterChip(window, ReadFilter.Unread));

        Click(window, ButtonWith(window, "全部標成已讀"));

        await HeadlessApp.Until(() => desk.Services.Notifications.UnreadCount == 0, "沒有全部標成已讀");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.All(["同事 A", "同事 B"], title => Assert.True(IsRead(window, title)));
    });

    [Fact]
    public Task OnlyUnread_StaysOnWhenChangingPlace() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(4));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "3", "人事公告", "年底特休結算說明", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "4", "週報", "這週的進度", TimeSpan.FromMinutes(1));
        center.MarkRead("demo", "2");
        center.MarkRead("mail", "4");
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");
        Click(window, FilterChip(window, ReadFilter.Unread));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["人事公告", "同事 A"]), "選了「未讀」，已讀的還在");

        ListOf(desk).Show(ListPlace.Plugin("mail", "信箱"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["人事公告"]), "換到信箱之後，已讀的出現了");
        Assert.Equal(ReadFilter.Unread, ListOf(desk).Filter);
        Assert.True(FilterChip(window, ReadFilter.Unread).IsChecked);

        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["人事公告", "同事 A"]), "換回所有通知之後，已讀的出現了");
    });

    [Fact]
    public Task Search_MatchesTitleOrBody_IgnoringCase_AfterAPause() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "Build passed", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "Release notes", "明天發布", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        Click(window, SearchBox(window));
        window.KeyTextInput("build");

        // 還在打字
        _time.Advance(TimeSpan.FromSeconds(0.1));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, Titles(window).Count);

        _time.Advance(TimeSpan.FromSeconds(0.1));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "停止打字 0.2 秒後沒有找內文");

        SearchBox(window).Text = "  RELEASE ";
        _time.Advance(TimeSpan.FromSeconds(0.2));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["Release notes"]), "沒有找標題");
    });

    [Fact]
    public Task Search_TypingAgain_StartsThePauseOver() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "Build passed", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "Release notes", "明天發布", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Click(window, SearchBox(window));

        window.KeyTextInput("b");
        _time.Advance(TimeSpan.FromSeconds(0.15));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.KeyTextInput("u");
        _time.Advance(TimeSpan.FromSeconds(0.15));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // 第一個字打完已經過了 0.3 秒，但是第二個字打完才過 0.15 秒
        Assert.Equal(3, Titles(window).Count);

        _time.Advance(TimeSpan.FromSeconds(0.05));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "停止打字 0.2 秒後沒有找");
        Assert.Equal("bu", ListOf(desk).SearchText);
    });

    // 搜尋框裡的 ✕ 是 Avalonia 內建的，打了字而且焦點在框裡才出現
    [Fact]
    public Task Search_ClearButtonClearsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "沒有只剩符合的那一則");
        var clear = SearchBox(window).GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible);
        Assert.Equal("清除搜尋", AutomationProperties.GetName(clear));

        Click(window, clear);

        Assert.Equal("", ListOf(desk).SearchText);
        _time.Advance(TimeSpan.FromSeconds(0.2));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "按了清除鈕，清單沒有恢復");
    });

    [Fact]
    public Task Search_EscClearsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "沒有只剩符合的那一則");

        Press(window, PhysicalKey.Escape);

        Assert.True(string.IsNullOrEmpty(SearchBox(window).Text));
        Assert.Equal("", ListOf(desk).SearchText);

        // 不用等 0.2 秒
        await HeadlessApp.Until(() => Titles(window).Count == 2, "按了 Esc，清單沒有馬上恢復");
    });

    [Fact]
    public Task Search_IsClearedWhenChangingPlace() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "沒有只剩符合的那一則");

        ListOf(desk).Show(ListPlace.Plugin("demo", "示範插件"));

        Assert.Equal("", ListOf(desk).SearchText);
        Assert.True(string.IsNullOrEmpty(SearchBox(window).Text));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "換了地方，搜尋還在");
        Assert.Contains("示範插件", Texts(window));
    });

    [Fact]
    public Task Search_NothingMatches_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Assert.DoesNotContain("找不到符合的通知", Texts(window));

        Search(window, "沒有這幾個字");

        await HeadlessApp.Until(() => Texts(window).Contains("找不到符合的通知"), "找不到的時候沒有說");
        Assert.Empty(Titles(window));
        Assert.DoesNotContain("還沒有通知", Texts(window));
    });

    [Fact]
    public Task Plugin_ShowsOnlyItsItems_ByTime_EvenWhenGroupedBySource() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        desk.Services.Settings.Update(s => s with { GroupBySource = true });
        Publish(desk, Mail, "1", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(15));
        Publish(desk, Demo, "2", "同事 C 在「專案公告」提到你", "這版的驗收清單麻煩看一下", TimeSpan.FromHours(1));
        Publish(desk, Demo, "3", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "4", "週報", "這週的進度", TimeSpan.FromHours(16) + TimeSpan.FromMinutes(40));
        desk.Services.Notifications.MarkRead("demo", "4");
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["示範插件", "信箱"]), "沒有依來源分段");

        ListOf(desk).Show(ListPlace.Plugin("demo", "示範插件"));

        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["今天", "昨天"]), "單一插件沒有依時間分段");
        Assert.Equal(["同事 A", "同事 C 在「專案公告」提到你", "週報"], Titles(window));
        Assert.Equal(["示範插件"], TextsWithClass(window, "heading"));
        Assert.Contains("未讀 2", Texts(window));
    });

    [Fact]
    public Task Empty_SaysNoNotificationsYet() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        Assert.Contains("還沒有通知", Texts(window));
        Assert.Empty(Titles(window));

        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Assert.DoesNotContain("還沒有通知", Texts(window));

        ListOf(desk).Show(ListPlace.Plugin("mail", "信箱"));
        await HeadlessApp.Until(() => Titles(window).Count == 0, "信箱裡出現了別的插件的通知");
        Assert.Contains("還沒有通知", Texts(window));

        // 還沒裝好、不知道連線 Id 的插件
        ListOf(desk).Show(ListPlace.Plugin(null, "還沒裝好的插件"));
        Assert.Contains("還沒有通知", Texts(window));
        Assert.Contains("還沒裝好的插件", Texts(window));
        Assert.Empty(Titles(window));
    });

    [Fact]
    public Task PluginPage_OpenWebsite_OpensTheConnectionsAddress() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;

        await EnableDemoAsync(desk.Services);
        ListOf(desk).Show(ListPlace.Plugin("demo", "示範插件"));
        await HeadlessApp.Until(() => WebsiteButton(window).IsVisible, "示範插件沒有「打開網頁」");
        HeadlessApp.SaveLook(window, "plugin-page-website.png");
        Click(window, WebsiteButton(window));
        Assert.Equal(new Uri("https://demo.example.com"), Assert.Single(_opened));

        // 改了設定，按鈕跟著改
        var values = new Dictionary<string, string>
        {
            ["server"] = "https://other.example.com/webmail", ["login"] = "password", ["account"] = "tester", ["scenario"] = "normal",
        };
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", values, new Dictionary<string, string> { ["password"] = "not-a-real-password" }));
        await HeadlessApp.Until(() => ListOf(desk).Website?.AbsoluteUri == "https://other.example.com/webmail", "網址沒有跟著設定改");

        // 所有通知、回收桶和沒有網址欄位的插件都沒有
        foreach (var place in new[] { ListPlace.All, ListPlace.Trash, ListPlace.Starred, ListPlace.Snoozed, ListPlace.Plugin("mail", "信箱"), ListPlace.Plugin(null, "還沒裝好的插件") })
        {
            ListOf(desk).Show(place);
            await HeadlessApp.Until(() => !WebsiteButton(window).IsVisible, $"{place.Title}出現了「打開網頁」");
        }
    });

    [Fact]
    public Task NewItemsWhileFiltering_FollowTheFilter() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(5));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Click(window, FilterChip(window, ReadFilter.Unread));
        Search(window, "測試");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "符合的那一則不見了");

        // 插件在自己的執行緒上送通知
        await Task.Run(() =>
        {
            Publish(desk, Demo, "2", "同事 B", "測試報告", TimeSpan.FromMinutes(1));
            Publish(desk, Demo, "3", "同事 C", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
            Publish(desk, Demo, "4", "同事 D", "測試資料", TimeSpan.FromMinutes(3));
            center.MarkRead("demo", "4");
        }, TestContext.Current.CancellationToken);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "新的通知沒有照篩選顯示");
        Assert.Equal(4, center.Inbox.Count);
    });

    // 例如插件的資料夾被手動刪掉了
    [Fact]
    public Task UnknownConnection_StillShownInAll() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var gone = Demo with { Id = "gone", Name = "刪掉的插件" };
        Publish(desk, gone, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "沒有插件的通知沒有出現");
        Assert.Equal(Geometry.Parse(Tray.Bell).Bounds, IconOf(window, "同事 A").Data!.Bounds);
        Assert.Equal(Geometry.Parse(Demo.Icon).Bounds, IconOf(window, "同事 B").Data!.Bounds);
        Assert.Contains("未讀 2", Texts(window));
    });

    [Fact]
    public Task ReadChange_ReusesTheSameItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        var before = Assert.Single(ListOf(desk).Groups.SelectMany(g => g.Items));
        var row = Item(window, "同事 A");

        desk.Services.Notifications.MarkRead("demo", "1");

        await HeadlessApp.Until(() => before.IsRead, "沒有變成已讀");
        Assert.Same(before, Assert.Single(ListOf(desk).Groups.SelectMany(g => g.Items)));
        Assert.Same(row, Item(window, "同事 A"));
    });

    // 補漏一次送來很多則時，通知中心每一則都觸發一次 Changed。畫面執行緒還沒空處理之前的變化，清單只重算一次
    [Fact]
    public Task ManyChangesInARow_RefreshTheListOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var center = desk.Services.Notifications;
        var list = ListOf(desk);
        Publish(desk, Demo, "0", "同事 0", "測試環境好了，可以看了", TimeSpan.FromMinutes(30));
        await HeadlessApp.Until(() => list.Rows.OfType<NotificationItemViewModel>().Count() == 1, "清單沒有那一則");
        var refreshes = 0;
        list.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NotificationsViewModel.UnreadText)) refreshes++;
        };

        for (var i = 1; i <= 20; i++) Publish(desk, Demo, $"{i}", $"同事 {i}", "明天會議改到下午三點", TimeSpan.FromMinutes(30 - i));
        center.MarkRead("demo", "0");
        center.MoveToTrash("demo", "5");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, refreshes);
        Assert.Equal(
            [.. Enumerable.Range(0, 21).Reverse().Where(i => i != 5).Select(i => $"同事 {i}")],
            list.Rows.OfType<NotificationItemViewModel>().Select(i => i.Title).ToList());
        Assert.Equal("未讀 19", list.UnreadText);
        Assert.True(list.Rows.OfType<NotificationItemViewModel>().Single(i => i.ItemId == "0").IsRead);
    });

    // 設計 §16 第 22 項
    [Fact(Explicit = true)]
    public Task MarkRead_With4000LongItems_UpdatesWithin100ms() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 2000, body: new string('字', 1000));
        await using var desk = Open(seenWelcome: true);
        var list = ListOf(desk);
        await HeadlessApp.Until(() => list.Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        Assert.Equal(2000, desk.Services.Notifications.Trash.Count);

        const int Rounds = 10;
        var watch = new System.Diagnostics.Stopwatch();
        var total = TimeSpan.Zero;
        foreach (var item in list.Groups.SelectMany(g => g.Items).Take(Rounds).ToList())
        {
            Assert.False(item.IsRead);
            watch.Restart();
            item.ToggleReadCommand.Execute(null);
            while (!item.IsRead)
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "10 秒內沒有變成已讀");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }

            total += watch.Elapsed;
        }

        // 用 --output Detailed 才看得到
        var average = total.TotalMilliseconds / Rounds;
        TestContext.Current.TestOutputHelper?.WriteLine($"標成已讀到畫面變化平均 {average:F1} ms");
        Assert.True(average < 100, $"標成已讀到畫面變化平均 {average:F1} ms。");
    });

    // 設計沒有定門檻，300 ms 是 Task 7c 定的
    // 測試的電腦忙起來時差很多，所以看中位數
    [Fact(Explicit = true)]
    public Task ShowList_With2000LongItems_TakesUnder300ms() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: new string('字', 1000));
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var list = ListOf(desk);
        await HeadlessApp.Until(() => list.Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        LayOut(window);

        const int Rounds = 5;
        var watch = new System.Diagnostics.Stopwatch();
        var opening = new List<double>();
        var fromTrash = new List<double>();
        var clearing = new List<double>();
        for (var round = 0; round < Rounds; round++)
        {
            window.ViewModel.CurrentPage = Page.Settings;
            LayOut(window);
            watch.Restart();
            window.ViewModel.CurrentPage = Page.Notifications;
            LayOut(window);
            opening.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal("同事 i1", Titles(window)[0]);

            list.Show(ListPlace.Trash);
            LayOut(window);
            Assert.Empty(Items(window));
            watch.Restart();
            list.Show(ListPlace.All);
            LayOut(window);
            fromTrash.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal("同事 i1", Titles(window)[0]);

            Search(window, "i1999");
            await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 i1999"]), "沒有只剩符合的那一則");
            watch.Restart();
            Press(window, PhysicalKey.Escape);
            LayOut(window);
            clearing.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(2000, list.Groups.Sum(g => g.Items.Count));
            Assert.Equal("同事 i1", Titles(window)[0]);
        }

        // 用 --output Detailed 才看得到
        var summary = string.Join('\n', Describe("從設定切到「通知」畫面", opening), Describe("從回收桶切回所有通知", fromTrash), Describe("按 Esc 清掉搜尋", clearing));
        TestContext.Current.TestOutputHelper?.WriteLine(summary);
        Assert.True(Median(opening) <= 300, summary);
        Assert.True(Median(fromTrash) <= 300, summary);
        Assert.True(Median(clearing) <= 300, summary);

        static void LayOut(Window window)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        static double Median(List<double> times) => times.Order().ElementAt(times.Count / 2);

        static string Describe(string action, List<double> times) =>
            $"{action}：中位數 {Median(times):F1} ms，平均 {times.Average():F1} ms（{string.Join("、", times.Select(t => $"{t:F1}"))}）";
    });

    [Fact]
    public Task ManyItems_BuildsOnlyTheVisibleRows() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        window.UpdateLayout();

        var built = Items(window, includeHidden: true).Count();
        Assert.True(built < 100, $"2000 則建了 {built} 列。");
        Assert.Equal(["今天"], Groups(window));
        Assert.Equal("同事 i1", Titles(window)[0]);

        // 沒建的列也算在捲動的範圍裡，捲到最下面看得到最後一則
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        Assert.True(IsInView(Item(window, "同事 i2000")), "捲到最下面，看不到最後一則");
    });

    // 每一則有整則、勾選框、加星號、標成已讀、刪除五個地方可以停。一路按 Tab 往下，不能跳回前面，也不能跑出清單
    [Fact]
    public Task Keyboard_ReachesTheLastOfManyItems() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        TabTo(window, Item(window, "同事 i1"));

        var reached = 1;
        for (var presses = 0; reached < 300; presses++)
        {
            Assert.True(presses < 5 * 300, $"按了 {presses} 次 Tab，停在第 {reached} 則");
            Press(window, PhysicalKey.Tab);
            var at = Focused(window) is Control { DataContext: NotificationItemViewModel item } ? int.Parse(item.ItemId[1..]) : 0;
            Assert.True(at == reached || at == reached + 1, $"焦點從第 {reached} 則跳到{(at == 0 ? "清單外面" : $"第 {at} 則")}");
            reached = at;
        }

        Assert.Same(Item(window, "同事 i300"), Focused(window));
        Assert.True(IsInView(Item(window, "同事 i300")), "焦點走到最後一則，但是那一則沒有捲進來");
    });

    [Fact]
    public Task Keyboard_ShiftTab_ReachesTheFirstOfManyItems() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        ActionButton(window, "同事 i300", "刪除").Focus(NavigationMethod.Tab);

        var reached = 300;
        for (var presses = 0; reached > 1 || !IsItem(Focused(window), "i1"); presses++)
        {
            Assert.True(presses < 5 * 300, $"按了 {presses} 次 Shift+Tab，停在第 {reached} 則");
            Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            var at = Focused(window) is Control { DataContext: NotificationItemViewModel item } ? int.Parse(item.ItemId[1..]) : 0;
            Assert.True(at == reached || at == reached - 1, $"焦點從第 {reached} 則跳到{(at == 0 ? "清單外面" : $"第 {at} 則")}");
            reached = at;
        }

        Assert.True(IsInView(Item(window, "同事 i1")), "焦點走到第一則，但是那一則沒有捲進來");
    });

    // 新建和重複使用的列不一定照順序排在畫面物件裡，Tab 還是要照畫面上由上到下的順序
    [Fact]
    public Task Keyboard_TabOrderFollowsTheScreen_AfterTheListChanges() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "4", "人事公告", "年底特休結算說明", TimeSpan.FromMinutes(4));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");

        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "刪除的那一則還在清單裡");
        Click(window, ButtonWith(window, "復原"));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "按了「復原」沒有回到清單");
        Assert.Equal(["同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));

        Publish(desk, Mail, "5", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 5, "新的通知沒有出現");
        Assert.Equal(["同事 D", "同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));

        desk.Services.Settings.Update(s => s with { GroupBySource = true });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["信箱", "示範插件"]), "沒有依來源分段");
        Assert.Equal(["同事 D", "同事 B", "人事公告", "同事 A", "同事 C"], TabOrder(window));

        desk.Services.Settings.Update(s => s with { GroupBySource = false });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["今天"]), "沒有改回依時間");
        Assert.Equal(["同事 D", "同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));
    });

    // 清單的頭尾接回清單外面的控制項。新通知的那一列排在畫面物件的最後面，照畫面物件的順序走會走錯
    [Fact]
    public Task Keyboard_LeavesTheListAtBothEnds() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Click(window, ActionButton(window, "同事 B", "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "刪除的那一則還在清單裡");
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D", "同事 A", "同事 C"]), "新的通知沒有出現");

        ActionButton(window, "同事 C", "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "復原"), Focused(window));

        Item(window, "同事 D").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ButtonWith(window, "全部標成已讀"), Focused(window));

        // 從清單外面進來，落在畫面上的第一則和最後一則
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 D"), Focused(window));
        ButtonWith(window, "復原").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ActionButton(window, "同事 C", "刪除"), Focused(window));
    });

    // 焦點在最後一個建好的列的「刪除」，再把清單捲回最上面：那一列還留著，下一列還沒建出來
    [Fact]
    public Task Delete_FocusMovesToTheNextItem_EvenIfItWasNotBuiltYet() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        var rows = ListOf(desk).Rows;
        var lastBuilt = Items(window).First().FindAncestorOfType<VirtualizingStackPanel>()!.LastRealizedIndex;
        var deleted = (NotificationItemViewModel)rows[lastBuilt];
        var next = (NotificationItemViewModel)rows[lastBuilt + 1];
        var delete = ActionButton(window, deleted.Title, "刪除");
        delete.Focus(NavigationMethod.Tab);
        window.UpdateLayout();
        ListViewer(window).Offset = default;
        window.UpdateLayout();
        Assert.Same(delete, Focused(window));
        Assert.DoesNotContain(next.Title, Titles(window));

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsItem(Focused(window), next.ItemId), "刪除後焦點沒有移到下一則");
        Assert.True(IsInView(Item(window, next.Title)), "焦點移到下一則，但是那一則沒有捲進來");
        Assert.Contains(":focus-visible", Item(window, next.Title).Classes);
        Assert.Equal(deleted.ItemId, Assert.Single(desk.Services.Notifications.Trash).Item.Id);
    });

    // 方向鍵、Home、End 和只建看得到的列之前一樣什麼都不做，PageDown、PageUp 一樣捲一頁
    // Avalonia 的 ItemsControl 按這幾個鍵會一列一列往下找能給焦點的列，每找一列就建一列
    [Fact]
    public Task ArrowKeys_InTheList_DoNotMoveOrBuildEveryRow() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        var list = Items(window).First().FindAncestorOfType<ItemsControl>()!;
        var prepared = 0;
        list.ContainerPrepared += (_, _) => prepared++;

        foreach (var key in new[] { PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.ArrowLeft, PhysicalKey.ArrowRight, PhysicalKey.Home, PhysicalKey.End, PhysicalKey.PageDown, PhysicalKey.PageUp })
        {
            ListViewer(window).Offset = new Vector(0, 200);
            window.UpdateLayout();
            var item = Item(window, "同事 i5");
            item.Focus(NavigationMethod.Tab);
            window.UpdateLayout();
            var before = ListViewer(window).Offset.Y;
            prepared = 0;

            Press(window, key);
            window.UpdateLayout();

            Assert.Same(item, Focused(window));
            Assert.True(prepared <= 30, $"按 {key} 建了 {prepared} 列");
            var after = ListViewer(window).Offset.Y;
            if (key == PhysicalKey.PageDown) Assert.True(after > before, "按 PageDown 沒有往下捲一頁");
            else if (key == PhysicalKey.PageUp) Assert.True(after < before, "按 PageUp 沒有往上捲一頁");
            else Assert.Equal(before, after);
        }
    });

    // 一次進來的通知比畫面上原本的還多時（分段標題和兩則，進來四則），清單會整份換掉，焦點要留在原來那一則的同一個按鈕
    [Fact]
    public Task ManyNewItemsAtOnce_KeepTheFocusWhereItWas() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var delete = ActionButton(window, "同事 B", "刪除");
        TabTo(window, delete);

        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.Zero);
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        Publish(desk, Demo, "5", "同事 E", "下週的值班表", TimeSpan.Zero);
        Publish(desk, Demo, "6", "同事 F", "午餐訂便當", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 6, "新的通知沒有出現");

        var focused = Assert.IsAssignableFrom<Button>(Focused(window));
        Assert.Equal("同事 B", Assert.IsType<NotificationItemViewModel>(focused.DataContext).Title);
        Assert.Equal("刪除", AutomationProperties.GetName(focused));
        Assert.Contains(":focus-visible", focused.Classes);
    });

    // 「復原」沒出現時清單是視窗裡最後一個能按的。從側邊第一個按鈕按 Shift+Tab 會繞到最後，要落在最後一則，不是最後建出來的那一列
    [Fact]
    public Task ShiftTab_WrappingFromTheTopOfTheWindow_LandsOnTheLastItem() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        Assert.DoesNotContain("同事 i2000", Titles(window));
        var first = Assert.IsAssignableFrom<Control>(FocusManager.FindFirstFocusableElement(window));
        first.Focus(NavigationMethod.Tab);

        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);

        var focused = Assert.IsAssignableFrom<Button>(Focused(window));
        Assert.Equal("同事 i2000", Assert.IsType<NotificationItemViewModel>(focused.DataContext).Title);
        Assert.Equal("刪除", AutomationProperties.GetName(focused));
        Assert.True(IsInView(Item(window, "同事 i2000")), "焦點移到最後一則，但是那一則沒有捲進來");
    });

    // 焦點所在的那一則捲到很遠的地方，那一列不會被拿去給別則用，按 Enter 刪的還是原來那一則
    [Fact]
    public Task Focus_StaysOnItsItem_WhenScrolledFarAway() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        var first = (NotificationItemViewModel)ListOf(desk).Rows[1];
        var second = (NotificationItemViewModel)ListOf(desk).Rows[2];
        var delete = ActionButton(window, first.Title, "刪除");
        delete.Focus(NavigationMethod.Tab);
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        Assert.True(IsInView(Item(window, "同事 i300")), "清單沒有捲到最下面");
        Assert.Same(delete, Focused(window));
        Assert.Same(first, delete.DataContext);

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsItem(Focused(window), second.ItemId), "刪除後焦點沒有移到下一則");
        Assert.True(IsInView(Item(window, second.Title)), "焦點移到下一則，但是那一則沒有捲進來");
        Assert.Equal(first.ItemId, Assert.Single(desk.Services.Notifications.Trash).Item.Id);
    });

    // 刪除後把清單捲到最下面再按「復原」，移回來的那一則在畫面外，還沒建出來
    [Fact]
    public Task Undo_ScrollsTheRestoredItemIntoView_AndFocusesIt() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        Click(window, ActionButton(window, "同事 i1", "刪除"));
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 299, "刪除的那一則還在清單裡");
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        Assert.DoesNotContain("同事 i3", Titles(window));

        Click(window, ButtonWith(window, "復原"));

        await HeadlessApp.Until(() => IsItem(Focused(window), "i1"), "按了「復原」，焦點沒有移到移回來的那一則");
        Assert.True(IsInView(Item(window, "同事 i1")), "移回來的那一則沒有捲進來");
        Assert.Empty(desk.Services.Notifications.Trash);
    });

    [Fact]
    public Task Appearance_ChangesAtOnce_AndAfterRestart() => HeadlessApp.RunAsync(async () =>
    {
        var chosen = new Appearance(LookStyle.Lines, ColorMode.Dark, AccentColor.Coral);
        await using (var desk = Open())
        {
            Assert.Contains("cards", desk.Window.Classes);

            desk.Services.Settings.Update(s => s with { Appearance = chosen });

            await HeadlessApp.Until(() => desk.Window.Classes.Contains("lines"), "換了風格，視窗沒有馬上變");
            ExpectLook(desk.Window, chosen);
        }

        await using (var restarted = Open())
            ExpectLook(restarted.Window, chosen);
    });

    [Fact]
    public Task Keyboard_CanMarkAnItemAsRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, ActionButton(window, "同事 A", "標成已讀"));

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "用鍵盤按「標成已讀」沒有作用");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Empty(_opened);
    });

    // 用鍵盤一則一則刪除，不用每次從左側重新按 Tab。新通知進來也不能打斷
    [Fact]
    public Task Keyboard_StaysInTheList_AfterDeletingItems() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        TabTo(window, ActionButton(window, "同事 B", "刪除"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "用鍵盤按「刪除」沒有作用");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "焦點沒有移到補上來的那一則");

        var focused = Focused(window);
        await Task.Run(() => Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero), TestContext.Current.CancellationToken);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "新的通知沒有出現");
        Assert.Same(focused, Focused(window));

        // 最後一則刪掉了，焦點移到上一則
        TabTo(window, ActionButton(window, "同事 C", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "最後一則刪掉了，焦點沒有移到上一則");

        // 全部刪掉了，焦點停在標題
        TabTo(window, ActionButton(window, "同事 A", "刪除"));
        Press(window, PhysicalKey.Enter);
        TabTo(window, ActionButton(window, "同事 D", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("所有通知"), "全部刪掉了，焦點不在標題");
        Assert.Empty(_opened);
        Assert.Equal(4, desk.Services.Notifications.Trash.Count);
    });

    [Fact]
    public Task Trash_ShowsTrashedItemsFromEveryPlugin() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins());
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "2", "人事公告", "年底特休結算說明", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        center.MarkRead("demo", "1");
        center.MoveToTrash("demo", "1");
        center.MoveToTrash("mail", "2");

        ListOf(desk).Show(ListPlace.Trash);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["人事公告", "同事 A"]), "回收桶沒有兩個插件刪掉的通知");
        Assert.Contains("回收桶", Texts(window));
        Assert.False(FilterChip(window, ReadFilter.Unread).IsEffectivelyVisible);

        // 圓點和粗體和收件夾一樣
        Assert.Equal(FontWeight.SemiBold, TitleOf(window, "人事公告").FontWeight);
        Assert.Equal(FontWeight.Normal, TitleOf(window, "同事 A").FontWeight);
        Assert.Equal(1, DotOf(window, "人事公告").Opacity);
        Assert.Equal(0, DotOf(window, "同事 A").Opacity);

        Assert.Equal(["移回收件夾", "永久刪除"], RowButtons(window, "同事 A"));
        Assert.All(RowButtonControls(window, "同事 A"), b => Assert.Contains("flat", b.Classes));

        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "收件夾出現了回收桶的通知");
        Assert.Equal(["加星號", "標成已讀", "刪除"], RowButtons(window, "同事 C"));
    });

    [Fact]
    public Task Trash_NoticeOnlyWhenNotEmpty() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");
        Assert.DoesNotContain(TrashNotice, Texts(window));

        ListOf(desk).Show(ListPlace.Trash);

        await HeadlessApp.Until(() => Texts(window).Contains("回收桶是空的"), "回收桶是空的，沒有說");
        Assert.DoesNotContain(TrashNotice, Texts(window));
        Assert.False(HasButton(window, "清空回收桶"));

        desk.Services.Notifications.MoveToTrash("demo", "1");
        await HeadlessApp.Until(() => Texts(window).Contains(TrashNotice), "回收桶有通知了，沒有顯示提示");
        Assert.True(HasButton(window, "清空回收桶"));
        Assert.Contains("flat", ButtonWith(window, "清空回收桶").Classes);

        // 搜尋找不到，回收桶還是有通知
        Search(window, "沒有這幾個字");
        await HeadlessApp.Until(() => Texts(window).Contains("找不到符合的通知"), "找不到的時候沒有說");
        Assert.Contains(TrashNotice, Texts(window));

        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Texts(window).Contains("還沒有通知"), "換回所有通知，清單不對");
        Assert.DoesNotContain(TrashNotice, Texts(window));
        Assert.False(HasButton(window, "清空回收桶"));
    });

    [Fact]
    public Task Trash_HasNoUnreadFilterOrMarkAllRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        center.MarkRead("demo", "2");
        center.MoveToTrash("demo", "1");
        center.MoveToTrash("demo", "2");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "清單沒有準備好");
        Click(window, FilterChip(window, ReadFilter.Unread));

        ListOf(desk).Show(ListPlace.Trash);

        // 收件夾選了「未讀」，回收桶還是全部列出來
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "回收桶裡已讀的沒有出現");
        Assert.False(FilterChip(window, ReadFilter.Unread).IsEffectivelyVisible);
        Assert.False(HasButton(window, "全部標成已讀"));
        Assert.True(SearchBox(window).IsEffectivelyVisible);

        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "換回所有通知，清單不對");
        Assert.Equal(ReadFilter.Unread, ListOf(desk).Filter);
        Assert.True(FilterChip(window, ReadFilter.Unread).IsEffectivelyVisible);
        Assert.True(HasButton(window, "全部標成已讀"));
    });

    [Fact]
    public Task RestoreFromTrash_GoesBackToTheInbox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        center.MarkRead("demo", "1");
        center.MoveToTrash("demo", "1");
        center.MoveToTrash("demo", "2");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B"]), "回收桶沒有準備好");

        Click(window, TrashButton(window, "同事 A", "移回收件夾"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "移回收件夾的那一則還在回收桶");
        var restored = Assert.Single(center.Inbox);
        Assert.Equal("1", restored.Item.Id);
        Assert.True(restored.IsRead);
        Assert.Equal("2", Assert.Single(center.Trash).Item.Id);
        Assert.False(UndoBar(window).IsOpen);
        Assert.Empty(_opened);

        ListOf(desk).Show(ListPlace.All);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "移回來的那一則不在收件夾");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeleteForever_AsksFirst(bool confirm) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "回收桶沒有準備好");

        Click(window, TrashButton(window, "同事 A", "永久刪除"));

        var dialog = await ConfirmDialogAsync(window);
        Assert.Contains("要永久刪除這則通知嗎？", Texts(dialog));
        Assert.Contains("刪除後找不回來。", Texts(dialog));
        Assert.Equal(["刪除", "取消"], DialogButtons(dialog).Select(b => b.Content as string));
        Assert.Single(center.Trash);

        Click(dialog, ButtonWith(dialog, confirm ? "刪除" : "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
        if (confirm)
        {
            await HeadlessApp.Until(() => Titles(window).Count == 0, "永久刪除的那一則還在回收桶");
            Assert.Empty(center.Trash);
            Assert.Equal("2", Assert.Single(center.Inbox).Item.Id);
        }
        else
        {
            Assert.Equal(["同事 A"], Titles(window));
            Assert.Equal("1", Assert.Single(center.Trash).Item.Id);
            Assert.Equal("2", Assert.Single(center.Inbox).Item.Id);
        }
    });

    [Fact]
    public Task EmptyTrash_AsksWithTheCount_EvenWhenSearching() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.FromMinutes(4));
        center.MoveToTrash("demo", "1");
        center.MoveToTrash("demo", "2");
        center.MoveToTrash("demo", "3");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "回收桶沒有三則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "沒有只剩符合的那一則");

        Click(window, ButtonWith(window, "清空回收桶"));

        var dialog = await ConfirmDialogAsync(window);
        Assert.Contains("要永久刪除回收桶裡的 3 則通知嗎？", Texts(dialog));
        Assert.Contains("刪除後找不回來。", Texts(dialog));
        Assert.Equal(["刪除", "取消"], DialogButtons(dialog).Select(b => b.Content as string));

        Click(dialog, ButtonWith(dialog, "刪除"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).Count == 0, "清空之後回收桶還有通知");
        Assert.Empty(center.Trash);
        Assert.Equal("4", Assert.Single(center.Inbox).Item.Id);
        Assert.DoesNotContain(TrashNotice, Texts(window));

        // 「清空回收桶」跟著提示不見了，焦點停在標題
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("回收桶"), "清空之後焦點不在標題");
    });

    // 確認視窗開著的時候，每小時的整理可能把到期的收件夾通知移進回收桶。確認視窗沒有算到那一則，不能跟著永久刪除
    [Fact]
    public Task EmptyTrash_DeletesOnlyWhatTheDialogCounted() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        center.MoveToTrash("demo", "1");
        center.MoveToTrash("demo", "2");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).Count == 2, "回收桶沒有兩則");

        Click(window, ButtonWith(window, "清空回收桶"));
        var dialog = await ConfirmDialogAsync(window);
        Assert.Contains("要永久刪除回收桶裡的 2 則通知嗎？", Texts(dialog));
        center.MoveToTrash("demo", "3");
        Click(dialog, ButtonWith(dialog, "刪除"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).SequenceEqual(["同事 C"]), "確認視窗開著時移進回收桶的那一則不見了");
        Assert.Equal("3", Assert.Single(center.Trash).Item.Id);
        Assert.Empty(center.Inbox);
    });

    [Fact]
    public Task EmptyTrash_Cancel_KeepsEverything() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "回收桶沒有那一則");
        var empty = ButtonWith(window, "清空回收桶");
        TabTo(window, empty);
        Press(window, PhysicalKey.Enter);

        var dialog = await ConfirmDialogAsync(window);
        Assert.Contains("要永久刪除回收桶裡的 1 則通知嗎？", Texts(dialog));

        // 只送按下去：視窗按下去就關了，放開的按鍵送不進去
        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了 Esc，確認視窗沒有關掉");
        await HeadlessApp.Until(() => Focused(window) == empty, "取消之後焦點沒有回到「清空回收桶」");
        Assert.Contains(":focus-visible", empty.Classes);
        Assert.Single(center.Trash);
        Assert.Equal(["同事 A"], Titles(window));
    });

    [Fact]
    public Task ClickTrashItem_OpensTheReadingScreen_AndStaysInTrash() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "回收桶沒有那一則");

        Click(window, Item(window, "同事 A"));

        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsInTrash: true, Title: "同事 A" }, "沒有打開閱讀畫面");
        Assert.Empty(_opened);
        ListOf(desk).Reading!.BackCommand.Execute(null);
        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "打開的那一則沒有變成已讀");
        Assert.Equal(["同事 A"], Titles(window));
        Assert.Equal(ListKind.Trash, ListOf(desk).Place.Kind);
        Assert.True(Assert.Single(center.Trash).IsRead);
        Assert.Empty(center.Inbox);
    });

    [Fact]
    public Task ConfirmDialog_DeleteIsNotTheDefault() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        center.MoveToTrash("demo", "1");
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "回收桶沒有那一則");
        var deleteForever = TrashButton(window, "同事 A", "永久刪除");
        TabTo(window, deleteForever);
        Press(window, PhysicalKey.Enter);

        var dialog = await ConfirmDialogAsync(window);
        var buttons = DialogButtons(dialog);
        Assert.Equal(["刪除", "取消"], buttons.Select(b => b.Content as string));
        Assert.False(buttons[0].IsDefault);
        Assert.True(buttons[1].IsCancel);

        // Windows 11 的對話框：按鈕靠右、一樣寬，主要按鈕在左
        dialog.UpdateLayout();
        HeadlessApp.SaveLook(dialog, "dialog-confirm.png");
        var (confirm, cancel) = (buttons[0].TranslatePoint(default, dialog)!.Value, buttons[1].TranslatePoint(default, dialog)!.Value);
        Assert.Equal(buttons[0].Bounds.Width, buttons[1].Bounds.Width);
        Assert.True(buttons[0].Bounds.Width >= 116, $"按鈕只有 {buttons[0].Bounds.Width} 寬");
        Assert.True(confirm.X < cancel.X);
        Assert.Equal(dialog.ClientSize.Width - 24, cancel.X + buttons[1].Bounds.Width, 1);

        // 只送按下去：刪除了的話視窗會關掉，放開的按鍵送不進去
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Same(dialog, Assert.Single(window.OwnedWindows));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，確認視窗沒有關掉");
        Assert.Single(center.Trash);

        // 取消之後回到原本的「永久刪除」，用鍵盤的人不用重新找
        await HeadlessApp.Until(() => Focused(window) == deleteForever, "取消之後焦點沒有回到「永久刪除」");
        Assert.Contains(":focus-visible", deleteForever.Classes);
    });

    // 每則是整則、移回收件夾、永久刪除。動作之後那一則離開回收桶，焦點和收件夾的「刪除」一樣移到下一則
    [Fact]
    public Task Keyboard_Trash_TabsThroughBothButtons_AndFocusMovesOn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        foreach (var id in new[] { "1", "2", "3" }) center.MoveToTrash("demo", id);
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B", "同事 C"]), "回收桶沒有準備好");

        // 「清空回收桶」在清單上面，和清單前後相接
        TabTo(window, ButtonWith(window, "清空回收桶"));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 A"), Focused(window));
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ButtonWith(window, "清空回收桶"), Focused(window));
        Press(window, PhysicalKey.Tab);

        Press(window, PhysicalKey.Tab);
        Assert.Same(SelectBox(window, "同事 A"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(TrashButton(window, "同事 A", "移回收件夾"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(TrashButton(window, "同事 A", "永久刪除"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 B"), Focused(window));
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(TrashButton(window, "同事 A", "永久刪除"), Focused(window));

        // 永久刪除中間那一則，焦點移到下一則
        TabTo(window, TrashButton(window, "同事 B", "永久刪除"));
        Press(window, PhysicalKey.Enter);
        var dialog = await ConfirmDialogAsync(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "永久刪除的那一則還在");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "永久刪除之後，焦點沒有移到下一則");
        Assert.Contains(":focus-visible", Item(window, "同事 C").Classes);

        // 移回最後一則，焦點移到上一則
        TabTo(window, TrashButton(window, "同事 C", "移回收件夾"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "移回收件夾的那一則還在");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "移回收件夾之後，焦點沒有移到上一則");

        // 最後一則也永久刪除了，焦點停在標題
        TabTo(window, TrashButton(window, "同事 A", "永久刪除"));
        Press(window, PhysicalKey.Enter);
        dialog = await ConfirmDialogAsync(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("回收桶"), "回收桶空了，焦點不在標題");
        Assert.Empty(center.Trash);
        Assert.Equal("3", Assert.Single(center.Inbox).Item.Id);
    });

    [Fact]
    public Task ClickRestoreInPlace_RestoresOneAfterAnother() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        ClickInPlace(window, TrashButton(window, "同事 A", "移回收件夾"), times: 2);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "停在原地點兩下「移回收件夾」，沒有移回兩則");
        Assert.Equal(["1", "2"], desk.Services.Notifications.Inbox.Select(i => i.Item.Id).Order());
    });

    // 永久刪除找不回來，一定要先問，連點兩下也只問第一下按的那一則
    [Fact]
    public Task DoubleClickDeleteForever_AsksOnce_AboutThatItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        DoubleClick(window, TrashButton(window, "同事 B", "永久刪除"));

        var dialog = await ConfirmDialogAsync(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).SequenceEqual(["同事 A", "同事 C"]), "永久刪除的不是第一下按的那一則");
    });

    [Fact]
    public Task HiddenWindow_DoesNotUpdateTimes_UntilShownAgain() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.Zero);
        await HeadlessApp.Until(() => Times(window).SequenceEqual(["剛剛"]), "清單沒有那一則");

        window.Hide();
        _time.Advance(TimeSpan.FromMinutes(1));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(["剛剛"], Times(window, includeHidden: true));

        window.Show();
        Assert.Equal(["1 分鐘前"], Times(window));
    });

    // 插件作者沒有跑檢查的話，寫壞的圖示也會送進來。主視窗要打得開，改用鈴鐺
    [Theory]
    [InlineData("M0 0 L1e")]
    [InlineData("M4 4 V 1e1")]
    [InlineData("M4")]
    [InlineData("M0 0h512v512H0z")]
    [InlineData("<path d=\"M4 4h16\"/>")]
    public Task BrokenIcon_IsReplacedByTheBell(string icon) => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Icon = icon, AccentColor = "#185FA5" } });
        await using var desk = Open(folder);
        Publish(desk, Mail, "1", "同事 B", "明天會議改到下午三點", TimeSpan.Zero);

        await HeadlessApp.Until(() => Titles(desk.Window).Count == 1, "清單沒有那一則");
        Assert.Equal(Geometry.Parse(Tray.Bell).Bounds, IconOf(desk.Window, "同事 B").Data!.Bounds);
    });

    [Fact]
    public Task FirstStart_ExplainsWhereTheIconIs() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = Open())
        {
            Assert.Contains(desk.Window.FindControl<Control>("Welcome")!.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains(Welcome) == true);
            Assert.True(desk.Window.FindControl<Control>("Welcome")!.IsEffectivelyVisible);

            Click(desk.Window, ButtonWith(desk.Window.FindControl<Control>("Welcome")!, "知道了"));

            Assert.False(desk.Window.FindControl<Control>("Welcome")!.IsEffectivelyVisible);
            Assert.True(desk.Services.Settings.Current.HasSeenWelcome);
        }

        await using (var restarted = Open())
            Assert.False(restarted.Window.FindControl<Control>("Welcome")!.IsEffectivelyVisible);
    });

    // 點了合併的通知或補漏的通知。視窗按 X 只是收起來，上次停在別頁的話要換回來
    [Fact]
    public Task ListRequest_ShowsTheNotificationsPage() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Click(window, NavRow(window, "回收桶"));
        Click(window, NavRow(window, "設定"));
        Assert.False(window.GetVisualDescendants().OfType<NotificationsView>().Single().IsEffectivelyVisible);

        window.ViewModel.ShowList();

        Assert.True(window.GetVisualDescendants().OfType<NotificationsView>().Single().IsEffectivelyVisible);
        Assert.True(NavRow(window, "所有通知").IsChecked);
        Assert.False(NavRow(window, "設定").IsChecked);
        Assert.Equal(ListPlace.All, ListOf(desk).Place);
    });

    // 在回收桶或單一插件裡點開網址不能開的那一則，通知中心也會要求看清單。使用者已經在看了，不能被帶走
    [Fact]
    public Task ListRequest_WhileShowingAList_StaysThere() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        var list = ListOf(desk);

        Click(window, NavRow(window, "回收桶"));
        Search(window, "同事");
        window.ViewModel.ShowListOnRequest();
        Assert.Equal(ListPlace.Trash, list.Place);
        Assert.True(NavRow(window, "回收桶").IsChecked);
        Assert.Equal("同事", SearchBox(window).Text);

        Click(window, NavRow(window, "示範插件"));
        Search(window, "會議");
        window.ViewModel.ShowListOnRequest();
        Assert.Equal(ListKind.Plugin, list.Place.Kind);
        Assert.Equal("demo", list.Place.ConnectionId);
        Assert.True(NavRow(window, "示範插件").IsChecked);
        Assert.Equal("會議", SearchBox(window).Text);

        // 在別的頁，或視窗收起來的時候，和以前一樣換到「所有通知」
        Click(window, NavRow(window, "設定"));
        window.ViewModel.ShowListOnRequest();
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.True(NavRow(window, "所有通知").IsChecked);
        Assert.Equal(ListPlace.All, list.Place);

        Click(window, NavRow(window, "回收桶"));
        Search(window, "同事");
        window.Hide();
        window.ViewModel.ShowListOnRequest();
        Assert.True(NavRow(window, "所有通知").IsChecked);
        Assert.Equal(ListPlace.All, list.Place);
        Assert.Equal("", list.SearchText);
    });

    [Fact]
    public Task Nav_FollowsDisplayNameChanges() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Click(window, NavRow(window, "示範插件"));
        Assert.Equal("示範插件", ListOf(desk).Heading);

        // 只在後面加字，插件清單還是同一份，只改那一列的名稱
        var before = desk.Services.Plugins.Plugins;
        var demo = before.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), "示範插件二"));
        Assert.Same(before, desk.Services.Plugins.Plugins);

        await HeadlessApp.Until(() => NavTexts(window).SequenceEqual(["所有通知", "示範插件二", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"]), "改了顯示名稱，選單沒有跟著變");
        Assert.True(NavRow(window, "示範插件二").IsChecked);
        Assert.Equal(ListPlace.Plugin("demo", "示範插件二"), ListOf(desk).Place);

        // 換了名稱可能換了順序，「插件」畫面整份重建。選到的還是同一個插件
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), "測試機"));

        await HeadlessApp.Until(() => NavTexts(window).Contains("測試機"), "改了顯示名稱，選單沒有跟著變");
        Assert.Equal(["所有通知", .. window.ViewModel.Plugins.Items.Select(i => i.Name), "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(window));
        Assert.True(NavRow(window, "測試機").IsChecked);
        Assert.Equal("測試機", window.ViewModel.SelectedNav?.Text);
        Assert.Equal(ListPlace.Plugin("demo", "測試機"), ListOf(desk).Place);
        Assert.Contains("測試機", TextsWithClass(window, "heading"));
    });

    [Fact]
    public Task Nav_CountsFollowUnread() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));

        // 螢幕報讀程式念的是文字加數字，數字是 0 的不念
        await HeadlessApp.Until(() => NavNames(window).SequenceEqual(["所有通知 2", "示範插件 2", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"]), "選單的數字不是 2");
        Assert.Equal(["2", "2"], NavCounts(window));

        desk.Services.Notifications.MarkRead("demo", "1");
        await HeadlessApp.Until(() => NavNames(window).SequenceEqual(["所有通知 1", "示範插件 1", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"]), "標成已讀之後數字沒有變成 1");

        desk.Services.Notifications.MoveToTrash("demo", "2");
        await HeadlessApp.Until(() => NavNames(window).SequenceEqual(["所有通知", "示範插件", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"]), "移到回收桶的還算在數字裡");
        Assert.Single(desk.Services.Notifications.Trash);
        Assert.Empty(NavCounts(window));
    });

    [Fact]
    public Task Nav_SelectPlugin_ShowsOnlyItsNotifications() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Click(window, NavRow(window, "信箱"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "選了信箱，清單還有別的插件的通知");
        Assert.Equal(ListPlace.Plugin("mail", "信箱"), ListOf(desk).Place);
        Assert.Contains("信箱", TextsWithClass(window, "heading"));
        Assert.Contains("未讀 1", Texts(window));

        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "回到所有通知，清單沒有兩則");
    });

    [Fact]
    public Task Nav_CollapseIsRemembered() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        await using (var desk = Open(plugins, seenWelcome: true))
        {
            var window = desk.Window;
            NavRow(window, "所有通知").Focus(NavigationMethod.Tab);
            Press(window, PhysicalKey.ArrowLeft);

            Assert.Equal(["所有通知", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(window));
            Assert.True(desk.Services.Settings.Current.IsAllNotificationsCollapsed);
        }

        await using (var restarted = Open(plugins, seenWelcome: true))
        {
            Assert.Equal(["所有通知", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(restarted.Window));

            NavRow(restarted.Window, "所有通知").Focus(NavigationMethod.Tab);
            Press(restarted.Window, PhysicalKey.ArrowRight);

            Assert.Equal(["所有通知", "示範插件", "信箱", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(restarted.Window));
            Assert.False(restarted.Services.Settings.Current.IsAllNotificationsCollapsed);
        }
    });

    [Fact]
    public Task Nav_KeyboardMovesBetweenPlaces() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        NavRow(window, "所有通知").Focus(NavigationMethod.Tab);

        Press(window, PhysicalKey.ArrowDown);

        Assert.Same(NavRow(window, "示範插件"), Focused(window));
        Assert.Equal("示範插件", window.ViewModel.SelectedNav?.Text);
        Assert.Equal("示範插件", ListOf(desk).Heading);
        Assert.Contains("示範插件", TextsWithClass(window, "heading"));

        Press(window, PhysicalKey.End);
        Assert.Equal(Page.Settings, window.ViewModel.CurrentPage);

        Press(window, PhysicalKey.ArrowUp);
        Press(window, PhysicalKey.ArrowUp);
        Assert.Same(NavRow(window, "回收桶"), Focused(window));
        Assert.Equal(ListPlace.Trash, ListOf(desk).Place);
        Assert.True(window.ViewModel.ShowsNotifications);
    });

    // 插件的顯示名稱最長 50 字，當成標題時不能蓋到右邊的搜尋框
    [Fact]
    public Task LongPluginName_IsTrimmedInTheHeading() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var name = string.Concat(Enumerable.Repeat("很長的插件名稱", 7));
        var demo = desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), name));
        await HeadlessApp.Until(() => NavTexts(window).Contains(name), "選單沒有換成新的名稱");

        Click(window, NavRow(window, name));
        window.UpdateLayout();

        var heading = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("heading") && t.IsEffectivelyVisible);
        Assert.Equal(name, heading.Text);
        Assert.True(heading.TextLayout.TextLines.Any(l => l.HasCollapsed), "標題太長沒有用 … 截掉");
        var headingRight = heading.TranslatePoint(new Point(heading.Bounds.Width, 0), window)!.Value.X;
        var searchLeft = SearchBox(window).TranslatePoint(default, window)!.Value.X;
        Assert.True(headingRight <= searchLeft, $"標題的右邊 {headingRight} 蓋到搜尋框的左邊 {searchLeft}");
    });

    // 設計 §7：選單的寬度是插件那一列放得下圖示、「Mattermost」和兩位數未讀數的最小寬度，取 4 的倍數。每一種外觀都要放得下
    [Fact]
    public Task Nav_IsJustWideEnoughForMattermostWithATwoDigitCount() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "選單寬度照 Windows 的字型量");
        var plugins = new PluginFolder();
        plugins.Add("Mattermost", () => new FakePlugin { Info = Demo with { Id = "mattermost", Name = "Mattermost" } });
        await using var desk = Open(plugins, seenWelcome: true);
        var window = desk.Window;

        // 只量排版，不用真的收 99 則
        window.ViewModel.Nav[0].Children.Single().Count = 99;
        var frame = Assert.IsType<Border>(window.GetVisualDescendants().OfType<SideNav>().Single().GetVisualParent());
        var designed = frame.Width;
        var needed = 0.0;
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            for (var width = 120.0; ; width++)
            {
                Assert.True(width < 400, $"{look}：選單到 400 寬還放不下「Mattermost 99」");
                frame.Width = width;
                window.UpdateLayout();
                if (IsWhole(NavRow(window, "Mattermost")))
                {
                    TestContext.Current.TestOutputHelper?.WriteLine($"{look}：{width}");
                    needed = Math.Max(needed, width);
                    break;
                }
            }
        }

        frame.Width = designed;
        Assert.Equal(Math.Ceiling(needed / 4) * 4, designed);

        // 擠到連一個字都放不下時，文字排成 0 寬，HasCollapsed 卻是 false。所以拿一樣字型、不限寬度量出來的寬度來比
        static bool IsWhole(RadioButton row)
        {
            var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }).ToList();
            return texts.Count == 2 && texts.All(t =>
            {
                var free = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight, FontStyle = t.FontStyle, FontStretch = t.FontStretch };
                free.Measure(Size.Infinity);
                return t.Bounds.Width + 0.5 >= free.DesiredSize.Width;
            });
        }
    });

    // 選單加寬之後，視窗縮到最小時標題旁的按鈕和搜尋框還是排得下，不會疊在一起
    [Fact]
    public Task Header_FitsAtTheMinimumWindowWidth() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => HasButton(window, "全部標成已讀"), "沒有「全部標成已讀」");

        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            window.Width = window.MinWidth;
            window.UpdateLayout();

            var view = window.GetVisualDescendants().OfType<NotificationsView>().Single();
            Control[][] rows =
            [
                [view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "HeadingFrame"), SearchBox(window)],
                [FilterChip(window, ReadFilter.All), FilterChip(window, ReadFilter.Unread), FilterChip(window, ReadFilter.Read), ButtonWith(view, "全部標成已讀")],
            ];
            foreach (var inOrder in rows)
            {
                for (var i = 1; i < inOrder.Length; i++)
                {
                    var right = inOrder[i - 1].TranslatePoint(new Point(inOrder[i - 1].Bounds.Width, 0), window)!.Value.X;
                    var left = inOrder[i].TranslatePoint(default, window)!.Value.X;
                    Assert.True(right <= left, $"{look}：{inOrder[i - 1]} 的右邊 {right} 蓋到 {inOrder[i]} 的左邊 {left}");
                }

                var last = inOrder[^1];
                var lastRight = last.TranslatePoint(new Point(last.Bounds.Width, 0), view)!.Value.X;
                Assert.True(lastRight <= view.Bounds.Width + 0.5, $"{look}：{last} 超出畫面 {lastRight - view.Bounds.Width}");
            }
            Assert.Contains("所有通知", TextsWithClass(view, "heading"));
            Assert.True(TitleText(view).TextLayout.TextLines.All(l => !l.HasCollapsed), $"{look}：視窗最小時「所有通知」被截掉");
        }

        static TextBlock TitleText(Visual view) => view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("heading"));
    });

    // 設計 §7：名稱太長時用「…」截掉，滑鼠移上去顯示全名。最上層的列不會被截掉
    [Fact]
    public Task Nav_LongPluginName_IsCut_AndShowsTheFullNameOnHover() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        var name = string.Concat(Enumerable.Repeat("很長的插件名稱", 7));
        var demo = desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo", demo.Values, new Dictionary<string, string>(), name));
        await HeadlessApp.Until(() => NavNames(window).Contains($"{name} 1"), "選單沒有換成新的名稱和數字");
        window.UpdateLayout();

        var row = NavRow(window, name);
        var text = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == name);
        Assert.True(text.TextLayout.TextLines.Any(l => l.HasCollapsed), "太長的名稱沒有用 … 截掉");
        Assert.Equal(name, ToolTip.GetTip(row));

        foreach (var top in new[] { "所有通知", "回收桶", "插件", "設定" })
        {
            var topRow = NavRow(window, top);
            Assert.All(topRow.GetVisualDescendants().OfType<TextBlock>(), t => Assert.True(t.TextLayout.TextLines.All(l => !l.HasCollapsed), $"「{t.Text}」被截掉"));
            Assert.Null(ToolTip.GetTip(topRow));
        }
    });

    private static IEnumerable<Appearance> EveryLook() =>
        [Appearance.Default, .. Enum.GetValues<LookStyle>().SelectMany(style => new[] { ColorMode.Light, ColorMode.Dark }.Select(mode => new Appearance(style, mode, AccentColor.Teal)))];

    private static async Task ApplyLookAsync(Desk desk, Appearance look)
    {
        desk.Services.Settings.Update(s => s with { Appearance = look });
        await HeadlessApp.Until(() => desk.Window.Classes.Contains(look.Style.ToString().ToLowerInvariant()) && desk.Window.ViewModel.Appearance == look, $"{look} 沒有套用");
        desk.Window.UpdateLayout();
    }

    [Fact]
    public Task FirstStart_SaysItStartsWithWindows() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();

        Assert.Contains(Texts(desk.Window.FindControl<Control>("Welcome")!), t => t.Contains(StartsWithWindows));
    });

    [Fact]
    public Task FirstStart_ThatCouldNotStartWithWindows_DoesNotPromiseIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(startup: new FakeStartup { Failure = new InvalidOperationException("路徑太長") });

        var welcome = Texts(desk.Window.FindControl<Control>("Welcome")!);
        Assert.Contains(welcome, t => t.Contains(Welcome));
        Assert.DoesNotContain(welcome, t => t.Contains(StartsWithWindows));
    });

    [Fact]
    public Task BrokenFiles_AreExplained() => HeadlessApp.RunAsync(async () =>
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{ 壞掉的設定");
        File.WriteAllText(Path.Combine(Data, "notifications.dat"), "壞掉的清單");

        await using (var desk = Open())
        {
            var notice = desk.Window.FindControl<Control>("BrokenFiles")!;
            Assert.True(notice.IsEffectivelyVisible);
            var explained = string.Join('\n', Texts(notice));
            Assert.Contains("上次的設定讀不出來，已經用預設值重新開始", explained);
            Assert.Contains("上次的通知清單讀不出來，已經從空的清單重新開始", explained);
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                await ApplyLookAsync(desk, new Appearance(LookStyle.Cards, mode, AccentColor.Teal));
                HeadlessApp.SaveLook(desk.Window, $"notice-{mode}.png".ToLowerInvariant());
            }

            Click(desk.Window, ButtonWith(notice, "知道了"));
            Assert.False(notice.IsEffectivelyVisible);
        }

        // 壞掉的檔案改名留著了，這次讀得到
        await using (var restarted = Open())
            Assert.False(restarted.Window.FindControl<Control>("BrokenFiles")!.IsEffectivelyVisible);
    });

    [Fact]
    public Task ToastProblem_IsExplainedInTheWindow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Assert.False(window.FindControl<Control>("ToastProblem")!.IsEffectivelyVisible);

        // 系統通知的結果在別的執行緒回報
        await Task.Run(() => desk.Services.ReportToast(ToastCall.Show, new InvalidOperationException("系統拒絕")), TestContext.Current.CancellationToken);
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.Zero);

        await HeadlessApp.Until(() => Texts(window).Contains("系統通知跳不出來"), "系統通知跳不出來，視窗裡看不出來");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "系統通知跳不出來時，新通知沒有進清單");

        await Task.Run(() => desk.Services.ReportToast(ToastCall.Show, null), TestContext.Current.CancellationToken);
        await HeadlessApp.Until(() => !window.FindControl<Control>("ToastProblem")!.IsEffectivelyVisible, "系統通知恢復了，說明還在");
    });

    [Fact]
    public Task EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        await EnableDemoAsync(desk.Services);
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(15));
        Publish(desk, Demo, "3", "同事 C 在「專案公告」提到你", "這版的驗收清單麻煩看一下", TimeSpan.FromHours(1));
        Publish(desk, Mail, "4", "人事公告", "年底特休結算說明", TimeSpan.FromHours(16) + TimeSpan.FromMinutes(40));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有準備好");

        var drawn = new List<byte[]>();
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Teal);
                desk.Services.Settings.Update(s => s with { Appearance = look });
                await HeadlessApp.Until(() => window.Classes.Contains(style.ToString().ToLowerInvariant()), $"{look} 沒有套用");
                window.UpdateLayout();

                HeadlessApp.SaveLook(window, $"main-{style}-{mode}.png".ToLowerInvariant());
                using var frame = window.CaptureRenderedFrame()!;
                var pixels = Pixels(frame);
                Assert.All(drawn, other => Assert.False(pixels.SequenceEqual(other), $"{look} 和前面的外觀一模一樣。"));
                drawn.Add(pixels);

                ExpectTextIsWhole(window, look);
                ExpectIcons(window, look);
            }
        }
    });

    private static void ExpectLook(MainWindow window, Appearance look)
    {
        Assert.Contains(look.Style.ToString().ToLowerInvariant(), window.Classes);
        Assert.Equal(look.Mode == ColorMode.Dark ? ThemeVariant.Dark : ThemeVariant.Light, window.ActualThemeVariant);
        Assert.True(window.TryFindResource("DeskKitAccentBrush", window.ActualThemeVariant, out var accent));
        Assert.Equal(Palette.Get(look.Mode == ColorMode.Dark, look.Accent).Accent, ((ISolidColorBrush)accent!).Color);
    }

    private static void ExpectTextIsWhole(MainWindow window, Appearance look)
    {
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }))
        {
            Assert.True(text.Bounds.Height >= text.TextLayout.Height - 0.5, $"{look}：「{text.Text}」的上面或下面被切掉了。");
            Assert.True(text.TextLayout.TextLines.All(l => !l.HasCollapsed), $"{look}：「{text.Text}」放不下，被截斷了。");
        }
    }

    // 示範插件的紫色在淺色背景上夠清楚，在深色背景上不夠，要改用主題色。信箱的圖示和顏色讀不懂，用一般的
    private static void ExpectIcons(MainWindow window, Appearance look)
    {
        var colors = Palette.Get(look.Mode == ColorMode.Dark, look.Accent);
        var demo = IconOf(window, "同事 A");
        var mail = IconOf(window, "同事 B");

        Assert.Equal(look.Mode == ColorMode.Light ? Color.Parse(Demo.AccentColor) : colors.Accent, ((ISolidColorBrush)demo.Stroke!).Color);
        Assert.Equal(colors.Accent, ((ISolidColorBrush)mail.Stroke!).Color);
        Assert.Equal(Geometry.Parse(Demo.Icon).Bounds, demo.Data!.Bounds);
        Assert.Equal(Geometry.Parse(Tray.Bell).Bounds, mail.Data!.Bounds);
    }

    private static IconPath IconOf(MainWindow window, string title) => Item(window, title).GetVisualDescendants().OfType<IconPath>().Single();

    private static byte[] Pixels(Avalonia.Media.Imaging.WriteableBitmap frame)
    {
        using var buffer = frame.Lock();
        var pixels = new byte[buffer.RowBytes * buffer.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address, pixels, 0, pixels.Length);
        return pixels;
    }

    // 左側選單看得到的列，由上到下
    private static List<RadioButton> NavRows(MainWindow window) =>
        [.. window.GetVisualDescendants().OfType<SideNav>().Single().GetVisualDescendants().OfType<RadioButton>()];

    private static RadioButton NavRow(MainWindow window, string text) => NavRows(window).Single(r => ((SideNavItem)r.DataContext!).Text == text);

    private static List<string> NavTexts(MainWindow window) => [.. NavRows(window).Select(r => ((SideNavItem)r.DataContext!).Text)];

    private static List<string?> NavNames(MainWindow window) => [.. NavRows(window).Select(AutomationProperties.GetName)];

    private static List<string> NavCounts(MainWindow window) => TextsWithClass(window.GetVisualDescendants().OfType<SideNav>().Single(), "caption");

    private static List<string> Texts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }).Select(t => t.Text!)];

    // 視窗收起來時什麼都看不到，includeHidden 才讀得到畫面上留著的文字
    private static List<string> TextsWithClass(Visual root, string name, bool includeHidden = false) =>
        [.. OnScreen(root, root.GetVisualDescendants().OfType<TextBlock>().Where(t => (includeHidden || t.IsEffectivelyVisible) && t.Classes.Contains(name))).Select(t => t.Text!)];

    // 清單只建看得到的列，畫面物件的順序不一定是畫面上的順序，所以照畫面上由上到下排
    private static IEnumerable<T> OnScreen<T>(Visual root, IEnumerable<T> visuals)
        where T : Visual =>
        visuals.OrderBy(v => v.TranslatePoint(default, root)?.Y ?? double.MaxValue);

    private static List<string> Titles(MainWindow window) => [.. Items(window).Select(i => TextsWithClass(i, "title").Single())];

    private static List<string> Times(MainWindow window, bool includeHidden = false) =>
        [.. Items(window, includeHidden).Select(i => TextsWithClass(i, "caption", includeHidden).Single())];

    private static List<string> Groups(MainWindow window) => TextsWithClass(window, "group");

    private static IEnumerable<Button> Items(MainWindow window, bool includeHidden = false) =>
        OnScreen(window, window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("item") && (includeHidden || b.IsEffectivelyVisible)));

    private static Button Item(MainWindow window, string title) => Items(window).Single(i => TextsWithClass(i, "title").Contains(title));

    private static bool IsRead(MainWindow window, string title) => ((NotificationItemViewModel)Item(window, title).DataContext!).IsRead;

    private static TextBlock TitleOf(MainWindow window, string title) =>
        Item(window, title).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("title"));

    private static Ellipse DotOf(MainWindow window, string title) => Item(window, title).GetVisualDescendants().OfType<Ellipse>().Single();

    // 圖示按鈕和整則是同一列裡的按鈕，用螢幕報讀程式念的名稱找
    private static Button ActionButton(MainWindow window, string title, string name) =>
        Item(window, title).GetVisualParent()!.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    // 搜尋框裡面也有一個 ScrollViewer，所以從清單裡的一則往上找
    private static ScrollViewer ListViewer(MainWindow window) => Items(window).First().FindAncestorOfType<ScrollViewer>()!;

    // 整則的上下兩邊都在清單捲動的範圍裡
    private static bool IsInView(Control control)
    {
        var viewer = control.FindAncestorOfType<ScrollViewer>()!;
        var top = control.TranslatePoint(default, viewer)!.Value.Y;
        return control.IsEffectivelyVisible && top >= 0 && top + control.Bounds.Height <= viewer.Viewport.Height + 0.5;
    }

    private static bool IsItem(IInputElement? focused, string itemId) =>
        focused is Button { DataContext: NotificationItemViewModel item } button && button.Classes.Contains("item") && item.ItemId == itemId;

    private static TextBox SearchBox(MainWindow window) => window.GetVisualDescendants().OfType<TextBox>().Single(t => t.PlaceholderText == "搜尋");

    private static DeskKit.UI.MessageBar UndoBar(MainWindow window) => window.GetVisualDescendants().OfType<DeskKit.UI.MessageBar>().Single();

    private static NotificationsViewModel ListOf(Desk desk) => desk.Window.ViewModel.Notifications;

    private static Button WebsiteButton(MainWindow window) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "OpenWebsite");

    private static Color Resource(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush));
        return ((ISolidColorBrush)brush!).Color;
    }

    private static IInputElement? Focused(Window window) => window.FocusManager!.GetFocusedElement();

    private static void TabTo(Window window, Control target)
    {
        for (var presses = 0; Focused(window) != target; presses++)
        {
            Assert.True(presses < 40, $"用 Tab 走不到 {target}");
            Press(window, PhysicalKey.Tab);
        }
    }

    private static Button ButtonWith(Visual root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == text);

    // 清單上方的「全部／未讀／已讀」。「未讀」上的字跟著未讀數變，用名稱找
    private static RadioButton FilterChip(MainWindow window, ReadFilter filter) =>
        window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == $"Filter{filter}");

    private static bool HasButton(Visual root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && b.Content as string == text);

    // 回收桶的按鈕是文字按鈕，用按鈕上的字找
    private static Button TrashButton(MainWindow window, string title, string text) => ButtonWith(Item(window, title).GetVisualParent()!, text);

    // 疊在整則上面的按鈕，照畫面物件的順序。勾選框也是 Button，另外看
    private static List<Button> RowButtonControls(MainWindow window, string title) =>
        [.. Item(window, title).GetVisualParent()!.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && !b.Classes.Contains("item") && b is not CheckBox)];

    private static List<string?> RowButtons(MainWindow window, string title) =>
        [.. RowButtonControls(window, title).Select(b => b.Content as string ?? AutomationProperties.GetName(b))];

    private static List<Button> DialogButtons(Window dialog) => [.. dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    private static async Task<ConfirmDialog> ConfirmDialogAsync(MainWindow window)
    {
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 1, "沒有打開確認視窗");
        var dialog = Assert.IsType<ConfirmDialog>(window.OwnedWindows[0]);
        dialog.UpdateLayout();
        return dialog;
    }

    private static Point CenterOf(Window window, Control control)
    {
        window.UpdateLayout();
        return control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    }

    private static void ClickAt(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Window window, Control control) => ClickAt(window, CenterOf(window, control));

    private static PointerPressedEventArgs ClickAndRecord(Window window, Point at)
    {
        PointerPressedEventArgs? press = null;
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) => press ??= e, RoutingStrategies.Tunnel);
        ClickAt(window, at);
        return press!;
    }

    // first 之後又按一下。清單會自己處理，不能再按到底下的按鈕，不然會打開通知，或多刪一則
    // 隔多久由測試決定。用真的時間的話，電腦慢的時候會超過連點的時間，變成另外一下
    private static void PressAgain(Window window, PointerPressedEventArgs first, Point at, ulong after, Interactive? on = null)
    {
        var under = on ?? (Interactive)window.InputHitTest(at)!;
        under.RaiseEvent(new PointerPressedEventArgs(under, first.Pointer, window, at, first.Timestamp + after, first.GetCurrentPoint(null).Properties, KeyModifiers.None, clickCount: 1));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.IsPressed);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static void DoubleClick(Window window, Control control) => ClickInPlace(window, control, times: 2);

    // 滑鼠停在 control 原本的位置一直點，隔不到連點兩下的時間。每一下之後清單都先重排
    private static void ClickInPlace(Window window, Control control, int times)
    {
        var center = CenterOf(window, control);
        for (var i = 0; i < times; i++) ClickAt(window, center);
    }

    // 同一個地方隔不到連點兩下的時間又按一次，Avalonia 會當成連點兩下。滑鼠事件用的是真的時間，所以要真的等
    private static Task WaitOutDoubleClick() =>
        Task.Delay(Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse) + TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);

    // 打字之後過 0.2 秒才會找，找完的清單要等畫面執行緒處理
    private void Search(MainWindow window, string text)
    {
        Click(window, SearchBox(window));
        window.KeyTextInput(text);
        _time.Advance(TimeSpan.FromSeconds(0.2));
    }

    // 快速鍵在 macOS 用 ⌘，其他系統用 Ctrl
    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    // 從搜尋框開始一路按 Tab，記下走過的每一則，走出清單就停
    private static List<string> TabOrder(MainWindow window)
    {
        SearchBox(window).Focus(NavigationMethod.Tab);
        var titles = new List<string>();
        for (var presses = 0; presses < 60; presses++)
        {
            Press(window, PhysicalKey.Tab);
            if (Focused(window) is not Control { DataContext: NotificationItemViewModel item } focused)
            {
                if (titles.Count > 0) break;
                continue;
            }

            if (focused.Classes.Contains("item")) titles.Add(item.Title);
        }

        return titles;
    }

    private static PluginFolder TwoPlugins()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        return folder;
    }

    private static async Task EnableDemoAsync(AppServices services)
    {
        var values = new Dictionary<string, string>
        {
            ["server"] = "https://demo.example.com", ["login"] = "password", ["account"] = "tester", ["scenario"] = "normal",
        };
        Assert.Empty(await services.Plugins.SaveAsync("demo", values, new Dictionary<string, string> { ["password"] = "not-a-real-password" }));
        await services.Plugins.SetEnabledAsync("demo", true);
    }

    private void Publish(Desk desk, PluginInfo plugin, string id, string title, string body, TimeSpan ago) =>
        desk.Services.Notifications.Publish(plugin.Id, plugin.Name, new NotificationItem(
            id, title, body, _time.GetUtcNow() - ago, new Uri($"https://{plugin.Id}.example.com/messages/{id}"), new NotificationKind("則", "私訊"), IsCatchUp: false));

    // 一則一則 Publish 的話，每一則都要寫一次越來越大的檔案，所以直接寫好第 2 版的通知檔。號碼小的比較新
    private void WriteInboxAndTrash(int inbox, int trash, string body)
    {
        var now = _time.GetUtcNow();
        string Entry(string id, int ago, bool isTrashed)
        {
            var at = now.AddSeconds(-ago);
            return $$"""
                {
                  "ConnectionId": "demo",
                  "Item": {
                    "Id": "{{id}}", "Title": "同事 {{id}}", "Body": "{{body}}", "Time": "{{at:O}}",
                    "OpenUri": "https://demo.example.com/messages/{{id}}", "Kind": { "Unit": "則", "Name": "私訊" }, "IsCatchUp": false, "HoldFor": "00:00:00"
                  },
                  "ReceivedAt": "{{at:O}}", "IsRead": false, "InboxSince": "{{at:O}}", "TrashedAt": {{(isTrashed ? $"\"{at:O}\"" : "null")}}
                }
                """;
        }

        var entries = Enumerable.Range(1, inbox).Select(i => Entry($"i{i}", i, isTrashed: false))
            .Concat(Enumerable.Range(1, trash).Select(i => Entry($"t{i}", i, isTrashed: true)));
        var ids = Enumerable.Range(1, inbox).Select(i => $"\"i{i}\"").Concat(Enumerable.Range(1, trash).Select(i => $"\"t{i}\""));
        var content = $$"""{ "Version": 2, "Items": [{{string.Join(',', entries)}}], "Received": { "demo": [{{string.Join(',', ids)}}] } }""";

        Directory.CreateDirectory(Data);
        new EncryptedFile(Path.Combine(Data, "notifications.dat"), "notifications", SecretKey.GetOrCreate(_secrets, "store-key")).Write(Encoding.UTF8.GetBytes(content));
    }

    /// <summary>啟動主程式的零件，打開主視窗。和重新啟動一樣，每次都從資料夾讀設定和通知清單。</summary>
    private Desk Open(PluginFolder? plugins = null, bool seenWelcome = false, FakeStartup? startup = null, bool effects = false)
    {
        var platform = new PlatformServices(_secrets, _toasts, startup ?? new FakeStartup(), new FakeWakeMonitor(), new InProcessPluginLauncher()) { OpenBrowser = _opened.Enqueue, Network = new FakeReleases() };
        var services = new AppServices(new AppFolders(Data, plugins?.Path ?? PluginFolder.WithDemoPlugin), platform, _time);
        services.Start();
        if (seenWelcome) services.Settings.Update(s => s with { HasSeenWelcome = true });

        var window = new MainWindow(services, _time, effects: effects);
        window.Show();
        return new Desk(services, window);
    }

    private sealed record Desk(AppServices Services, MainWindow Window) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Services.DisposeAsync();
        }
    }
}
