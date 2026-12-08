using Avalonia;
using Avalonia.Controls;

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
        Assert.Equal(["打開", "結束"], Headers(menu));

        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        Assert.Equal(["打開", "重新啟動並更新到 0.5.1", "結束"], Headers(menu));

        // 同一句不再加一次
        tray.ShowUpdate("重新啟動並更新到 0.5.1");
        Assert.Equal(["打開", "重新啟動並更新到 0.5.1", "結束"], Headers(menu));

        ((INativeMenuItemExporterEventsImplBridge)menu.Items[1]).RaiseClicked();
        Assert.Equal(1, updates);

        tray.ShowUpdate(null);
        Assert.Equal(["打開", "結束"], Headers(menu));
        return Task.CompletedTask;
    });

    private static List<string?> Headers(NativeMenu menu) => [.. menu.Items.OfType<NativeMenuItem>().Select(i => i.Header)];
}
