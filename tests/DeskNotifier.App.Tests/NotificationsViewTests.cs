using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using IconPath = Avalonia.Controls.Shapes.Path;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.Secrets;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;
using Page = DeskNotifier.App.ViewModels.Page;

namespace DeskNotifier.App.Tests;

public sealed class NotificationsViewTests : IDisposable
{
    private const string Welcome = "圖示可能收在「^」裡面";
    private const string StartsWithWindows = "開機時會自動啟動";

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
    public Task Window_HasThreePages_AndNoStatusList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;

        Assert.Equal(["通知", "插件", "設定"], PageButtons(window).Select(b => Texts(b).Single()));
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.Contains("都看完了", Texts(window));

        Click(window, PageButtons(window)[1]);
        Assert.Equal(Page.Plugins, window.ViewModel.CurrentPage);
        Assert.DoesNotContain("都看完了", Texts(window));

        Click(window, PageButtons(window)[2]);
        Assert.Equal(Page.Settings, window.ViewModel.CurrentPage);

        Click(window, PageButtons(window)[0]);
        Assert.Equal(Page.Notifications, window.ViewModel.CurrentPage);
        Assert.Contains("都看完了", Texts(window));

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
        Assert.Contains("4 則還沒看", Texts(window));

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
        Assert.Contains("都看完了", Texts(window));

        // 插件在自己的執行緒上送通知
        await Task.Run(() => Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.Zero), TestContext.Current.CancellationToken);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "新的通知沒有出現在打開的視窗裡");
        Assert.Contains("1 則還沒看", Texts(window));
        Assert.Equal(["剛剛"], Times(window));

        // 時間每分鐘更新一次
        _time.Advance(TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Times(window).SequenceEqual(["1 分鐘前"]), "過了一分鐘，時間沒有更新");
    });

    [Fact]
    public Task PressingAnItem_OpensIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Click(window, Item(window, "同事 A"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "打開的那一則還在清單裡");
        Assert.Equal([new Uri("https://demo.example.com/messages/1")], _opened);
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Inbox, i => !i.IsRead).Item.Id);
    });

    [Fact]
    public Task SeenButton_OnAnItem_RemovesItWithoutOpening() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");

        Click(window, SeenButton(window, "同事 A"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "按了「看過了」還在清單裡");
        Assert.Empty(_opened);
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Inbox, i => !i.IsRead).Item.Id);
    });

    [Fact]
    public Task MarkAllRead_ShowsTheEmptyMessage() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Assert.DoesNotContain("都看完了", Texts(window));

        Click(window, ButtonWith(window, "全部看過了"));

        await HeadlessApp.Until(() => Texts(window).Contains("都看完了"), "全部看過了，沒有說「都看完了」");
        Assert.Empty(Titles(window));
        Assert.Equal(0, desk.Services.Notifications.UnreadCount);
        Assert.Empty(_opened);
        Assert.DoesNotContain("全部看過了", Texts(window));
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
    public Task Keyboard_CanMarkAnItemAsSeen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, SeenButton(window, "同事 A"));

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "用鍵盤按「看過了」沒有作用");
        Assert.Empty(_opened);
    });

    // 用鍵盤一則一則標成看過，不用每次從左側重新按 Tab。新通知進來也不能打斷
    [Fact]
    public Task Keyboard_StaysInTheList_AfterMarkingItemsAsSeen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        TabTo(window, SeenButton(window, "同事 B"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "用鍵盤按「看過了」沒有作用");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "焦點沒有移到補上來的那一則");

        var focused = Focused(window);
        await Task.Run(() => Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero), TestContext.Current.CancellationToken);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "新的通知沒有出現");
        Assert.Same(focused, Focused(window));

        // 最後一則看過了，焦點移到上一則
        TabTo(window, SeenButton(window, "同事 C"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "最後一則看過了，焦點沒有移到上一則");

        // 全部看完了，焦點停在「都看完了」
        TabTo(window, SeenButton(window, "同事 A"));
        Press(window, PhysicalKey.Enter);
        TabTo(window, SeenButton(window, "同事 D"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("都看完了"), "都看完了，焦點不在「都看完了」");
        Assert.Empty(_opened);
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
        Click(window, window.FindControl<RadioButton>("SettingsPage")!);
        Assert.False(window.GetVisualDescendants().OfType<NotificationsView>().Single().IsEffectivelyVisible);

        window.ViewModel.ShowList();

        Assert.True(window.GetVisualDescendants().OfType<NotificationsView>().Single().IsEffectivelyVisible);
        Assert.True(window.FindControl<RadioButton>("NotificationsPage")!.IsChecked);
        Assert.False(window.FindControl<RadioButton>("SettingsPage")!.IsChecked);
    });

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

    private static List<RadioButton> PageButtons(MainWindow window) =>
        [window.FindControl<RadioButton>("NotificationsPage")!, window.FindControl<RadioButton>("PluginsPage")!, window.FindControl<RadioButton>("SettingsPage")!];

    private static List<string> Texts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }).Select(t => t.Text!)];

    // 視窗收起來時什麼都看不到，includeHidden 才讀得到畫面上留著的文字
    private static List<string> TextsWithClass(Visual root, string name, bool includeHidden = false) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => (includeHidden || t.IsEffectivelyVisible) && t.Classes.Contains(name)).Select(t => t.Text!)];

    private static List<string> Titles(MainWindow window) => [.. Items(window).Select(i => TextsWithClass(i, "title").Single())];

    private static List<string> Times(MainWindow window, bool includeHidden = false) =>
        [.. Items(window, includeHidden).Select(i => TextsWithClass(i, "caption", includeHidden).Single())];

    private static List<string> Groups(MainWindow window) => TextsWithClass(window, "group");

    private static IEnumerable<Button> Items(MainWindow window, bool includeHidden = false) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("item") && (includeHidden || b.IsEffectivelyVisible));

    private static Button Item(MainWindow window, string title) => Items(window).Single(i => TextsWithClass(i, "title").Contains(title));

    // 「看過了」和整則是同一列裡的兩個按鈕
    private static Button SeenButton(MainWindow window, string title) => ButtonWith(Item(window, title).GetVisualParent()!, "看過了");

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

    private static void Click(Window window, Control control)
    {
        window.UpdateLayout();
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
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

    /// <summary>啟動主程式的零件，打開主視窗。和重新啟動一樣，每次都從資料夾讀設定和通知清單。</summary>
    private Desk Open(PluginFolder? plugins = null, bool seenWelcome = false, FakeStartup? startup = null)
    {
        var platform = new PlatformServices(_secrets, _toasts, startup ?? new FakeStartup(), new FakeWakeMonitor()) { OpenBrowser = _opened.Enqueue };
        var services = new AppServices(new AppFolders(Data, plugins?.Path ?? PluginFolder.WithDemoPlugin), platform, _time);
        services.Start();
        if (seenWelcome) services.Settings.Update(s => s with { HasSeenWelcome = true });

        var window = new MainWindow(services, _time);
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
