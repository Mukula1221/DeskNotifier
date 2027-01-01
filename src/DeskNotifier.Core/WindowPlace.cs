namespace DeskNotifier.Core;

/// <summary>一個螢幕可以放視窗的範圍，不含工作列。</summary>
/// <param name="X">左邊，實際的點。</param>
/// <param name="Y">上面，實際的點。</param>
/// <param name="Width">寬，實際的點。</param>
/// <param name="Height">高，實際的點。</param>
/// <param name="Scaling">這個螢幕放大幾倍，150% 是 1.5。</param>
/// <param name="IsPrimary">是不是主要的螢幕。</param>
public sealed record ScreenArea(int X, int Y, int Width, int Height, double Scaling, bool IsPrimary);

/// <summary>主視窗打開時的大小和位置。</summary>
/// <param name="Width">寬，螢幕放大之前的。</param>
/// <param name="Height">高，螢幕放大之前的。</param>
/// <param name="X">左邊，實際的點。</param>
/// <param name="Y">上面，實際的點。</param>
public sealed record WindowPlace(double Width, double Height, int X, int Y)
{
    /// <summary>視窗最窄，左側選單 224 加右邊的內容 512。</summary>
    public const double MinWidth = 736;

    /// <summary>視窗最矮。</summary>
    public const double MinHeight = 420;

    // 標題列的高度，和至少要看得到多寬，使用者才拖得回來
    private const double TitleHeight = 32;
    private const double Reachable = 120;

    /// <summary>
    /// 照上次關掉時的樣子。標題列不在任何螢幕上（例如那個螢幕拔掉了），或第一次打開時，放在主要螢幕的中間。螢幕放不下的話縮到九成。
    /// </summary>
    /// <param name="settings">上次存的大小和位置。</param>
    /// <param name="screens">現在有的螢幕。</param>
    /// <returns>打開時的樣子。不知道有哪些螢幕是 null，用作業系統決定的位置。</returns>
    public static WindowPlace? Restore(AppSettings settings, IReadOnlyList<ScreenArea> screens)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(screens);
        if (screens.Count == 0) return null;

        var (width, height) = (Math.Max(settings.WindowWidth, MinWidth), Math.Max(settings.WindowHeight, MinHeight));
        var home = settings is { WindowX: { } x, WindowY: { } y } ? screens.FirstOrDefault(s => ShowsTitle(s, x, y, width)) : null;
        var screen = home ?? screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
        var (mostWidth, mostHeight) = (screen.Width / screen.Scaling, screen.Height / screen.Scaling);
        var fits = width <= mostWidth && height <= mostHeight;
        if (home is not null && fits) return new WindowPlace(width, height, settings.WindowX!.Value, settings.WindowY!.Value);

        if (width > mostWidth) width = Math.Max(MinWidth, Math.Floor(mostWidth * 0.9));
        if (height > mostHeight) height = Math.Max(MinHeight, Math.Floor(mostHeight * 0.9));
        return new WindowPlace(width, height, Middle(screen.X, screen.Width, width * screen.Scaling), Middle(screen.Y, screen.Height, height * screen.Scaling));

        // 螢幕太小放不下時對齊左上角，標題列才按得到
        static int Middle(int start, int room, double size) => start + Math.Max(0, (int)((room - size) / 2));
    }

    private static bool ShowsTitle(ScreenArea screen, int x, int y, double width)
    {
        var shown = Math.Min(x + (width * screen.Scaling), (double)screen.X + screen.Width) - Math.Max(x, screen.X);
        return shown >= Reachable * screen.Scaling && y >= screen.Y - (TitleHeight / 2) && y + (TitleHeight * screen.Scaling) <= (double)screen.Y + screen.Height;
    }
}
