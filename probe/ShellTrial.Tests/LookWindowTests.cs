using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DeskNotifier.Trial.Look;

namespace DeskNotifier.Trial.Tests;

public class LookWindowTests
{
    // 每個測試各開一個再關閉會卡住，因為測試結束時正好跑在要關閉的執行緒上
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    [Fact]
    public Task EveryStyle_IsDrawn_InLightAndDark() => OnWindow(window =>
    {
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            var light = Draw(window, style, ColorMode.Light);
            var dark = Draw(window, style, ColorMode.Dark);

            Assert.NotEqual(light, dark);
        }
    });

    [Fact]
    public Task TrayIcons_AreDrawn_AndDiffer() => OnWindow(_ =>
    {
        var normal = SaveIcon(TrayIconImages.Normal(), "tray-normal.png");
        var alert = SaveIcon(TrayIconImages.Alert(), "tray-alert.png");

        Assert.NotEqual(normal, alert);
    });

    [Fact]
    public Task Launching_ShowsAWindow_WithEverythingTheTrayMenuHas() => OnWindow(_ =>
    {
        var window = ((TrialApp)Application.Current!).StartWindow;

        window.CaptureRenderedFrame()!.Save(ImageFile("start-window.png"), PngBitmapEncoderOptions.Default);
        Assert.True(window.IsVisible);
        Assert.Equal(
            ["跳一則通知", "更新同一則通知", "收回通知", "切換成異常圖示", "打開介面樣張", "結束"],
            window.GetVisualDescendants().OfType<Button>().Select(b => b.Content));
    });

    [Fact]
    public Task ClosingTheStartWindow_KeepsItReadyToOpenAgain() => OnWindow(_ =>
    {
        var app = (TrialApp)Application.Current!;

        app.StartWindow.Close();
        Assert.False(app.StartWindow.IsVisible);

        app.ShowStartWindow();
        Assert.True(app.StartWindow.IsVisible);
    });

    [Fact]
    public Task Grouping_FollowsTheChoice() => OnWindow(window =>
    {
        window.Apply(window.Options with { GroupBySource = false });
        Assert.Equal(["今天", "昨天"], window.Groups.Select(g => g.Name));

        window.Apply(window.Options with { GroupBySource = true });
        Assert.Equal(["Mattermost", "Mail2000"], window.Groups.Select(g => g.Name));
    });

    [Fact]
    public Task Choices_ShowTheCurrentLook() => OnWindow(window =>
    {
        window.Apply(new LookOptions(LookStyle.Compact, ColorMode.Dark, AccentColor.Coral, GroupBySource: true));

        var selected = window.GetVisualDescendants().OfType<RadioButton>().Where(c => c.IsChecked == true);
        Assert.Equal(["緊湊", "深色", "橘", "依來源"], selected.Select(c => c.Content));
    });

    [Fact]
    public Task SystemMode_FollowsTheSystem() => OnWindow(window =>
    {
        window.Apply(window.Options with { Mode = ColorMode.System });

        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Assert.Equal(Palette.Get(dark: true, AccentColor.Teal), window.Colors);

        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        Assert.Equal(Palette.Get(dark: false, AccentColor.Teal), window.Colors);
    });

    [Fact]
    public Task Keyboard_CanChangeTheLook() => OnWindow(window =>
    {
        TabTo(window, "深色");
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);

        Assert.Equal(ColorMode.Dark, window.Options.Mode);
    });

    [Fact]
    public Task Keyboard_CanMarkEverythingAsSeen() => OnWindow(window =>
    {
        TabTo(window, "全部看過了");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Empty(window.Groups);
    });

    private static void TabTo(LookWindow window, string text)
    {
        for (var i = 0; i < 40; i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            if (window.FocusManager?.GetFocusedElement() is ContentControl { Content: string content } && content == text)
            {
                return;
            }
        }

        Assert.Fail($"用 Tab 走不到「{text}」");
    }

    private static byte[] Draw(LookWindow window, LookStyle style, ColorMode mode)
    {
        window.Apply(window.Options with { Style = style, Mode = mode });
        var file = ImageFile($"{style}-{mode}.png".ToLowerInvariant());
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(file, PngBitmapEncoderOptions.Default);
        return File.ReadAllBytes(file);
    }

    private static byte[] SaveIcon(Bitmap icon, string name)
    {
        icon.Save(ImageFile(name), PngBitmapEncoderOptions.Default);
        return File.ReadAllBytes(ImageFile(name));
    }

    private static string ImageFile(string name) =>
        Path.Combine(Directory.CreateDirectory(Path.Combine(RepositoryRoot(), "artifacts", "looks")).FullName, name);

    private static Task OnWindow(Action<LookWindow> test) => Session.Dispatch(
        () =>
        {
            var window = new LookWindow();
            window.Show();
            test(window);
            window.Close();
        },
        TestContext.Current.CancellationToken);

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "DeskNotifier.slnx")))
        {
            folder = folder.Parent ?? throw new DirectoryNotFoundException("找不到 DeskNotifier.slnx");
        }

        return folder.FullName;
    }

    private static class HeadlessApp
    {
        // UseHeadlessDrawing 預設是 true，畫出來會是空白的
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TrialApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
