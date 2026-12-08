using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DeskKit.UI;

namespace DeskNotifier.App;

/// <summary>工作列右邊的常駐圖示。正常是綠底鈴鐺，有異常是橘底驚嘆號，右下角是未讀的數量。只能在畫面執行緒上使用。</summary>
internal sealed class Tray : IDisposable
{
    /// <summary>鈴鐺，24x24 的 SVG path。插件的圖示讀不懂時，通知也用這個。</summary>
    internal const string Bell = "M6 17V11a6 6 0 0 1 12 0v6l2 2H4z M10 21.5h4";
    private const string Exclamation = "M12 4.5v10 M12 19.5h.01";

    // 設計文件第 6 節配色表的綠和橘，和畫面上的圖示同一個顏色
    internal static readonly Color Normal = Color.Parse("#0F6E56");
    private static readonly Color Problem = Color.Parse("#993C1D");

    private readonly TrayIcon _icon;
    private readonly NativeMenu _menu;
    private readonly NativeMenuItem _updateItem;
    private TrayAppearance? _shown;

    /// <param name="app">圖示屬於哪個程式。</param>
    /// <param name="open">按左鍵或選「打開」。</param>
    /// <param name="exit">選「結束」。</param>
    /// <param name="update">選「重新啟動並更新到 …」。</param>
    public Tray(Application app, Action open, Action exit, Action update)
    {
        var openItem = new NativeMenuItem("打開");
        openItem.Click += (_, _) => open();
        var exitItem = new NativeMenuItem("結束");
        exitItem.Click += (_, _) => exit();
        _updateItem = new NativeMenuItem();
        _updateItem.Click += (_, _) => update();

        _menu = new NativeMenu();
        _menu.Items.Add(openItem);
        _menu.Items.Add(exitItem);

        // 還沒有圖案，等第一次 Show 才出現
        _icon = new TrayIcon { Menu = _menu, IsVisible = false };
        _icon.Clicked += (_, _) => open();
        TrayIcon.SetIcons(app, new TrayIcons { _icon });
    }

    /// <summary>換成新的樣子。和現在一樣就不重畫。</summary>
    public void Show(TrayAppearance appearance)
    {
        if (appearance == _shown) return;

        using (var picture = BadgeIcon.Draw(appearance.HasProblem ? Problem : Normal, appearance.HasProblem ? Exclamation : Bell, appearance.Badge))
            _icon.Icon = new WindowIcon(picture);
        _icon.ToolTipText = appearance.ToolTip;
        _icon.IsVisible = true;
        _shown = appearance;
    }

    /// <summary>主程式下載好新版時，在「結束」上面放「重新啟動並更新到 0.5.1」。</summary>
    /// <param name="text">那一項的字，null 的話拿掉。</param>
    public void ShowUpdate(string? text)
    {
        var isShown = _menu.Items.Contains(_updateItem);
        if (text is null)
        {
            if (isShown) _menu.Items.Remove(_updateItem);
            return;
        }

        _updateItem.Header = text;
        if (!isShown) _menu.Items.Insert(_menu.Items.Count - 1, _updateItem);
    }

    /// <summary>從工作列拿掉。沒有拿掉的話，程式結束後圖示會留到滑鼠移過去才消失。</summary>
    public void Dispose() => _icon.Dispose();
}
