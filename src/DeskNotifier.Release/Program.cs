using System.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;
using DeskNotifier.Release;

const string Usage = """
    用法：
      打包一個插件    dotnet run --project src/DeskNotifier.Release -- <插件的 .csproj> --output <資料夾>
      產生金鑰        dotnet run --project src/DeskNotifier.Release -- keygen --out <金鑰檔>
      發布插件        dotnet run --project src/DeskNotifier.Release -- release --plugins <插件 repo> --key <金鑰檔> --output <資料夾> [--first] [--drop <識別碼>]... [--publish] [--plugin-releases <https 網址>]
      確認插件上傳    dotnet run --project src/DeskNotifier.Release -- check-published --expect <serial> [--plugin-releases <https 網址>]
      檢查版本紀錄    dotnet run --project src/DeskNotifier.Release -- check [--tag v0.5.1]
      發布主程式      dotnet run --project src/DeskNotifier.Release -- host-release --key <金鑰檔> --forbidden <檔案> --output <資料夾> [--first] [--publish] [--macos] [--host-releases <https 網址>]
      確認主程式上傳  dotnet run --project src/DeskNotifier.Release -- check-published --host --expect v0.5.1 [--macos] [--host-releases <https 網址>]
      檢查 .NET 版本  dotnet run --project src/DeskNotifier.Release -- check-runtime [--host-releases <https 網址>]
      查套件的漏洞    dotnet run --project src/DeskNotifier.Release -- check-advisories <編譯過的資料夾>
      最新的 .NET     dotnet run --project src/DeskNotifier.Release -- latest-runtime
    主程式的指令要在 desk-notifier 的資料夾執行。
    加 --publish 會接著用 gh 上傳，改成正式版之前會問你。沒加的話只印出要自己跑的指令。
    加 --macos 會把 GitHub 打包好的 macOS 版抓回來，檢查、簽章，和 Windows 版一起發布。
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
        case ["check"]:
            HostCommands().Check(Directory.GetCurrentDirectory(), tag: null);
            return 0;
        case ["check", "--tag", var tag]:
            HostCommands().Check(Directory.GetCurrentDirectory(), tag);
            return 0;
        case ["host-release", .. var rest]:
            return await HostReleaseAsync(rest);
        case ["check-runtime"]:
            await HostCommands().CheckRuntimeAsync(DeskNotifierReleases.Host);
            return 0;
        case ["check-runtime", "--host-releases", var address]:
            await HostCommands().CheckRuntimeAsync(Https(address, "--host-releases"));
            return 0;
        case ["check-advisories", var folder]:
            new PackageAdvisories(new ReleaseShell(), Console.Out).Check(folder);
            return 0;
        case ["latest-runtime"]:
            Console.WriteLine((await DotNetReleases.GetAsync(NewDownloader())).Latest);
            return 0;
        case ["check-published", .. var rest] when rest.Contains("--host"):
            return await CheckPublishedHostAsync(rest);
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
    var publish = false;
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
            case "--publish":
                publish = true;
                break;
            case "--plugin-releases" when i + 1 < rest.Length:
                source = Https(rest[++i], "--plugin-releases");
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
    await Commands().ReleaseAsync(new ReleaseOptions(plugins, key, output, source, first, drop, publish), password);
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
                source = Https(rest[++i], "--plugin-releases");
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
    NewDownloader(),
    Console.Out,
    SigningKeys.Trusted,
    ProjectPacker.PackForRelease,
    TimeProvider.System,
    Publisher(),
    ThisComputer());

static async Task<int> HostReleaseAsync(string[] rest)
{
    string? key = null, forbidden = null, output = null;
    var first = false;
    var publish = false;
    var mac = false;
    var source = DeskNotifierReleases.Host;
    for (var i = 0; i < rest.Length; i++)
    {
        switch (rest[i])
        {
            case "--key" when i + 1 < rest.Length:
                key = rest[++i];
                break;
            case "--forbidden" when i + 1 < rest.Length:
                forbidden = rest[++i];
                break;
            case "--output" when i + 1 < rest.Length:
                output = rest[++i];
                break;
            case "--first":
                first = true;
                break;
            case "--publish":
                publish = true;
                break;
            case "--macos":
                mac = true;
                break;
            case "--host-releases" when i + 1 < rest.Length:
                source = Https(rest[++i], "--host-releases");
                break;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    if (key is null || forbidden is null || output is null)
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    var password = ReadPassword("金鑰的密碼：");
    await HostCommands().HostReleaseAsync(new HostReleaseOptions(Directory.GetCurrentDirectory(), key, forbidden, output, source, first, publish, mac), password);
    return 0;
}

static async Task<int> CheckPublishedHostAsync(string[] rest)
{
    string? expect = null;
    var mac = false;
    var source = DeskNotifierReleases.Host;
    for (var i = 0; i < rest.Length; i++)
    {
        switch (rest[i])
        {
            case "--host":
                break;
            case "--macos":
                mac = true;
                break;
            case "--expect" when i + 1 < rest.Length && rest[i + 1].StartsWith('v'):
                expect = rest[++i];
                break;
            case "--host-releases" when i + 1 < rest.Length:
                source = Https(rest[++i], "--host-releases");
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

    await HostCommands().CheckPublishedAsync(source, expect, mac);
    return 0;
}

static Downloader NewDownloader() => new(TimeProvider.System, $"DeskNotifier-Release/{PluginManager.HostVersion.ToString(3)}");

static HostReleaseCommands HostCommands() => new(
    NewDownloader(),
    Console.Out,
    SigningKeys.Trusted,
    new ReleaseShell(),
    Publisher(),
    ThisComputer(),
    TimeProvider.System);

// 帳號名稱、電腦名稱和家目錄不能出現在公開的程式裡（主程式設計第 18.3 節第 7 步）
static string[] ThisComputer() => [Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

static GitHubPublisher Publisher() => new(new ReleaseShell(), Console.Out, Confirm, delay => Task.Delay(delay));

// 預設是不要，打 y 才算
static bool Confirm(string question)
{
    Console.Write($"{question}(y/N) ");
    return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
}

// 和主程式的 --plugin-releases、--host-releases 一樣只收 https，也不收網址裡的帳號密碼
static Uri Https(string text, string option) =>
    Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
        ? uri
        : throw new InvalidOperationException($"{option} 後面要接 https 的網址。");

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
