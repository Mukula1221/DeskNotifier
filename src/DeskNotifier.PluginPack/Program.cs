using System.Diagnostics;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginPack;

const string Usage = "用法：dotnet run --project src/DeskNotifier.PluginPack -- <插件的 .csproj> --output <資料夾>";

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
        Console.WriteLine(PluginPacker.Pack(publishFolder, output, PluginManager.HostVersion));
        exitCode = 0;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or PluginPackageException)
{
    Console.Error.WriteLine($"沒有打包：{ex.Message}");
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"沒有打包，讀寫檔案失敗：{ex.Message}");
}
finally
{
    // 載入過的 DLL 在程式結束前都被鎖住，刪不掉。留在暫存資料夾，Windows 的清理會處理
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
