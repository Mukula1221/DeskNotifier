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

    // 播影片時用最後一個
    private readonly List<FakeVideoPlayer> _players = [new()];

    private string Data => Path.Combine(_root.FullName, "data");

    public void Dispose() => FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));

    // 按鈕上看得到的是哪一個圖示，有沒有塗滿。名稱對了，圖示還是可能放反
    private static (string Icon, bool IsFilled) IconOn(Button button)
    {
        var shown = button.GetVisualDescendants().OfType<LineIcon>().Single(p => p.IsEffectivelyVisible);
        var icon = new[] { "StarIcon", "MarkReadIcon", "MarkUnreadIcon", "TrashIcon" }.Single(key => ReferenceEquals(Application.Current!.FindResource(key), shown.Data));
        return (icon, shown.Fill is not null);
    }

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

    private static IEnumerable<Appearance> EveryLook() =>
        [Appearance.Default, .. Enum.GetValues<LookStyle>().SelectMany(style => new[] { ColorMode.Light, ColorMode.Dark }.Select(mode => new Appearance(style, mode, AccentColor.Teal)))];

    private static async Task ApplyLookAsync(Desk desk, Appearance look)
    {
        desk.Services.Settings.Update(s => s with { Appearance = look });
        await HeadlessApp.Until(() => desk.Window.Classes.Contains(look.Style.ToString().ToLowerInvariant()) && desk.Window.ViewModel.Appearance == look, $"{look} 沒有套用");
        desk.Window.UpdateLayout();
    }

    private static void ExpectLook(MainWindow window, Appearance look)
    {
        Assert.Contains(look.Style.ToString().ToLowerInvariant(), window.Classes);
        Assert.Equal(look.Mode == ColorMode.Dark ? ThemeVariant.Dark : ThemeVariant.Light, window.ActualThemeVariant);
        Assert.True(window.TryFindResource("DeskKitAccentBrush", window.ActualThemeVariant, out var accent));
        Assert.Equal(Palette.Get(look.Mode == ColorMode.Dark, look.Accent).Accent, ((ISolidColorBrush)accent!).Color);
    }

    // 示範插件的圖示用自己的紫色，深色背景上不夠清楚就調亮一點，不是換成主題色。信箱的圖示和顏色讀不懂，用一般的
    private static void ExpectIcons(MainWindow window, Appearance look)
    {
        var colors = Palette.Get(look.Mode == ColorMode.Dark, look.Accent);
        var demo = IconOf(window, "同事 A");
        var mail = IconOf(window, "同事 B");

        Assert.Equal(Palette.WithAccent(colors, Color.Parse(Demo.AccentColor)).Accent, ((ISolidColorBrush)demo.Stroke!).Color);
        Assert.NotEqual(colors.Accent, ((ISolidColorBrush)demo.Stroke!).Color);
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

    private static Color PixelAt(Avalonia.Media.Imaging.WriteableBitmap frame, Point at)
    {
        using var buffer = frame.Lock();
        var address = buffer.Address + ((int)at.Y * buffer.RowBytes) + ((int)at.X * 4);
        var pixel = new byte[4];
        System.Runtime.InteropServices.Marshal.Copy(address, pixel, 0, 4);
        return buffer.Format == Avalonia.Platform.PixelFormat.Bgra8888 ? Color.FromRgb(pixel[2], pixel[1], pixel[0]) : Color.FromRgb(pixel[0], pixel[1], pixel[2]);
    }

    private static List<string?> NavNames(MainWindow window) => [.. NavRows(window).Select(AutomationProperties.GetName)];

    private static List<string> NavCounts(MainWindow window) => TextsWithClass(window.GetVisualDescendants().OfType<SideNav>().Single(), "caption");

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

    // 清單上方的「全部／未讀／已讀」。「未讀」上的字跟著未讀數變，用名稱找
    private static RadioButton FilterChip(MainWindow window, ReadFilter filter) =>
        window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == $"Filter{filter}");

    private static CheckBox SelectBox(MainWindow window, string title) =>
        Item(window, title).GetVisualParent()!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Classes.Contains("select"));

    // 回收桶和稍後提醒的一則，右邊的按鈕
    private static Button TrashButton(MainWindow window, string title, string name) =>
        RowButtonControls(window, title).Single(b => NameOf(b) == name);

    // 疊在整則上面的按鈕，照畫面物件的順序。勾選框也是 Button，另外看
    private static List<Button> RowButtonControls(MainWindow window, string title) =>
        [.. Item(window, title).GetVisualParent()!.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && !b.Classes.Contains("item") && b is not CheckBox)];

    private static List<string?> RowButtons(MainWindow window, string title) =>
        [.. RowButtonControls(window, title).Select(NameOf)];

    // 「取消提醒」是字，其他的都是圖示
    private static string? NameOf(Button button) => button.Content as string ?? AutomationProperties.GetName(button);

    private static List<Button> DialogButtons(Window dialog) => [.. dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    // 不像共用的 Click 先捲到看得到：這裡的測試會看清單捲到哪裡，先捲的話就看不出點了之後有沒有動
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
        var platform = new PlatformServices(_secrets, _toasts, startup ?? new FakeStartup(), new FakeWakeMonitor(), new InProcessPluginLauncher()) { OpenBrowser = _opened.Enqueue, Network = new FakeReleases(), CreateVideoPlayer = _ => _players[^1] };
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
