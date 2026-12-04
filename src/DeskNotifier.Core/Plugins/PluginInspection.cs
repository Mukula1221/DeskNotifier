using System.Reflection;
using System.Text.RegularExpressions;
using DeskKit.Core.Plugins;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 載入好、檢查過的插件。<see cref="Info"/> 和 <see cref="Fields"/> 是載入時讀的那一份，之後不再讀插件的。
/// 檢查通過的 <see cref="Info"/> 名稱和說明整理過。
/// </summary>
internal sealed record InspectedPlugin(INotifierPlugin Plugin, PluginInfo Info, IReadOnlyList<SettingField> Fields);

/// <summary>檢查 <see cref="PluginLoader{T}"/> 載入的插件能不能用，不能用的寫出給使用者看的原因。</summary>
internal static partial class PluginInspection
{
    private const string LogSource = "插件管理";
    private const int MaxNameLength = 100;
    private const int MaxProblemLength = 500;

    // 和通知上的插件名稱一樣長
    private const int MaxPluginNameLength = 50;
    private const int MaxDescriptionLength = 300;

    /// <summary>依載入的順序檢查，識別碼一樣的留第一個。</summary>
    public static (List<InspectedPlugin> Usable, List<BrokenPlugin> Broken) Inspect(
        IReadOnlyList<LoadedPlugin<INotifierPlugin>> loaded, Version host, FileLog log)
    {
        var usable = new List<InspectedPlugin>();
        var broken = new List<BrokenPlugin>();
        foreach (var (folderName, plugin, error) in loaded)
        {
            var folder = DisplayText.Clean(folderName, MaxNameLength) is { Length: > 0 } cleaned ? cleaned : "（沒有名稱）";
            if (plugin is null)
            {
                log.Write(LogSource, error!);
                broken.Add(new(folder, Problem(error!.Message + (UsesNewerContract(error) ? " 可能要更新主程式。" : ""))));
                continue;
            }

            InspectedPlugin inspected;
            try
            {
                inspected = new(plugin, plugin.Info, [.. plugin.Fields]);
            }
            catch (Exception ex)
            {
                // 插件的例外訊息是寫給找問題的人看的，只記到 log
                log.Write($"{LogSource} {folderName}", ex);
                broken.Add(new(folder, UsesNewerContract(ex)
                    ? "插件用到這一版主程式沒有的功能，可能要更新主程式。"
                    : "讀不出插件的介紹或欄位。插件發生錯誤，詳細內容在 log。"));
                continue;
            }

            if (FindProblem(inspected, host, usable) is { } problem) broken.Add(new(folder, Problem(problem)));
            else usable.Add(inspected with { Info = ForDisplay(inspected.Info) });
        }

        return (usable, broken);
    }

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}\z")]
    internal static partial Regex IdFormat();

    private static string? FindProblem(InspectedPlugin inspected, Version host, List<InspectedPlugin> usable)
    {
        var info = inspected.Info;
        if (info is null) return "插件沒有提供介紹，插件發生錯誤。";
        if (info.Id is null || !IdFormat().IsMatch(info.Id))
            return $"插件的識別碼格式不對：「{DisplayText.Clean(info.Id ?? "", 70)}」。只能有小寫英文、數字和 -，最長 64 個字。";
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
            if (field is null || string.IsNullOrEmpty(field.Key) || field.Label is null || field.Default is null || field.Choices is null)
                return "有欄位缺少內容";
            if (!keys.Add(field.Key)) return "有兩個欄位的 key 一樣";
            if (field.Choices.Any(c => c?.Value is null || c.Label is null)) return "有選項缺少內容";
            if (field.VisibleWhen is { Key: null } or { Value: null }) return "顯示條件缺少內容";
        }

        return null;
    }

    /// <summary>
    /// 插件用到這一版主程式沒有的型別或成員。插件在建構式、<see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/>
    /// 就用到新版約定的話，只能從這種例外看出來。
    /// </summary>
    public static bool UsesNewerContract(Exception? error) => error switch
    {
        null => false,
        ReflectionTypeLoadException types => types.LoaderExceptions.Any(UsesNewerContract),
        // 這兩種是原生 DLL 的問題，和主程式的版本無關
        DllNotFoundException or EntryPointNotFoundException => false,
        MissingMemberException or TypeLoadException => true,
        _ => UsesNewerContract(error.InnerException),
    };

    private static string Problem(string text) => DisplayText.Clean(text, MaxProblemLength);

    // Icon 和 AccentColor 是要解讀的值，整理會改掉內容，所以不動
    private static PluginInfo ForDisplay(PluginInfo info) => info with
    {
        Name = DisplayText.Clean(info.Name ?? "", MaxPluginNameLength) is { Length: > 0 } name ? name : info.Id,
        Description = DisplayText.Clean(info.Description ?? "", MaxDescriptionLength),
    };

    // 1.0 和 1.0.0.0 要算一樣
    private static Version Full(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
}
