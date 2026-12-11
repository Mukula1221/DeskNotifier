using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskKit.Core.Storage;

namespace DeskNotifier.App.Tests;

/// <summary>用主程式真的 <see cref="App"/> 和樣式執行畫面的測試，不需要螢幕也不需要顯示卡。做法照 DeskKit.UI.Tests。</summary>
internal static class HeadlessApp
{
    // 整個測試專案共用一個，而且不關掉：測試結束時正好跑在它的執行緒上，關掉會卡住
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    // UseHeadlessDrawing 預設是 true，畫出來會是空白的
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>在畫面執行緒上執行有 await 的測試，await 之後會回到畫面執行緒。每次呼叫都是新的 <see cref="Application"/>，所以一個測試只呼叫一次。</summary>
    public static Task RunAsync(Func<Task> test) => Session.Dispatch(async () =>
    {
        await test();
        return true;
    }, TestContext.Current.CancellationToken);

    /// <summary>
    /// 讓排進畫面執行緒的工作做完，直到條件成立。只能在 <see cref="RunAsync"/> 裡面用。
    /// 不是等固定的時間，測試的電腦很忙的時候才不會失敗。
    /// </summary>
    public static async Task Until(Func<bool> isDone, string because)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), TimeProvider.System, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        while (!isDone() && watch.Elapsed < TimeSpan.FromSeconds(30));

        Assert.True(isDone(), because);
    }

    /// <summary>一格一格往前跑動畫，直到 <paramref name="isDone"/>。</summary>
    public static void PlayAnimationsUntil(Func<bool> isDone)
    {
        var watch = Stopwatch.StartNew();
        while (!isDone() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            RunDispatcherFor(TimeSpan.FromMilliseconds(20));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(isDone(), "動畫 5 秒還沒跑完。");
    }

    // Avalonia 有時候用 16 ms 的 DispatcherTimer 排動畫的下一格，RunJobs 在沒有工作可做時不會觸發到期的 timer。
    // 用 Thread.Sleep 等的話動畫會停在半路，macOS 的 CI 常遇到。讓 dispatcher 自己跑這段時間，timer 才會觸發
    private static void RunDispatcherFor(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        using var stop = DispatcherTimer.RunOnce(() => frame.Continue = false, time);
        Dispatcher.UIThread.PushFrame(frame);
    }

    /// <summary>動畫往前跑一格。</summary>
    public static void PlayOneFrame()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>把視窗畫出來，存成 artifacts/looks/ 底下的檔案，給人打開來看。</summary>
    public static void SaveLook(Window window, string file)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("視窗沒有畫出任何東西。");

        // 先寫好再換掉，不直接寫進去：同時執行兩份測試時存的是同一個檔案，後來的會因為檔案正在用而失敗
        using var png = new MemoryStream();
        frame.Save(png, PngBitmapEncoderOptions.Default);
        AtomicFile.Write(Path.Combine(RepoRoot(), "artifacts", "looks", file), png.ToArray());
    }

    internal static string RepoRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "DeskNotifier.slnx")))
            folder = folder.Parent ?? throw new DirectoryNotFoundException("找不到 DeskNotifier.slnx，無法定位 repo 根目錄。");
        return folder.FullName;
    }
}
