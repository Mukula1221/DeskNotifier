using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace DeskNotifier.Probe;

public static class PluginLoadProbe
{
    private const string FileName = "SamplePlugin.dll";
    private const string Step = "載入沒有簽章的插件檔";

    public static void Run(ProbeReport report, string baseFolder)
    {
        var folder = Path.Combine(baseFolder, Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, FileName);
        try
        {
            Directory.CreateDirectory(folder);
            WriteSamplePlugin(file);
            var reply = LoadAndCall(file);
            report.Add(Step, reply == "pong" ? CheckOutcome.Passed : CheckOutcome.Failed, $"插件回應 {reply}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Add(Step, CheckOutcome.Failed,
                $"插件檔寫不進去或載入不了，可能被電腦的防護軟體擋下（錯誤碼 0x{ex.HResult:X8}）");
        }
        finally
        {
            DeleteFolder(folder, report);
        }
    }

    private static void WriteSamplePlugin(string file)
    {
        using var source = typeof(PluginLoadProbe).Assembly.GetManifestResourceStream(FileName)!;
        using var target = File.Create(file);
        source.CopyTo(target);
    }

    // 獨立成一個不能合併的方法，離開後才沒有東西抓著插件，檔案才刪得掉
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? LoadAndCall(string file)
    {
        var context = new AssemblyLoadContext("SamplePlugin", isCollectible: true);
        try
        {
            var plugin = context.LoadFromAssemblyPath(file).GetType("DeskNotifier.Probe.Sample.SamplePlugin")!;
            return (string?)plugin.GetMethod("Ping")!.Invoke(null, null);
        }
        finally
        {
            context.Unload();
        }
    }

    private static void DeleteFolder(string folder, ProbeReport report)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        // 卸載插件要等 GC 回收，通常要好幾次
        for (var i = 0; i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Add("清除測試檔", CheckOutcome.Info, "測試用的插件檔沒有刪掉，可以自己刪除 DeskNotifierProbe 資料夾");
        }
    }
}
