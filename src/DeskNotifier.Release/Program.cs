using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;
using DeskNotifier.Release;

const string Usage = """
    用法：
      打包一個插件    dotnet run --project src/DeskNotifier.Release -- <插件的 .csproj> --output <資料夾>
      產生金鑰        dotnet run --project src/DeskNotifier.Release -- keygen --out <金鑰檔>
      發布插件        dotnet run --project src/DeskNotifier.Release -- release --plugins <插件 repo> --key <金鑰檔> --output <資料夾> [--first] [--drop <識別碼>]... [--publish …] [--plugin-releases <https 網址>]
      確認插件上傳    dotnet run --project src/DeskNotifier.Release -- check-published --expect <serial> [--plugin-releases <https 網址>]
      檢查版本紀錄    dotnet run --project src/DeskNotifier.Release -- check [--tag v0.5.1]
      發布主程式      dotnet run --project src/DeskNotifier.Release -- host-release --key <金鑰檔> --forbidden <檔案> --output <資料夾> [--first] [--macos] [--publish …] [--host-releases <https 網址>]
      確認主程式上傳  dotnet run --project src/DeskNotifier.Release -- check-published --host --expect v0.5.1 [--macos] [--host-releases <https 網址>]
      檢查 .NET 版本  dotnet run --project src/DeskNotifier.Release -- check-runtime [--host-releases <https 網址>]
      查套件的漏洞    dotnet run --project src/DeskNotifier.Release -- check-advisories <編譯過的資料夾>
      最新的 .NET     dotnet run --project src/DeskNotifier.Release -- latest-runtime
    主程式的指令在 desk-notifier 的資料夾執行。平常使用 release.bat 或 release.ps1。
    --publish 打包後接著用 gh 上傳。沒有加的話只印出需要執行的指令。後面可以加：
      --go-live     檢查通過後設為正式版，沒有加的話保留草稿
      --retry       失敗的步驟自動重試一次
      --resume      接著上次停下來的步驟
      --again       重試剛才失敗的步驟
      --restart     刪除上次留下的草稿、標籤和檔案，重新開始
      --from-script 失敗時不列出摘要，由 release.ps1 詢問是否重試
    --macos 取得 GitHub 打包好的 macOS 版，檢查、簽章後和 Windows 版一起發布。
    """;

// 金鑰密碼最短幾個字。金鑰檔外流時，只剩密碼擋著
const int MinPasswordLength = 12;

// 結束代碼，release.ps1 靠這幾個數字決定接著做什麼
const int Failed = 1;
const int WrongPassword = 3;
const int Stopped = 10;

string[] publishFlags = ["--publish", "--go-live", "--retry", "--resume", "--again", "--restart", "--from-script"];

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
        case ["release-summary", var folder]:
            if (ReleaseProgress.Read(folder) is { } progress) StepRunner.Summarize(progress, Console.Out);
            return 0;
        case ["check-key"]:
            // release.ps1 一打開就問一次，確認編譯好的工具認得 check-key
            return 0;
        case ["check-key", var keyPath]:
            return CheckKey(keyPath);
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
            return PrintUsage();
    }
}
catch (InvalidOperationException ex)
{
    if (ex is ReleaseProblem { Details: { } details }) Console.Error.WriteLine(details);
    Console.Error.WriteLine(ex.Message);
    return Failed;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"讀寫檔案失敗：{ex.Message}");
    return Failed;
}

static int PrintUsage()
{
    Console.Error.WriteLine(Usage);
    return 2;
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
        Console.Error.WriteLine(ex.Message);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"讀寫檔案失敗：{ex.Message}");
    }

    return 1;
}

static int Keygen(string path)
{
    var password = ConsoleMaintainer.ReadPassword("金鑰密碼：");
    if (password.Length < MinPasswordLength) throw new InvalidOperationException($"密碼至少需要 {MinPasswordLength} 個字");
    if (ConsoleMaintainer.ReadPassword("再次輸入：") != password) throw new InvalidOperationException("兩次輸入的密碼不同");
    Commands().Keygen(path, password);
    return 0;
}

// 密碼由 release.ps1 從標準輸入交過來，不放在參數裡，別的程式才看不到
int CheckKey(string path)
{
    try
    {
        ReleaseKey.LoadTrusted(path, ConsoleMaintainer.ReadPassword(""), SigningKeys.Trusted).Dispose();
        return 0;
    }
    catch (InvalidOperationException ex) when (ex.InnerException is CryptographicException or ArgumentException)
    {
        return WrongPassword;
    }
}

async Task<int> ReleaseAsync(string[] rest)
{
    var options = CommandOptions.Parse(rest, ["--plugins", "--key", "--output", "--drop", "--plugin-releases"], ["--first", .. publishFlags]);
    if (options?.Value("--plugins") is not { } plugins || options.Value("--key") is not { } key || options.Value("--output") is not { } output) return PrintUsage();

    var source = Source(options, "--plugin-releases", PluginReleases.Default);
    return await RunAsync("plugins", output, options, (log, board, path) => new ReleaseCommands(
        NewDownloader(), log, board, SigningKeys.Trusted, ProjectPacker.PackForRelease, TimeProvider.System, Publisher(log), ThisComputer()).ReleaseAsync(
        new ReleaseOptions(plugins, key, output, source, options.Has("--first"), options.Values("--drop"), options.Has("--publish"))
        {
            GoLive = options.Has("--go-live"), AutoRetry = options.Has("--retry"), Start = Start(options), Log = path,
        },
        new ConsoleMaintainer()));
}

// 指令印出來的內容都寫進紀錄檔，畫面上只有一步一行。失敗時已經寫在畫面上了，這裡不再印一次
async Task<int> RunAsync(string name, string output, CommandOptions options, Func<TextWriter, StepBoard, string, Task> release)
{
    var publishes = options.Has("--publish");
    var folder = publishes ? Path.Combine(Path.GetFullPath(output), "logs") : Path.GetTempPath();
    Directory.CreateDirectory(folder);
    var path = Path.Combine(folder, $"{(publishes ? "" : "desk-notifier-")}{name}-{DateTime.Now:MMdd-HHmm}.log");
    using var log = new StreamWriter(path, append: true) { AutoFlush = true };
    log.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    var board = new StepBoard(Console.Out, TimeProvider.System, isLive: !Console.IsOutputRedirected);
    try
    {
        await release(log, board, path);
        return 0;
    }
    catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
    {
        log.WriteLine(ex);
        if (!board.HasFailure)
        {
            // 還沒開始第一步，例如密碼不對
            Console.Error.WriteLine(ex.Message);
            return Failed;
        }

        if (!options.Has("--from-script"))
        {
            if (publishes && ReleaseProgress.Read(output) is { } progress) StepRunner.Summarize(progress, Console.Out);
            else Console.WriteLine($"紀錄檔：{path}");
        }

        return Stopped;
    }
}

static ReleaseStart Start(CommandOptions options) =>
    options.Has("--again") ? ReleaseStart.Again
    : options.Has("--resume") ? ReleaseStart.Resume
    : options.Has("--restart") ? ReleaseStart.Restart
    : ReleaseStart.New;

static async Task<int> CheckPublishedAsync(string[] rest)
{
    var options = CommandOptions.Parse(rest, ["--expect", "--plugin-releases"], []);
    if (options is null || !long.TryParse(options.Value("--expect"), out var serial) || serial <= 0) return PrintUsage();

    await Commands().CheckPublishedAsync(Source(options, "--plugin-releases", PluginReleases.Default), serial);
    return 0;
}

static ReleaseCommands Commands() => new(
    NewDownloader(),
    Console.Out,
    new StepBoard(Console.Out, TimeProvider.System, isLive: false),
    SigningKeys.Trusted,
    ProjectPacker.PackForRelease,
    TimeProvider.System,
    Publisher(Console.Out),
    ThisComputer());

async Task<int> HostReleaseAsync(string[] rest)
{
    var options = CommandOptions.Parse(rest, ["--key", "--forbidden", "--output", "--host-releases"], ["--first", "--macos", "--with-plugins", .. publishFlags]);
    if (options?.Value("--key") is not { } key || options.Value("--forbidden") is not { } forbidden || options.Value("--output") is not { } output) return PrintUsage();

    var source = Source(options, "--host-releases", DeskNotifierReleases.Host);
    return await RunAsync("host", output, options, (log, board, path) => new HostReleaseCommands(
        NewDownloader(), log, board, SigningKeys.Trusted, new LoggedShell(new ReleaseShell(), log), Publisher(log), ThisComputer(), TimeProvider.System).HostReleaseAsync(
        new HostReleaseOptions(Directory.GetCurrentDirectory(), key, forbidden, output, source, options.Has("--first"), options.Has("--publish"), options.Has("--macos"))
        {
            GoLive = options.Has("--go-live"), AutoRetry = options.Has("--retry"), WithPlugins = options.Has("--with-plugins"), Start = Start(options), Log = path,
        },
        new ConsoleMaintainer()));
}

static async Task<int> CheckPublishedHostAsync(string[] rest)
{
    var options = CommandOptions.Parse(rest, ["--expect", "--host-releases"], ["--host", "--macos"]);
    if (options?.Value("--expect") is not { } tag || !tag.StartsWith('v')) return PrintUsage();

    await HostCommands().CheckPublishedAsync(Source(options, "--host-releases", DeskNotifierReleases.Host), tag, options.Has("--macos"));
    return 0;
}

static Downloader NewDownloader() => new(TimeProvider.System, $"DeskNotifier-Release/{PluginManager.HostVersion.ToString(3)}");

static HostReleaseCommands HostCommands() => new(
    NewDownloader(),
    Console.Out,
    new StepBoard(Console.Out, TimeProvider.System, isLive: false),
    SigningKeys.Trusted,
    new ReleaseShell(),
    Publisher(Console.Out),
    ThisComputer(),
    TimeProvider.System);

// 帳號名稱、電腦名稱和家目錄不能出現在公開的程式裡（主程式設計第 18.3 節第 7 步）
static string[] ThisComputer() => [Environment.UserName, Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

static GitHubPublisher Publisher(TextWriter log) => new(new LoggedShell(new ReleaseShell(), log), log, delay => Task.Delay(delay));

// 驗收時換成測試用的 repo
static Uri Source(CommandOptions options, string name, Uri usual) => options.Value(name) is { } address ? Https(address, name) : usual;

// 和主程式的 --plugin-releases、--host-releases 一樣只收 https，也不收網址裡的帳號密碼
static Uri Https(string text, string option) =>
    Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
        ? uri
        : throw new InvalidOperationException($"{option} 後面需要 https 的網址");
