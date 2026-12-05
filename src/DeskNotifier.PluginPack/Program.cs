using System.ComponentModel;
using System.Diagnostics;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginPack;

const string Usage = "用法：dotnet run --project src/DeskNotifier.PluginPack -- <插件的 .csproj> --output <資料夾>";

// 內部用：載入插件的子程序。載入過的 DLL 在程序結束前都被鎖住，所以不能和刪暫存資料夾的是同一個程序
if (args is ["--pack-folder", var packFolder, "--output", var packOutput])
    return PackInThisProcess(packFolder, packOutput);

if (args is not [var project, "--output", var output])
{
    Console.Error.WriteLine(Usage);
    return 2;
}

if (!File.Exists(project) || !string.Equals(Path.GetExtension(project), ".csproj", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine($"找不到插件的專案檔：{project}");
    return 2;
}

// 資料夾名稱要等於主檔名稱，PluginLoader 才找得到
var work = Directory.CreateTempSubdirectory("desk-notifier-pack-");
var publishFolder = Path.Combine(work.FullName, Path.GetFileNameWithoutExtension(project));
var exitCode = 1;
try
{
    var publish = Publish(project, publishFolder);
    if (publish is not null)
    {
        Console.Error.WriteLine(publish);
        Console.Error.WriteLine("dotnet publish 失敗，沒有打包。");
    }
    else
    {
        exitCode = PackInChildProcess(publishFolder, output);
    }
}
catch (Win32Exception)
{
    Console.Error.WriteLine("啟動不了 dotnet，請確認有裝 .NET SDK。");
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"沒有打包，讀寫檔案失敗：{ex.Message}");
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

return exitCode;

static int PackInThisProcess(string publishFolder, string output)
{
    try
    {
        Console.WriteLine(PluginPacker.Pack(publishFolder, output, PluginManager.HostVersion));
        return 0;
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"沒有打包：{ex.Message}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"沒有打包，讀寫檔案失敗：{ex.Message}");
    }

    return 1;
}

// 把自己再啟動一次來打包，子程序印的東西和結束碼原樣交給呼叫的人
static int PackInChildProcess(string publishFolder, string output)
{
    // dotnet run 用 dotnet 啟動 dll，這時候 ProcessPath 是 dotnet，要把 dll 接在後面
    var host = Environment.ProcessPath ?? throw new InvalidOperationException("找不到目前執行的程式。");
    var start = new ProcessStartInfo(host);
    if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
    foreach (var argument in new[] { "--pack-folder", publishFolder, "--output", output })
        start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("啟動不了打包的子程序。");
    process.WaitForExit();
    return process.ExitCode;
}

// 成功回傳 null，失敗回傳 dotnet publish 印出的內容
static string? Publish(string project, string output)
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
