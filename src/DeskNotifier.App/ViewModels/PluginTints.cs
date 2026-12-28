using Avalonia.Media;
using Avalonia.Media.Immutable;
using DeskKit.UI.Look;

namespace DeskNotifier.App.ViewModels;

/// <summary>插件圖示的顏色。</summary>
/// <param name="Icon">圖示的線。</param>
/// <param name="Tile">圖示後面的淡底。</param>
internal sealed record PluginTint(IBrush Icon, IBrush Tile);

/// <summary>
/// 每個插件自己的顏色，太淺或太深的調到在現在的外觀上看得清楚，和 DeskKit 處理系統主題色的方法一樣。
/// 同一個顏色只算一次，清單有上千則時共用同一組筆刷。
/// </summary>
/// <param name="palette">視窗現在的顏色，換外觀要建新的。</param>
internal sealed class PluginTints(PaletteColors palette)
{
    private readonly PluginTint _plain = TintOf(palette);
    private readonly Dictionary<Color, PluginTint> _known = [];

    /// <param name="color">插件的代表色。沒有給或讀不懂是 null，用主題色。</param>
    public PluginTint Of(Color? color)
    {
        if (color is not { } own) return _plain;
        if (!_known.TryGetValue(own, out var tint)) _known[own] = tint = TintOf(Palette.WithAccent(palette, own));
        return tint;
    }

    private static PluginTint TintOf(PaletteColors colors) => new(new ImmutableSolidColorBrush(colors.Accent), new ImmutableSolidColorBrush(colors.AccentBackground));
}
