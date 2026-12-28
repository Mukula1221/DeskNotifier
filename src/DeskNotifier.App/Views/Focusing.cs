using Avalonia.Controls;
using Avalonia.Input;

namespace DeskNotifier.App.Views;

/// <summary>按了按鈕之後，焦點要移到別的地方時用。</summary>
internal static class Focusing
{
    /// <summary>照使用者剛才是用鍵盤還是滑鼠按 <paramref name="sender"/>，決定焦點怎麼給。用滑鼠按的人不需要看到焦點的外框。</summary>
    public static NavigationMethod MethodOf(object? sender) =>
        sender is Control control && control.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
}
