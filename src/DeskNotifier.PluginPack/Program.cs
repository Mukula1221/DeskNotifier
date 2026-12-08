using System.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;
using DeskNotifier.PluginPack;

const string Usage = """
    用法：
      打包一個插件  dotnet run --project src/DeskNotifier.PluginPack -- <插件的 .csproj> --output <資料夾>
      產生金鑰      dotnet run --project src/DeskNotifier.PluginPack -- keygen --out <金鑰檔>
      發布          dotnet run --project src/DeskNotifier.PluginPack -- release --plugins <插件 repo> --key <金鑰檔> --output <資料夾> [--first] [--drop <識別碼>]... [--plugin-releases <https 網址>]
      確認上傳      dotnet run --project src/DeskNotifier.PluginPack -- check-published --expect <serial> [--plugin-releases <https 網址>]
    """;

// 金鑰密碼最短幾個字。金鑰檔外流時，只剩密碼擋著
const int MinPasswordLength = 12;

// 內部用：載入插件的子程序，看 ProjectPacker
if (args is [ProjectPacker.PackCommand, var packFolder, "--output", var packOutput]) return PackInThisProcess(packFolder, packOutput, describe: false);
if (args is [ProjectPacker.DescribeCommand, var describeFolder, "--output", var describeOutput])
    return PackInThisProcess(describeFolder, describeOutput, describe: true);

try
{
    switch (args)
    {
        case ["keygen", "--out", var keyPath]:
            return Keygen(keyPath);
        case ["release", .. var rest]:
            return await ReleaseAsync(rest);
        case ["check-published", .. var rest]:
            return await CheckPublishedAsync(rest);
        case [var project, "--output", var output]:
            return ProjectPacker.Pack(project, output);
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"沒有完成：{ex.Message}");
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"沒有完成，讀寫檔案失敗：{ex.Message}");
    return 1;
}

static int PackInThisProcess(string publishFolder, string output, bool describe)
{
    // 發布時父程序用 UTF-8 讀錯誤訊息，主控台預設的編碼在中文 Windows 是 Big5
    if (describe) Console.OutputEncoding = Encoding.UTF8;
    try
    {
        var (path, info) = PluginPacker.PackPlugin(publishFolder, output, PluginManager.HostVersion);
        Console.WriteLine(describe ? ProjectPacker.Describe(new PackedPlugin(path, info.Description, info.Icon, info.AccentColor)) : path);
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

static int Keygen(string path)
{
    var password = ReadPassword("設定金鑰的密碼：");
    if (password.Length < MinPasswordLength) throw new InvalidOperationException($"密碼至少要 {MinPasswordLength} 個字。");
    if (ReadPassword("再輸入一次：") != password) throw new InvalidOperationException("兩次輸入的密碼不一樣。");

    Commands().Keygen(path, password);
    return 0;
}

static async Task<int> ReleaseAsync(string[] rest)
{
    string? plugins = null, key = null, output = null;
    var first = false;
    var drop = new List<string>();
    var source = PluginReleases.Default;
    for (var i = 0; i < rest.Length; i++)
    {
        switch (rest[i])
        {
            case "--plugins" when i + 1 < rest.Length:
                plugins = rest[++i];
                break;
            case "--key" when i + 1 < rest.Length:
                key = rest[++i];
                break;
            case "--output" when i + 1 < rest.Length:
                output = rest[++i];
                break;
            case "--first":
                first = true;
                break;
            case "--drop" when i + 1 < rest.Length:
                drop.Add(rest[++i]);
                break;
            case "--plugin-releases" when i + 1 < rest.Length:
                source = Https(rest[++i]);
                break;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    if (plugins is null || key is null || output is null)
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    var password = ReadPassword("金鑰的密碼：");
    await Commands().ReleaseAsync(new ReleaseOptions(plugins, key, output, source, first, drop), password);
    return 0;
}

static async Task<int> CheckPublishedAsync(string[] rest)
{
    long? expect = null;
    var source = PluginReleases.Default;
    for (var i = 0; i < rest.Length; i++)
    {
        switch (rest[i])
        {
            case "--expect" when i + 1 < rest.Length && long.TryParse(rest[i + 1], out var serial) && serial > 0:
                expect = serial;
                i++;
                break;
            case "--plugin-releases" when i + 1 < rest.Length:
                source = Https(rest[++i]);
                break;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    if (expect is null)
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    await Commands().CheckPublishedAsync(source, expect.Value);
    return 0;
}

static ReleaseCommands Commands() => new(
    new Downloader(TimeProvider.System, $"DeskNotifier-PluginPack/{PluginManager.HostVersion.ToString(3)}"),
    Console.Out,
    SigningKeys.Trusted,
    ProjectPacker.PackForRelease,
    TimeProvider.System);

// 和主程式的 --plugin-releases 一樣只收 https，也不收網址裡的帳號密碼
static Uri Https(string text) =>
    Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
        ? uri
        : throw new InvalidOperationException("--plugin-releases 後面要接 https 的網址。");

// 不回顯、不收參數和環境變數，密碼才不會留在畫面上或指令的歷史紀錄裡
static string ReadPassword(string prompt)
{
    Console.Write(prompt);
    if (Console.IsInputRedirected) return Console.In.ReadLine() ?? "";

    var text = new StringBuilder();
    for (var key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
    {
        if (key.Key == ConsoleKey.Backspace)
        {
            if (text.Length > 0) text.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
        {
            text.Append(key.KeyChar);
        }
    }

    Console.WriteLine();
    return text.ToString();
}
