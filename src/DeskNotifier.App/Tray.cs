using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskKit.UI.Look;

namespace DeskNotifier.App;

/// <summary>工作列右邊的常駐圖示。正常是綠底鈴鐺，有異常是橘底驚嘆號，右下角是未讀的數量。只能在畫面執行緒上使用。</summary>
internal sealed class Tray : IDisposable
{
    /// <summary>鈴鐺，24x24 的 SVG path。插件的圖示讀不懂時，通知也用這個。</summary>
    internal const string Bell = "M6 17V11a6 6 0 0 1 12 0v6l2 2H4z M10 21.5h4";
    private const string Exclamation = "M12 4.5v10 M12 19.5h.01";

    // macOS 選單列的圖示只有一個顏色，由系統照深淺填上，所以出問題時換形狀：三角形的驚嘆號
    private const string Warning = "M12 4L21.5 20H2.5z M12 10v4.5 M12 17.2h.01";

    // 設計文件第 6 節配色表的綠和橘，和畫面上的圖示同一個顏色
    internal static readonly Color Normal = Color.Parse("#0F6E56");
    private static readonly Color Problem = Color.Parse("#993C1D");

    // 選單項目的圖示，24x24 的 SVG path：視窗、往下的箭頭、電源
    private const string WindowShape = "M5.5 4.5h13a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1h-13a1 1 0 0 1-1-1v-13a1 1 0 0 1 1-1z M4.5 9h15";
    private const string UpdateShape = "M12 4v11 M7.5 10.5L12 15l4.5-4.5 M5 19.5h14";
    private const string PowerShape = "M12 3.5v8 M6.7 6.7a7.5 7.5 0 1 0 10.6 0";

    // 鈴鐺加一條斜線。暫停中的那一項是「恢復通知」，用沒有斜線的鈴鐺
    private const string PauseShape = Bell + " M4 4l16 16";

    private readonly bool _isMac;
    private readonly TrayIcon _icon;
    private readonly NativeMenu _menu;
    private readonly NativeMenuItem _openItem;
    private readonly NativeMenuItem _updateItem;
    private readonly NativeMenuItem _exitItem;
    private readonly NativeMenuItem _pauseItem;
    private readonly NativeMenuItemSeparator _separator = new();
    private TrayAppearance? _shown;
    private (Color Text, Color Accent)? _colors;
    private bool _isPaused;
    private DateTimeOffset? _shownPause;

    /// <param name="app">圖示屬於哪個程式。</param>
    /// <param name="open">按左鍵或選「打開」。</param>
    /// <param name="exit">選「結束」。</param>
    /// <param name="update">選「重新啟動並更新到 …」。</param>
    /// <param name="pause">選「暫停通知 1 小時」。</param>
    /// <param name="resume">暫停中選「恢復通知」。</param>
    public Tray(Application app, Action open, Action exit, Action update, Action? pause = null, Action? resume = null, bool? isMac = null)
    {
        _isMac = isMac ?? OperatingSystem.IsMacOS();
        _openItem = new NativeMenuItem("打開");
        _openItem.Click += (_, _) => open();
        _exitItem = new NativeMenuItem("結束");
        _exitItem.Click += (_, _) => exit();
        _updateItem = new NativeMenuItem();
        _updateItem.Click += (_, _) => update();
        _pauseItem = new NativeMenuItem();
        _pauseItem.Click += (_, _) => (_isPaused ? resume : pause)?.Invoke();

        _menu = new NativeMenu();
        _menu.Items.Add(_openItem);
        _menu.Items.Add(_separator);
        _menu.Items.Add(_exitItem);

        var colors = Palette.Get(dark: false, Appearance.Default.Accent);
        UseColors(colors.Text, colors.Accent);

        // 還沒有圖案，等第一次 Show 才出現
        _icon = new TrayIcon { Menu = _menu, IsVisible = false };
        MacOSProperties.SetIsTemplateIcon(_icon, true);
        _icon.Clicked += (_, _) => open();
        TrayIcon.SetIcons(app, new TrayIcons { _icon });
    }

    /// <summary>換成新的樣子。和現在一樣就不重畫。</summary>
    public void Show(TrayAppearance appearance)
    {
        if (appearance == _shown) return;

        using (var picture = Draw(appearance, _isMac))
            _icon.Icon = new WindowIcon(picture);
        _icon.ToolTipText = appearance.ToolTip;
        _icon.IsVisible = true;
        _shown = appearance;
    }

    /// <summary>主程式下載好新版時，在分隔線上面放「重新啟動並更新到 0.5.1」，「結束」和它中間隔一條線。</summary>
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
        if (!isShown) _menu.Items.Insert(_menu.Items.IndexOf(_separator), _updateItem);
    }


    /// <summary>在「打開」下面放「暫停通知 1 小時」，暫停中換成「恢復通知（暫停到 15:30）」。第一次呼叫才放進選單。</summary>
    /// <param name="pausedUntil">暫停到什麼時候，換成要顯示的時區。沒有暫停是 null。</param>
    public void ShowPause(DateTimeOffset? pausedUntil)
    {
        var isShown = _menu.Items.Contains(_pauseItem);
        if (isShown && pausedUntil == _shownPause) return;

        _shownPause = pausedUntil;
        _isPaused = pausedUntil is not null;
        _pauseItem.Header = pausedUntil is { } until ? $"恢復通知（暫停到 {until:HH:mm}）" : "暫停通知 1 小時";
        if (_colors is { } colors && !_isMac) _pauseItem.Icon = LineIcon(_isPaused ? Bell : PauseShape, colors.Text);
        if (!isShown) _menu.Items.Insert(_menu.Items.IndexOf(_openItem) + 1, _pauseItem);
    }
    /// <summary>
    /// 用選單現在的顏色重畫選單項目的圖示。「重新啟動並更新」用主題色，提醒使用者有新版。和現在一樣就不重畫。
    /// </summary>
    /// <param name="text">選單的文字顏色。</param>
    /// <param name="accent">選單的主題色。</param>
    public void UseColors(Color text, Color accent)
    {
        // macOS 的選單跟著系統的深淺，不跟著設定裡的外觀，圖示的顏色會對不上，所以不放
        if (_colors == (text, accent) || _isMac) return;

        // 舊的圖不 Dispose：選單開著的話還在畫，交給 GC 收
        _openItem.Icon = LineIcon(WindowShape, text);
        _updateItem.Icon = LineIcon(UpdateShape, accent);
        _exitItem.Icon = LineIcon(PowerShape, text);
        _pauseItem.Icon = LineIcon(_isPaused ? Bell : PauseShape, text);
        _colors = (text, accent);
    }

    /// <summary>畫常駐圖示。用完由呼叫端處理掉。</summary>
    internal static Bitmap Draw(TrayAppearance appearance, bool isMac) => isMac
        ? MenuBarIcon.Draw(appearance.HasProblem ? Warning : Bell, appearance.Badge)
        : BadgeIcon.Draw(appearance.HasProblem ? Problem : Normal, appearance.HasProblem ? Exclamation : Bell, appearance.Badge);

    // 選單把圖示縮成 16 點顯示。用 32 個像素畫，螢幕放大 200% 時才不會糊。
    // 不用 192 DPI 標成 16 點：Avalonia 12.2.1 畫這種圖時只取左上角四分之一再放大
    private static Bitmap LineIcon(string shape, Color color)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32));
        using var canvas = bitmap.CreateDrawingContext();
        using (canvas.PushTransform(Matrix.CreateScale(32.0 / 24, 32.0 / 24)))
            canvas.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.75, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Geometry.Parse(shape));
        return bitmap;
    }

    /// <summary>從工作列拿掉。沒有拿掉的話，程式結束後圖示會留到滑鼠移過去才消失。</summary>
    public void Dispose() => _icon.Dispose();
}
