using Avalonia.Media;

namespace DeskNotifier.Trial.Look;

public sealed record PaletteColors(
    Color Background, Color Panel, Color Card, Color Text, Color Subtle, Color Line, Color Accent, Color AccentBackground);

public static class Palette
{
    public static PaletteColors Get(bool dark, AccentColor accent)
    {
        var (accentColor, accentBackground) = (accent, dark) switch
        {
            (AccentColor.Teal, false) => ("#0F6E56", "#E1F5EE"),
            (AccentColor.Teal, true) => ("#5DCAA5", "#04342C"),
            (AccentColor.Blue, false) => ("#185FA5", "#E6F1FB"),
            (AccentColor.Blue, true) => ("#85B7EB", "#042C53"),
            (AccentColor.Coral, false) => ("#993C1D", "#FAECE7"),
            (AccentColor.Coral, true) => ("#F0997B", "#4A1B0C"),
            _ => throw new ArgumentOutOfRangeException(nameof(accent)),
        };

        return dark
            ? Create("#1C1D1F", "#242528", "#26282B", "#ECECE8", "#A9AAA5", "#3A3C40", accentColor, accentBackground)
            : Create("#FBFBFA", "#F3F3F0", "#FFFFFF", "#232321", "#62625D", "#DEDED8", accentColor, accentBackground);
    }

    // WCAG 的對比公式，1 是完全一樣，21 是黑配白
    public static double Contrast(Color a, Color b)
    {
        var (first, second) = (Luminance(a), Luminance(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static PaletteColors Create(
        string background, string panel, string card, string text, string subtle, string line, string accent, string accentBackground) =>
        new(Color.Parse(background), Color.Parse(panel), Color.Parse(card), Color.Parse(text),
            Color.Parse(subtle), Color.Parse(line), Color.Parse(accent), Color.Parse(accentBackground));

    private static double Luminance(Color color) =>
        (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
