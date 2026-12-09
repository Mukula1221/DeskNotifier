using System.IO.Pipes;
using DeskNotifier.PluginHost;

// 參數：--pipe <名稱> --folder <插件資料夾> --main <主檔名稱>
// 沙箱裡寫不了主程式的 log，所以什麼都不印，只用結束代碼告訴主程式發生什麼事
if (!TryRead(args, out var pipe, out var folder, out var main)) return HostExitCodes.BadArguments;

var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
try
{
    await client.ConnectAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
}
catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
{
    await client.DisposeAsync();
    return HostExitCodes.CannotConnect;
}

return await HostSession.RunAsync(client, folder, main, CancellationToken.None);

static bool TryRead(string[] args, out string pipe, out string folder, out string main)
{
    pipe = folder = main = "";
    if (args.Length != 6) return false;
    for (var i = 0; i < args.Length; i += 2)
    {
        switch (args[i])
        {
            case "--pipe": pipe = args[i + 1]; break;
            case "--folder": folder = args[i + 1]; break;
            case "--main": main = args[i + 1]; break;
            default: return false;
        }
    }
    return pipe.Length > 0 && folder.Length > 0 && main.Length > 0;
}
