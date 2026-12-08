using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace DeskNotifier.PluginPack;

/// <summary>
/// 從插件的 <c>.csproj</c> 打包插件檔：先 <c>dotnet publish</c> 到暫存資料夾，再把自己啟動一次，在子程序裡載入插件檢查、打包。
/// 載入過的 DLL 在程序結束前都被鎖住，所以載入和刪暫存資料夾不能是同一個程序。
/// </summary>
internal static class ProjectPacker
{
    /// <summary>子程序的參數：打包，印出插件檔的路徑。</summary>
    public const string PackCommand = "--pack-folder";

    /// <summary>子程序的參數：打包，印出插件檔的路徑和插件的介紹（JSON 一行）。</summary>
    public const string DescribeCommand = "--describe-pack-folder";

    // 預設會把中文轉成 \uXXXX，整行都是 ASCII，子程序用哪一種主控台編碼都讀得懂
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>打包一個插件，子程序印的東西直接給維護者看。</summary>
    /// <returns>子程序的結束碼。</returns>
    /// <exception cref="InvalidOperationException">找不到專案檔、啟動不了 dotnet，或 <c>dotnet publish</c> 失敗。訊息可以直接給維護者看。</exception>
    /// <exception cref="IOException">讀寫暫存資料夾失敗。</exception>
    public static int Pack(string project, string output) => PublishAndRun(project, output, PackCommand, capture: false).ExitCode;

    /// <summary>發布時用：打包一個插件，拿到插件檔的路徑和插件索引要用的介紹。</summary>
    /// <exception cref="InvalidOperationException">沒有打包，訊息是原因。</exception>
    /// <exception cref="IOException">讀寫暫存資料夾失敗。</exception>
    public static PackedPlugin PackForRelease(string project, string output)
    {
        var (exitCode, printed, error) = PublishAndRun(project, output, DescribeCommand, capture: true);
        if (exitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(project)} 沒有打包：{error.Trim()}");

        return ReadDescription(printed, Path.GetFileName(project));
    }

    /// <summary>在子程序裡印出 <see cref="ReadDescription"/> 要讀的那一行。</summary>
    public static string Describe(PackedPlugin packed) => JsonSerializer.Serialize(packed, JsonOptions);

    /// <summary>讀子程序印出的插件介紹。</summary>
    /// <exception cref="InvalidOperationException">沒有印，或看不懂。</exception>
    public static PackedPlugin ReadDescription(string printed, string projectName)
    {
        // 插件的建構式也可能印東西，介紹在最後一行
        var last = printed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        try
        {
            return JsonSerializer.Deserialize<PackedPlugin>(last ?? "", JsonOptions) is { Path.Length: > 0 } packed
                ? packed
                : throw new InvalidOperationException($"{projectName} 打包後沒有回傳插件的介紹。");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{projectName} 打包後回傳的插件介紹看不懂：{last}", ex);
        }
    }

    private static (int ExitCode, string Output, string Error) PublishAndRun(string project, string output, string command, bool capture)
    {
        if (!File.Exists(project) || !string.Equals(Path.GetExtension(project), ".csproj", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"找不到插件的專案檔：{project}");

        // 資料夾名稱要等於主檔名稱，PluginLoader 才找得到
        var work = Directory.CreateTempSubdirectory("desk-notifier-pack-");
        var publishFolder = Path.Combine(work.FullName, Path.GetFileNameWithoutExtension(project));
        try
        {
            var publish = Publish(project, publishFolder);
            if (publish is not null) throw new InvalidOperationException($"{publish}{Environment.NewLine}dotnet publish 失敗，沒有打包。");
            return RunChild(command, publishFolder, output, capture);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("啟動不了 dotnet，請確認有裝 .NET SDK。", ex);
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"暫存資料夾沒有刪掉，可以自己刪：{work.FullName}");
            }
        }
    }

    // 把自己再啟動一次來打包。不收子程序輸出的話，印的東西原樣交給維護者
    private static (int ExitCode, string Output, string Error) RunChild(string command, string publishFolder, string output, bool capture)
    {
        // dotnet run 用 dotnet 啟動 dll，這時候 ProcessPath 是 dotnet，要把 dll 接在後面
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("找不到目前執行的程式。");
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = capture, RedirectStandardError = capture };
        if (capture)
        {
            start.StandardOutputEncoding = Encoding.UTF8;
            start.StandardErrorEncoding = Encoding.UTF8;
        }

        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        foreach (var argument in new[] { command, publishFolder, "--output", output })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("啟動不了打包的子程序。");
        if (!capture)
        {
            process.WaitForExit();
            return (process.ExitCode, "", "");
        }

        // 兩個輸出都要同時讀，不然其中一個塞滿，子程序會卡住
        var error = process.StandardError.ReadToEndAsync();
        var printed = process.StandardOutput.ReadToEnd();
        var errorText = error.GetAwaiter().GetResult();
        process.WaitForExit();
        return (process.ExitCode, printed, errorText);
    }

    // 成功回傳 null，失敗回傳 dotnet publish 印出的內容
    private static string? Publish(string project, string output)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "publish", Path.GetFullPath(project), "-c", "Release", "-o", output, "--nologo" })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("啟動不了 dotnet。");

        // 兩個輸出都要同時讀，不然其中一個塞滿，dotnet 會卡住
        var error = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEnd() + error.GetAwaiter().GetResult();
        process.WaitForExit();
        return process.ExitCode == 0 ? null : text;
    }
}
