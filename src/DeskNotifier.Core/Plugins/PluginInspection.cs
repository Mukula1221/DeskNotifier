using DeskKit.Core.Plugins;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 載入好、檢查過的插件。<see cref="Info"/> 和 <see cref="Fields"/> 是載入時讀的那一份，之後不再讀插件的。
/// 檢查通過的 <see cref="Info"/> 名稱和說明整理過。<see cref="FolderName"/> 是插件資料夾的實際名稱，沒有整理過。
/// </summary>
internal sealed record InspectedPlugin(string FolderName, INotifierPlugin Plugin, PluginInfo Info, IReadOnlyList<SettingField> Fields);

/// <summary>檢查 <see cref="PluginLoader{T}"/> 載入的插件能不能用，不能用的寫出給使用者看的原因。</summary>
internal static class PluginInspection
{
    private const string LogSource = "插件管理";
    private const int MaxNameLength = 100;
    private const int MaxProblemLength = 500;

    /// <summary>插件資料夾的名稱整理完沒有字時顯示的。</summary>
    internal const string NoName = "（沒有名稱）";

    /// <summary>插件名稱整理後最長幾個字，和通知上的插件名稱一樣長。插件檔的說明檔裡的名稱也用這個長度。</summary>
    internal const int MaxPluginNameLength = 50;
    internal const int MaxDescriptionLength = 300;

    /// <summary>依載入的順序檢查，識別碼一樣的留第一個。</summary>
    /// <param name="loaded">載入的結果。</param>
    /// <param name="host">現在的主程式版本。</param>
    /// <param name="log">記錄載入失敗的原因。</param>
    /// <param name="manifestIds">
    /// 從插件檔裝的插件，資料夾名稱對應說明檔寫的識別碼。插件本身的識別碼要一樣才載入，
    /// 不然使用者按「安裝」時看到的是一個插件，載入的卻是另一個。沒有說明檔的資料夾不用放。
    /// </param>
    public static (List<InspectedPlugin> Usable, List<BrokenPlugin> Broken) Inspect(
        IReadOnlyList<LoadedPlugin<INotifierPlugin>> loaded, Version host, FileLog log, IReadOnlyDictionary<string, string>? manifestIds = null)
    {
        var usable = new List<InspectedPlugin>();
        var broken = new List<BrokenPlugin>();
        foreach (var plugin in loaded)
        {
            var (inspected, problem) = InspectOne(plugin, host, log, usable, manifestIds?.GetValueOrDefault(plugin.FolderName));
            if (inspected is not null) usable.Add(inspected);
            else broken.Add(new(ShownFolder(plugin.FolderName), problem!));
        }

        return (usable, broken);
    }

    /// <summary>檢查一個載入的結果。</summary>
    /// <param name="loaded">載入的結果。</param>
    /// <param name="host">現在的主程式版本。</param>
    /// <param name="log">記錄載入失敗的原因。</param>
    /// <param name="usable">已經檢查通過的插件，識別碼和它們重複的不能用。</param>
    /// <param name="manifestId">插件資料夾裡的說明檔寫的識別碼，插件本身的識別碼要一樣。沒有說明檔的話是 null。</param>
    /// <returns>能用的話是檢查過的插件，不然是給使用者看的原因，整理過。</returns>
    internal static (InspectedPlugin? Usable, string? Problem) InspectOne(
        LoadedPlugin<INotifierPlugin> loaded, Version host, FileLog log, IReadOnlyList<InspectedPlugin> usable, string? manifestId)
    {
        var (folderName, plugin, error) = loaded;
        if (plugin is null)
        {
            log.Write(LogSource, error!);
            return (null, LoadProblem(error!.Message, error));
        }

        InspectedPlugin inspected;
        try
        {
            inspected = new(folderName, plugin, plugin.Info, [.. plugin.Fields]);
        }
        catch (Exception ex)
        {
            // 插件的例外訊息是寫給找問題的人看的，只記到 log
            log.Write($"{LogSource} {folderName}", ex);
            return (null, UsesNewerContract(ex)
                ? "插件用到這一版主程式沒有的功能，可能要更新主程式。"
                : "讀不出插件的介紹或欄位。插件發生錯誤，詳細內容在 log。");
        }

        return FindProblem(inspected, host, usable, manifestId) is { } problem
            ? (null, Problem(problem))
            : (inspected with { Info = ForDisplay(inspected.Info) }, null);
    }

    /// <summary>載入失敗時給使用者看的原因，整理過。<paramref name="error"/> 看得出插件用到新版約定的話，後面接上「可能要更新主程式。」。</summary>
    /// <param name="text">要顯示的原因。</param>
    /// <param name="error">載入失敗的例外。</param>
    internal static string LoadProblem(string text, Exception error) => Problem(text + (UsesNewerContract(error) ? " 可能要更新主程式。" : ""));

    /// <summary>插件資料夾的名稱，整理過，可以直接顯示。</summary>
    internal static string ShownFolder(string? folderName) => CleanText.Or(folderName, MaxNameLength, NoName);

    /// <summary>插件的名稱，整理過，可以直接顯示。整理完沒有字的話是識別碼。</summary>
    internal static string ShownName(string? name, string id) => CleanText.Or(name, MaxPluginNameLength, id);

    private static string? FindProblem(InspectedPlugin inspected, Version host, IReadOnlyList<InspectedPlugin> usable, string? manifestId)
    {
        var info = inspected.Info;
        if (info is null) return "插件沒有提供介紹，插件發生錯誤。";
        if (!IdFormat.IsValid(info.Id))
            return $"插件的識別碼格式不對：「{DisplayText.Clean(info.Id ?? "", 70)}」。只能有小寫英文、數字和 -，最長 64 個字。";
        if (manifestId is not null && info.Id != manifestId) return "插件檔寫的識別碼和插件本身不同";
        if (info.MinimumHostVersion is { } minimum && Full(minimum) > Full(host))
            return $"需要更新主程式。這個插件要 {minimum} 以上的版本，現在是 {host}。";
        if (FindFieldProblem(inspected.Fields) is { } fieldProblem) return $"插件的欄位有問題：{fieldProblem}。插件發生錯誤。";
        if (usable.Any(u => u.Info.Id == info.Id)) return $"識別碼「{info.Id}」和另一個插件重複，這一個沒有載入。";
        return null;
    }

    // 主程式拿這些欄位算密碼的名稱和檢查表單，有 null 或重複的 key 會在那裡丟例外
    private static string? FindFieldProblem(IReadOnlyList<SettingField> fields)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field is null || string.IsNullOrEmpty(field.Key) || field.Label is null || field.Default is null || field.Choices is null || field.Steps is null)
                return "有欄位缺少內容";
            if (!keys.Add(field.Key)) return "有兩個欄位的 key 一樣";
            if (field.Choices.Any(c => c?.Value is null || c.Label is null)) return "有選項缺少內容";
            if (field.VisibleWhen is { Key: null } or { Value: null }) return "顯示條件缺少內容";
            if (field.SignIn is { } signIn && !IsUsable(signIn)) return "用瀏覽器登入的欄位設定不對";
        }

        return null;
    }

    // 登入的網頁會在使用者的瀏覽器打開，登入資料會送到換通行碼的網址，所以都要是 https
    private static bool IsUsable(FieldSignIn signIn) =>
        IsHttps(signIn.AuthorizeAddress) && IsHttps(signIn.TokenAddress) && signIn.Scopes?.All(s => s is not null) == true && !string.IsNullOrEmpty(signIn.ClientIdKey);

    private static bool IsHttps(Uri? address) => address is { IsAbsoluteUri: true } && address.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// 插件用到這一版主程式沒有的型別或成員。插件在建構式、<see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/>
    /// 就用到新版約定的話，只能從這種例外看出來。
    /// </summary>
    public static bool UsesNewerContract(Exception? error) => error switch
    {
        null => false,
        // 插件在插件執行程式裡丟的例外，只帶著判斷好的結果過來
        Remote.RemotePluginException remote => remote.UsesNewerContract,
        _ => Protocol.UsesNewerContract(error) || UsesNewerContract(error.InnerException),
    };

    private static string Problem(string text) => DisplayText.Clean(text, MaxProblemLength);

    // Icon 和 AccentColor 是要解讀的值，整理會改掉內容，所以不動
    private static PluginInfo ForDisplay(PluginInfo info) => info with
    {
        Name = ShownName(info.Name, info.Id),
        Description = DisplayText.Clean(info.Description ?? "", MaxDescriptionLength),
    };

    /// <summary>補滿四段的版本，比較的時候 1.0 和 1.0.0.0 才會算一樣。</summary>
    internal static Version Full(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
}
