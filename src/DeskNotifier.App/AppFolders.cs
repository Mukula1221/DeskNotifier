using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Storage;
using DeskNotifier.Core;

namespace DeskNotifier.App;

/// <summary>程式的資料夾：設定、通知、log 放在 <see cref="Data"/>，插件放在 <see cref="Plugins"/>。</summary>
/// <param name="Data">放設定、通知、checkpoint 和 log 的資料夾，完整路徑。</param>
/// <param name="Plugins">放插件的資料夾，完整路徑。</param>
public sealed record AppFolders(string Data, string Plugins)
{
    private const string AppName = "DeskNotifier";
    private const string DataArgument = "--data-folder";
    private const string PluginsArgument = "--plugin-folder";
    private const string ReleasesArgument = "--plugin-releases";
    private const string HostReleasesArgument = "--host-releases";

    private static readonly string DefaultData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    /// <summary>
    /// 從啟動參數決定資料夾。<c>--data-folder</c> 和 <c>--plugin-folder</c> 後面接資料夾，可以換位置。
    /// 預設是 LocalApplicationData/DeskNotifier 和它底下的 plugins，換了資料夾沒有指定插件的話，用新資料夾底下的 plugins。
    /// 兩個 Data 資料夾不能共用同一個插件資料夾：已安裝的插件紀錄放在 Data，啟動時會刪掉從插件檔裝、但自己紀錄裡沒有的插件資料夾。
    /// <c>--plugin-releases</c> 和 <c>--host-releases</c> 後面接 https 的網址，換掉抓插件和主程式更新的 Releases，給維護者驗收用。
    /// 其他參數不理會，例如 <c>--background</c> 和 Windows 點通知時加的 <c>-Embedding</c>。
    /// </summary>
    /// <param name="args">啟動參數。</param>
    /// <returns>要用的資料夾。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> 是 null。</exception>
    /// <exception cref="ArgumentException">資料夾的參數後面沒有接資料夾，或路徑不正確，或 Releases 的參數後面不是 https 的網址。訊息可以直接給使用者看，沒有參數名稱。</exception>
    public static AppFolders FromArguments(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? data = null;
        string? plugins = null;
        Uri? releases = null;
        Uri? hostReleases = null;
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            if (argument is ReleasesArgument or HostReleasesArgument)
            {
                var address = i + 1 < args.Length ? HttpsAddress(args[++i]) : null;
                if (address is null) throw new ArgumentException($"啟動參數 {argument} 後面要接 https 的網址。");
                if (argument == ReleasesArgument) releases = address;
                else hostReleases = address;
                continue;
            }

            if (argument is not (DataArgument or PluginsArgument)) continue;
            if (i + 1 >= args.Length || args[i + 1].Length == 0)
                throw new ArgumentException($"啟動參數 {argument} 後面要接資料夾。");

            i++;
            if (argument == DataArgument) data = FullPath(argument, args[i]);
            else plugins = FullPath(argument, args[i]);
        }

        data ??= DefaultData;
        return new AppFolders(data, plugins ?? Path.Combine(data, DataFiles.Plugins))
        {
            PluginReleases = releases ?? Core.Updates.PluginReleases.Default,
            HostReleases = hostReleases ?? Core.Updates.DeskNotifierReleases.Host,
        };
    }

    /// <summary>抓插件更新的 Releases，預設是 <see cref="Core.Updates.PluginReleases.Default"/>。</summary>
    public Uri PluginReleases { get; init; } = Core.Updates.PluginReleases.Default;

    /// <summary>抓主程式更新的 Releases，預設是 <see cref="Core.Updates.DeskNotifierReleases.Host"/>。</summary>
    public Uri HostReleases { get; init; } = Core.Updates.DeskNotifierReleases.Host;

    /// <summary>用預設的資料資料夾，沒有帶 <c>--data-folder</c>，或帶的就是預設的那一個。</summary>
    public bool IsDefaultData => IsDefault(Data);

    /// <summary>
    /// 只開一個、存密碼、開機啟動和系統通知用的名稱。預設的資料夾是 <c>DeskNotifier</c>，
    /// 換了資料夾就加上路徑的 SHA-256 前 8 個字，所以試用的那一份不會動到平常用的密碼和設定，兩份也可以同時執行。
    /// </summary>
    public string InstanceName => IsDefault(Data) ? AppName : $"{AppName}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Comparable(Data))))[..8]}";

    /// <summary>
    /// 開機啟動要帶的參數，一項一個，沒有引號：<c>--background</c>，換過的資料夾和 Releases 也要帶上，不然開機啟動的會是平常那一份。
    /// </summary>
    public IReadOnlyList<string> StartupArgumentList
    {
        get
        {
            List<string> arguments = ["--background"];
            if (!IsDefault(Data)) arguments.AddRange([DataArgument, Data]);
            if (Comparable(Plugins) != Comparable(Path.Combine(Data, DataFiles.Plugins))) arguments.AddRange([PluginsArgument, Plugins]);
            if (PluginReleases != Core.Updates.PluginReleases.Default) arguments.AddRange([ReleasesArgument, PluginReleases.AbsoluteUri]);
            if (HostReleases != Core.Updates.DeskNotifierReleases.Host) arguments.AddRange([HostReleasesArgument, HostReleases.AbsoluteUri]);
            return arguments;
        }
    }

    /// <summary><see cref="StartupArgumentList"/> 接成一行，資料夾和網址加上引號。Windows 的開機啟動用。</summary>
    public string StartupArguments => string.Join(' ', StartupArgumentList.Select(a => a.StartsWith("--", StringComparison.Ordinal) ? a : Quote(a)));

    /// <summary>打開這份資料的 log。一個資料夾同時只能有一個 <see cref="FileLog"/> 在寫，不然其中一筆會寫不進去。</summary>
    internal FileLog OpenLog(TimeProvider time) => new(Path.Combine(Data, DataFiles.Logs), time);

    private static string FullPath(string argument, string folder)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"啟動參數 {argument} 的資料夾不正確：{folder}", ex);
        }
    }

    // 帶帳密的網址會被寫進開機啟動的參數和 log，所以不收
    private static Uri? HttpsAddress(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0 ? address : null;

    private static bool IsDefault(string data) => Comparable(data) == Comparable(DefaultData);

    /// <summary>比較兩個路徑是不是同一個地方用的寫法。Windows 和 macOS 的路徑平常不分大小寫，同一個資料夾換個寫法也要算同一個。</summary>
    internal static string Comparable(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToUpperInvariant() : full;
    }

    // 引號前面的反斜線會被當成跳脫字元，所以結尾的反斜線要多一個，例如 D:\ 寫成 "D:\\"
    private static string Quote(string folder) => $"\"{folder}{(folder.EndsWith('\\') ? "\\" : "")}\"";
}
