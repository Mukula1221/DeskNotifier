using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace DeskNotifier.App.Tests;

// 設計第 12.3 節：下載好、等重新啟動時，常駐圖示選單在「結束」上面多一項
public sealed class TrayTests
{
    [Fact]
    public Task Update_IsAddedAboveExit_ThenRemoved() => HeadlessApp.RunAsync(() =>
    {
        var updates = 0;
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => updates++);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        Assert.Equal(["打開", "-", "結束"], Headers(menu));

        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        Assert.Equal(["打開", "重新啟動並更新到 0.5.1", "-", "結束"], Headers(menu));

        // 同一句不再加一次
        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        Assert.Equal(["打開", "重新啟動並更新到 0.5.1", "-", "結束"], Headers(menu));

        ((INativeMenuItemExporterEventsImplBridge)menu.Items[1]).RaiseClicked();
        Assert.Equal(1, updates);

        tray.ShowUpdate(null);
        Assert.Equal(["打開", "-", "結束"], Headers(menu));
        return Task.CompletedTask;
    });

    // 照 Windows 11 的選單：每一項左邊有線條圖示，用 32 點畫，縮成 16 點顯示
    [Fact]
    public Task EveryItem_HasAnIcon() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, isMac: false);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        tray.ShowUpdate("重新啟動並更新到 0.5.1");

        var items = Items(menu).ToList();
        Assert.Equal(3, items.Count);
        Assert.All(items, item =>
        {
            var icon = Assert.IsAssignableFrom<Bitmap>(item.Icon);
            Assert.Equal(new PixelSize(32, 32), icon.PixelSize);
        });
        return Task.CompletedTask;
    });

    // 選單跟著程式的明暗變，圖示的線要跟著換顏色，不然深色選單上會是黑線
    [Fact]
    public Task UseColors_RedrawsTheIcons() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, isMac: false);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        var text = Color.Parse("#F0F0F0");
        var accent = Color.Parse("#C5A3F5");

        tray.UseColors(text, accent);

        var items = Items(menu).ToList();
        Assert.Equal(text, Strongest(items[0].Icon!));
        Assert.Equal(accent, Strongest(items[1].Icon!));
        Assert.Equal(text, Strongest(items[2].Icon!));

        // 更新那一項拿掉再出現，也是新的顏色
        tray.ShowUpdate(null);
        tray.ShowUpdate("重新啟動並更新到 0.5.2");
        Assert.Equal(accent, Strongest(Items(menu).ElementAt(1).Icon!));
        return Task.CompletedTask;
    });

    // 通知規則的設計（2026-12-09）：「打開」下面放「暫停通知 1 小時」，暫停中換成「恢復通知（暫停到 15:30）」
    [Fact]
    public Task Pause_IsUnderOpen_AndChangesWhilePaused() => HeadlessApp.RunAsync(() =>
    {
        var (pauses, resumes) = (0, 0);
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, () => pauses++, () => resumes++);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;

        tray.ShowPause(null);
        Assert.Equal(["打開", "暫停通知 1 小時", "-", "結束"], Headers(menu));
        ((INativeMenuItemExporterEventsImplBridge)menu.Items[1]).RaiseClicked();
        Assert.Equal((1, 0), (pauses, resumes));

        tray.ShowPause(new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.FromHours(8)));
        Assert.Equal(["打開", "恢復通知（暫停到 15:30）", "-", "結束"], Headers(menu));
        ((INativeMenuItemExporterEventsImplBridge)menu.Items[1]).RaiseClicked();
        Assert.Equal((1, 1), (pauses, resumes));

        tray.ShowPause(null);
        Assert.Equal(["打開", "暫停通知 1 小時", "-", "結束"], Headers(menu));

        // 有新版時，「重新啟動並更新」放在分隔線上面
        tray.ShowUpdate("重新啟動並更新到 0.7.1");
        Assert.Equal(["打開", "暫停通知 1 小時", "重新啟動並更新到 0.7.1", "-", "結束"], Headers(menu));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Pause_HasAnIcon_InTheMenuColor() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, () => { }, () => { }, isMac: false);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        tray.ShowPause(null);
        var text = Color.Parse("#F0F0F0");

        tray.UseColors(text, Color.Parse("#C5A3F5"));
        var pause = Items(menu).ElementAt(1);
        Assert.Equal(new PixelSize(32, 32), Assert.IsAssignableFrom<Bitmap>(pause.Icon).PixelSize);
        Assert.Equal(text, Strongest(pause.Icon!));
        var before = Pixels(pause.Icon!);

        // 換成恢復的圖示，也是選單的文字顏色
        tray.ShowPause(new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.FromHours(8)));
        Assert.NotEqual(before, Pixels(pause.Icon!));
        Assert.Equal(text, Strongest(pause.Icon!));
        return Task.CompletedTask;
    });

    // 每一則新通知都會更新常駐圖示，暫停的狀態沒變時不重畫圖示
    [Fact]
    public Task ShowPause_SameState_KeepsTheIcon() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, () => { }, () => { }, isMac: false);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        tray.ShowPause(null);
        var icon = Items(menu).ElementAt(1).Icon;

        tray.ShowPause(null);

        Assert.Same(icon, Items(menu).ElementAt(1).Icon);
        return Task.CompletedTask;
    });

    // macOS 的選單跟著系統的深淺，圖示照設定的外觀畫的話，淺色選單上可能是白線
    [Fact]
    public Task Mac_MenuHasNoIcons() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, () => { }, () => { }, isMac: true);
        var menu = TrayIcon.GetIcons(Application.Current!)![0].Menu!;
        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        tray.ShowPause(null);
        tray.UseColors(Color.Parse("#F0F0F0"), Color.Parse("#C5A3F5"));
        tray.ShowPause(new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.FromHours(8)));

        Assert.Equal(4, Items(menu).Count());
        Assert.All(Items(menu), item => Assert.Null(item.Icon));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Show_PutsTheIconOnTheTaskbar_WithItsText() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, isMac: false);
        var icon = TrayIcon.GetIcons(Application.Current!)![0];
        Assert.False(icon.IsVisible);

        tray.Show(new TrayAppearance("3", false, "3 則未讀"));

        Assert.True(icon.IsVisible);
        Assert.NotNull(icon.Icon);
        Assert.Equal("3 則未讀", icon.ToolTipText);

        var first = icon.Icon;
        tray.Show(new TrayAppearance(null, false, "沒有新通知"));
        Assert.NotSame(first, icon.Icon);
        Assert.Equal("沒有新通知", icon.ToolTipText);
        return Task.CompletedTask;
    });

    // 正常是綠底鈴鐺，有異常是橘底驚嘆號。中間那個點，空心的鈴鐺看得到底色，驚嘆號是白線
    [Fact]
    public Task Windows_ProblemChangesTheColorAndTheShape() => HeadlessApp.RunAsync(() =>
    {
        using var normal = Tray.Draw(new TrayAppearance(null, false, "沒有新通知"), isMac: false);
        using var problem = Tray.Draw(new TrayAppearance(null, true, "連不上"), isMac: false);

        Assert.Equal((Color.Parse("#0F6E56"), Color.Parse("#0F6E56")), (Strongest(normal), ColorAt(normal, 32, 30)));
        Assert.Equal((Color.Parse("#993C1D"), Colors.White), (Strongest(problem), ColorAt(problem, 32, 30)));
        return Task.CompletedTask;
    });

    // macOS 的圖示只有一個顏色，由系統照選單列的深淺填，所以未讀數寫在旁邊，出問題時換形狀
    [Fact]
    public Task Mac_IconIsATemplate_WithTheCountBeside() => HeadlessApp.RunAsync(() =>
    {
        using var tray = new Tray(Application.Current!, () => { }, () => { }, () => { }, isMac: true);
        Assert.True(MacOSProperties.GetIsTemplateIcon(TrayIcon.GetIcons(Application.Current!)![0]));

        var (normal, normalWidth) = Look(new TrayAppearance(null, false, "沒有未讀"));
        var (_, countWidth) = Look(new TrayAppearance("3", false, "3 則未讀"));
        var (problem, problemWidth) = Look(new TrayAppearance(null, true, "連不上"));

        Assert.True(countWidth > normalWidth, "未讀數要寫在圖案旁邊");
        Assert.Equal(normalWidth, problemWidth);
        Assert.NotEqual(normal, problem);
        return Task.CompletedTask;

        static (byte[] Png, int Width) Look(TrayAppearance appearance)
        {
            using var picture = Tray.Draw(appearance, isMac: true);
            using var file = new MemoryStream();
            picture.Save(file, PngBitmapEncoderOptions.Default);
            return (file.ToArray(), picture.PixelSize.Width);
        }
    });

    private static List<string?> Headers(NativeMenu menu) =>
        [.. menu.Items.Select(i => i is NativeMenuItemSeparator ? "-" : ((NativeMenuItem)i).Header)];

    private static IEnumerable<NativeMenuItem> Items(NativeMenu menu) =>
        menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator);

    // 線條邊緣是半透明，取最不透明的那個點。線的中間完全不透明，預乘透明度也不會改到顏色
    private static Color Strongest(Bitmap bitmap)
    {
        var best = Pixels(bitmap).MaxBy(c => c.A);
        return Color.FromRgb(best.R, best.G, best.B);
    }

    private static Color ColorAt(Bitmap bitmap, int x, int y) => Pixels(bitmap)[(y * bitmap.PixelSize.Width) + x];

    private static Color[] Pixels(Bitmap bitmap)
    {
        var (width, height) = (bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        using var copy = new WriteableBitmap(bitmap.PixelSize, bitmap.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = copy.Lock();
        bitmap.CopyPixels(buffer);
        var bytes = new byte[buffer.RowBytes * height];
        Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
        var colors = new Color[width * height];
        for (var i = 0; i < colors.Length; i++)
        {
            var at = (i / width * buffer.RowBytes) + (i % width * 4);
            colors[i] = Color.FromArgb(bytes[at + 3], bytes[at + 2], bytes[at + 1], bytes[at]);
        }

        return colors;
    }
}
