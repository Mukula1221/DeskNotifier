using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskNotifier.App.Views;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.App.Tests;

/// <summary>畫面測試共用的動作：找看得到的東西、點、按鍵。只能在 <see cref="HeadlessApp.RunAsync"/> 裡面用。</summary>
internal static class ViewActions
{
    public static List<string> Texts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }).Select(t => t.Text!)];

    // 主視窗左側選單看得到的列，由上到下
    public static List<RadioButton> NavRows(MainWindow window) =>
        [.. window.GetVisualDescendants().OfType<SideNav>().Single().GetVisualDescendants().OfType<RadioButton>()];

    public static RadioButton NavRow(MainWindow window, string text) => Assert.Single(NavRows(window), r => ((SideNavItem)r.DataContext!).Text == text);

    public static List<string> NavTexts(MainWindow window) => [.. NavRows(window).Select(r => ((SideNavItem)r.DataContext!).Text)];

    public static Button ButtonWith(Visual root, string text) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Content as string == text);

    public static bool HasButton(Visual root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && b.Content as string == text);

    /// <summary>上下兩邊都在捲動的範圍裡。</summary>
    public static bool IsInView(Control control)
    {
        var viewer = control.FindAncestorOfType<ScrollViewer>()!;
        var top = control.TranslatePoint(default, viewer)!.Value.Y;
        return control.IsEffectivelyVisible && top >= 0 && top + control.Bounds.Height <= viewer.Viewport.Height + 0.5;
    }

    public static Point CenterOf(Window window, Control control)
    {
        window.UpdateLayout();
        return control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
    }

    public static void ClickAt(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>先捲到看得到再點，像使用者會做的。</summary>
    public static void Click(Window window, Control control)
    {
        window.UpdateLayout();
        control.BringIntoView();
        ClickAt(window, CenterOf(window, control));
    }

    public static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    public static IInputElement? Focused(Window window) => window.FocusManager!.GetFocusedElement();

    public static void TabTo(Window window, Control target)
    {
        for (var presses = 0; Focused(window) != target; presses++)
        {
            Assert.True(presses < 40, $"用 Tab 走不到 {target}");
            Press(window, PhysicalKey.Tab);
        }
    }

    /// <summary>等主視窗打開 <typeparamref name="T"/> 這種小視窗，外觀要和主視窗一樣。</summary>
    public static async Task<T> DialogAsync<T>(MainWindow window)
        where T : Window
    {
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 1, $"沒有打開 {typeof(T).Name}");
        var dialog = Assert.IsType<T>(window.OwnedWindows[0]);
        dialog.UpdateLayout();
        Assert.Contains(window.ViewModel.Appearance.Style.ToString().ToLowerInvariant(), dialog.Classes);
        Assert.Equal(window.ActualThemeVariant, dialog.ActualThemeVariant);
        return dialog;
    }

    /// <summary>
    /// 測試做完，關掉視窗和主程式的零件。檢查沒過的時候，不理會取消的假插件可能還在等 <paramref name="time"/> 走 10 秒，
    /// 所以關不掉就往前撥。不撥的話測試會一直卡住，也看不到是哪個檢查沒過。
    /// </summary>
    public static async Task CloseAsync(MainWindow window, AppServices services, FakeTimeProvider time)
    {
        window.Close();
        var closing = services.DisposeAsync().AsTask();
        for (var i = 0; i < 6 && await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(5))) != closing; i++) time.Advance(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>每一段文字都放得下，沒有被截斷，上下也沒有被切掉。</summary>
    public static void ExpectTextIsWhole(Visual root, Appearance look)
    {
        foreach (var text in root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 }))
        {
            Assert.True(text.Bounds.Height >= text.TextLayout.Height - 0.5, $"{look}：「{text.Text}」的上面或下面被切掉了。");
            Assert.True(text.TextLayout.TextLines.All(l => !l.HasCollapsed), $"{look}：「{text.Text}」放不下，被截斷了。");
        }
    }
}
