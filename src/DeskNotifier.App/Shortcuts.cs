using Avalonia.Input;

namespace DeskNotifier.App;

/// <summary>兩個系統不一樣的快速鍵。</summary>
internal static class Shortcuts
{
    /// <summary>快速鍵要一起按的鍵：macOS 是 ⌘，Windows 是 Ctrl。</summary>
    public static KeyModifiers Command { get; } = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>是不是刪除鍵。Mac 鍵盤上標著 delete 的鍵，在這裡是 Backspace。</summary>
    public static bool IsDelete(Key key) => key == Key.Delete || (key == Key.Back && OperatingSystem.IsMacOS());
}
