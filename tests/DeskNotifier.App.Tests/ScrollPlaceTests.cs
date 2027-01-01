using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.Secrets;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.App.Tests;

/// <summary>
/// 設計：docs/superpowers/specs/2026-12-29-interface-refresh-design.md 第 2 節。
/// 捲軸在視窗最右邊，不貼著卡片，內容離視窗右邊每一頁都是 24。
/// </summary>
public sealed class ScrollPlaceTests : IDisposable
{
    private const double Margin = 24;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-scroll-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));

    public void Dispose() => FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));

    [Fact]
    public Task EveryPage_ScrollsAtTheEdgeOfTheWindow() => OnWindow(async (window, services) =>
    {
        // 閱讀畫面一行最寬 720，視窗太寬的話內容不會貼到右邊
        window.Width = 860;
        await HeadlessApp.Until(() => window.ClientSize.Width == 860, "視窗沒有變窄");
        var paragraphs = string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"第 {i} 段，內文很長，要捲動才看得完。"));
        for (var i = 1; i <= 30; i++)
        {
            services.Notifications.Publish("demo", "示範插件", new NotificationItem(
                $"{i}", $"同事 {i}", "內文", _time.GetUtcNow() - TimeSpan.FromMinutes(i), new Uri("https://demo.example.com/"), new NotificationKind("則", "通知"), IsCatchUp: false)
            { Content = new MessageContent(paragraphs, ContentFormat.PlainText) });
        }

        await HeadlessApp.Until(() => window.ViewModel.Notifications.Groups.Sum(g => g.Items.Count) == 30, "清單沒有三十則");
        window.UpdateLayout();
        var row = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("item") && b.IsEffectivelyVisible);
        ExpectAtTheEdge("通知清單", Viewer("ListScroll"), row);

        Click(window, row);
        await HeadlessApp.Until(() => window.ViewModel.Notifications.Reading?.Blocks is { Count: > 0 }, "沒有打開閱讀畫面");
        window.UpdateLayout();
        var reading = window.GetVisualDescendants().OfType<ReadingView>().Single(r => r.IsEffectivelyVisible);
        ExpectAtTheEdge("閱讀畫面", Viewer("Scroll"), (Control)reading.FindControl<Border>("Header")!.Parent!);

        Click(window, NavRow(window, "插件"));
        window.UpdateLayout();
        var form = window.GetVisualDescendants().OfType<DeskKit.UI.Forms.FormView>().First(f => f.IsEffectivelyVisible);
        ExpectAtTheEdge("插件的設定", form.FindAncestorOfType<ScrollViewer>()!, form);

        Click(window, NavRow(window, "設定"));
        window.UpdateLayout();
        var card = window.GetVisualDescendants().OfType<SettingsView>().Single().GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("settings") && b.IsEffectivelyVisible);
        ExpectAtTheEdge("設定", card.FindAncestorOfType<ScrollViewer>()!, card);

        ScrollViewer Viewer(string name) => window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == name && s.IsEffectivelyVisible);

        void ExpectAtTheEdge(string page, ScrollViewer viewer, Control content)
        {
            Assert.True(viewer.Extent.Height > viewer.Viewport.Height, $"{page}不用捲動，測不出捲軸在哪裡");
            var bar = BarOf(viewer);
            Assert.Equal(window.ClientSize.Width, RightOf(bar), 0.5);
            Assert.Equal(window.ClientSize.Width - Margin, RightOf(content), 0.5);
            Assert.True(RightOf(content) <= LeftOf(bar), $"{page}：內容的右邊 {RightOf(content)} 在捲軸 {LeftOf(bar)} 底下");
        }
    });

    // 插件的左欄自己會捲，捲軸在兩欄中間的空白，不蓋到狀態圖示，也不蓋到右欄
    [Fact]
    public Task PluginList_ScrollsBetweenTheColumns() => OnWindow(async (window, _) =>
    {
        window.Height = window.MinHeight;

        // 「插件」固定在最下面，視窗變矮之後才知道在哪裡
        await HeadlessApp.Until(() => window.ClientSize.Height == window.MinHeight, "視窗沒有變矮");
        Click(window, NavRow(window, "插件"));
        await HeadlessApp.Until(() => window.GetVisualDescendants().OfType<RadioButton>().Any(r => r.Classes.Contains("plugin") && r.IsEffectivelyVisible), "插件畫面沒有插件");
        window.UpdateLayout();

        var row = window.GetVisualDescendants().OfType<RadioButton>().First(r => r.Classes.Contains("plugin") && r.IsEffectivelyVisible);
        var form = window.GetVisualDescendants().OfType<DeskKit.UI.Forms.FormView>().First(f => f.IsEffectivelyVisible);
        var viewer = row.FindAncestorOfType<ScrollViewer>()!;
        Assert.True(RightOf(viewer) - RightOf(row) >= 16, $"捲軸會蓋到「{row}」：右邊只剩 {RightOf(viewer) - RightOf(row)}");
        Assert.True(RightOf(viewer) <= LeftOf(form), $"捲軸的右邊 {RightOf(viewer)} 跑到右欄 {LeftOf(form)}");
    });

    // DeskKit 替沒有 class 的圓點選項畫焦點外框。色塊自己畫一圈，兩個都畫的話會疊在一起
    [Fact]
    public Task AccentSwatch_HasOnlyItsOwnFocusRing() => OnWindow((window, _) =>
    {
        Click(window, NavRow(window, "設定"));
        var swatches = window.GetVisualDescendants().OfType<RadioButton>().Where(r => r.Classes.Contains("swatch")).ToList();
        Assert.Equal(3, swatches.Count);
        Assert.All(swatches, s =>
        {
            s.Focus(NavigationMethod.Tab);
            Assert.Contains(":focus-visible", s.Classes);
            Assert.Null(s.FocusAdorner);
        });
        return Task.CompletedTask;
    });

    private static double LeftOf(Visual visual) => visual.TranslatePoint(default, TopLevel.GetTopLevel(visual)!)!.Value.X;

    private static double RightOf(Visual visual) => LeftOf(visual) + visual.Bounds.Width;

    private static ScrollBar BarOf(ScrollViewer viewer) =>
        viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => ReferenceEquals(b.TemplatedParent, viewer) && b.Orientation == Avalonia.Layout.Orientation.Vertical);

    private Task OnWindow(Func<MainWindow, AppServices, Task> test) => HeadlessApp.RunAsync(async () =>
    {
        var platform = new PlatformServices(new MemorySecretStore(), new FakeToastService(), new FakeStartup(), new FakeWakeMonitor(), new InProcessPluginLauncher())
        {
            OpenBrowser = _ => { }, Network = new FakeReleases(),
        };
        await using var services = new AppServices(new AppFolders(Path.Combine(_root.FullName, "data"), PluginFolder.WithDemoPlugin), platform, _time);
        services.Start();
        services.Settings.Update(s => s with { HasSeenWelcome = true, Appearance = new Appearance(LookStyle.Cards, ColorMode.Light, AccentColor.Teal) });
        var window = new MainWindow(services, _time, effects: false);
        window.Show();
        try
        {
            await test(window, services);
        }
        finally
        {
            window.Close();
        }
    });
}
