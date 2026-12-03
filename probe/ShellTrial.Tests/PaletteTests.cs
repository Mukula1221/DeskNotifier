using Avalonia.Media;
using DeskNotifier.Trial.Look;

namespace DeskNotifier.Trial.Tests;

public class PaletteTests
{
    public static MatrixTheoryData<bool, AccentColor> Combinations =>
        new([false, true], [AccentColor.Teal, AccentColor.Blue, AccentColor.Coral]);

    [Fact]
    public void Contrast_BlackOnWhite_Is21() =>
        Assert.Equal(21, Palette.Contrast(Colors.Black, Colors.White), 1);

    [Theory]
    [MemberData(nameof(Combinations))]
    public void EveryCombination_IsReadable(bool dark, AccentColor accent)
    {
        var p = Palette.Get(dark, accent);
        foreach (var background in new[] { p.Background, p.Panel, p.Card, p.AccentBackground })
        {
            Assert.True(Palette.Contrast(p.Text, background) >= 4.5);
            Assert.True(Palette.Contrast(p.Subtle, background) >= 4.5);
        }

        Assert.True(Palette.Contrast(p.Accent, p.AccentBackground) >= 4.5);
    }
}
