using Avalonia.Input;

namespace DeskNotifier.App;

/// <summary>兩個系統不一樣的快速鍵。</summary>
internal static class Shortcuts
{
    /// <summary>快速鍵要一起按的鍵：macOS 是 ⌘，Windows 是 Ctrl。</summary>
    public static KeyModifiers Command { get; } = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>是不是「重新整理」：macOS 是 ⌘R，Windows 是 F5，和瀏覽器一樣。</summary>
    public static bool IsRefresh(KeyEventArgs e) =>
        OperatingSystem.IsMacOS() ? e is { Key: Key.R, KeyModifiers: KeyModifiers.Meta } : e is { Key: Key.F5, KeyModifiers: KeyModifiers.None };

    /// <summary>是不是刪除鍵。Mac 鍵盤上標著 delete 的鍵，在這裡是 Backspace。</summary>
    public static bool IsDelete(Key key) => key == Key.Delete || (key == Key.Back && OperatingSystem.IsMacOS());
}
