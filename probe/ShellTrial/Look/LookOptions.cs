namespace DeskNotifier.Trial.Look;

public enum LookStyle { Cards, Lines, Compact }

public enum AccentColor { Teal, Blue, Coral }

public enum ColorMode { System, Light, Dark }

public sealed record LookOptions(LookStyle Style, ColorMode Mode, AccentColor Accent, bool GroupBySource);
