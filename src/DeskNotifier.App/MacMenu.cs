using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;

namespace DeskNotifier.App;

/// <summary>macOS 畫面最上方的選單。Avalonia 自己會加的項目是英文，在 <see cref="Program"/> 關掉了，所以全部自己放。</summary>
internal static class MacMenu
{
    /// <summary>程式名稱底下的選單。</summary>
    /// <param name="app">正在執行的程式。</param>
    /// <param name="showSettings">打開「設定」。</param>
    /// <param name="quit">結束程式，和選單列圖示的「結束」一樣。</param>
    public static NativeMenu ForApp(Application app, Action showSettings, Action quit) =>
    [
        Item("設定…", Key.OemComma, showSettings),
        new NativeMenuItemSeparator(),
        Item("隱藏 Desk Notifier", Key.H, () => app.TryGetFeature<IActivatableLifetime>()?.TryEnterBackground()),
        new NativeMenuItemSeparator(),
        Item("結束 Desk Notifier", Key.Q, quit),
    ];

    /// <summary>「視窗」選單。關閉和按左上角的紅色按鈕一樣，只是收起來。</summary>
    public static NativeMenu ForWindow(Window window) =>
    [
        new NativeMenuItem("視窗")
        {
            Menu =
            [
                Item("縮到最小", Key.M, () => window.WindowState = WindowState.Minimized),
                Item("關閉", Key.W, window.Hide),
            ],
        },
    ];

    private static NativeMenuItem Item(string text, Key key, Action action)
    {
        var item = new NativeMenuItem(text) { Gesture = new KeyGesture(key, KeyModifiers.Meta) };
        item.Click += (_, _) => action();
        return item;
    }
}
