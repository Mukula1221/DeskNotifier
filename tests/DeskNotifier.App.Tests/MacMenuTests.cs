using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;

namespace DeskNotifier.App.Tests;

public sealed class MacMenuTests
{
    [Fact]
    public Task AppMenu_IsInChinese_AndDoesWhatItSays() => HeadlessApp.RunAsync(() =>
    {
        var done = new List<string>();
        var menu = MacMenu.ForApp(Application.Current!, () => done.Add("設定"), () => done.Add("結束"));

        var items = menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator).ToList();
        Assert.Equal(["設定…", "隱藏 Desk Notifier", "結束 Desk Notifier"], items.Select(i => i.Header));
        Assert.Equal([Key.OemComma, Key.H, Key.Q], items.Select(i => i.Gesture!.Key));
        Assert.All(items, i => Assert.Equal(KeyModifiers.Meta, i.Gesture!.KeyModifiers));

        Click(items[0]);
        Click(items[2]);
        Assert.Equal(["設定", "結束"], done);
        return Task.CompletedTask;
    });

    // 關閉和左上角的紅色按鈕一樣，程式還要在選單列繼續執行
    [Fact]
    public Task WindowMenu_Close_OnlyHidesTheWindow() => HeadlessApp.RunAsync(() =>
    {
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        var items = Assert.IsType<NativeMenuItem>(Assert.Single(MacMenu.ForWindow(window).Items)).Menu!.Items.Cast<NativeMenuItem>().ToList();
        Assert.Equal(["縮到最小", "關閉"], items.Select(i => i.Header));

        Click(items[1]);
        Assert.False(window.IsVisible);
        Assert.False(closed);

        window.Show();
        Click(items[0]);
        Assert.Equal(WindowState.Minimized, window.WindowState);
        window.Close();
        return Task.CompletedTask;
    });

    private static void Click(NativeMenuItem item) => ((INativeMenuItemExporterEventsImplBridge)item).RaiseClicked();
}
