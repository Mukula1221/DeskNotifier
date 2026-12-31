using System.Text.Json;
using System.Text.Json.Serialization;
using DeskKit.Core.Text;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary>
/// 讀插件 repo 裡每個插件的 <c>preview.json</c>：通知的範例和要準備的東西，發布時放進插件索引。
/// 主程式讀插件索引時會截斷太長的、略過看不懂的，所以發布之前先擋下來，使用者看到的才會和檔案一樣。
/// </summary>
internal static class PreviewFile
{
    /// <summary>檔案名稱，和插件的 <c>.csproj</c>、<c>CHANGELOG.md</c> 放在一起。</summary>
    public const string FileName = "preview.json";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <param name="projectFolder">插件的資料夾，例如 <c>src/Mattermost</c>。</param>
    /// <exception cref="InvalidOperationException">沒有這個檔、看不懂或超過上限。訊息可以直接給維護者看。</exception>
    public static PluginPreview Read(string projectFolder)
    {
        var path = Path.Combine(projectFolder, FileName);
        if (!File.Exists(path)) throw new InvalidOperationException($"沒有 {path}，寫上通知的範例和要準備的東西再發布。");

        PluginPreview? preview;
        try
        {
            preview = JsonSerializer.Deserialize<PluginPreview>(File.ReadAllBytes(path), Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{path} 看不懂：{ex.Message}", ex);
        }

        if (FindProblem(preview) is { } problem) throw new InvalidOperationException($"{path} {problem}");
        return preview!;
    }

    private static string? FindProblem(PluginPreview? preview)
    {
        if (preview is null || preview.Samples.Any(s => s is null) || preview.Setup.Any(s => s is null)) return "裡面有 null。";
        if (preview.Samples.Count is 0 or > PluginPreview.MaxSamples) return $"的 samples 要有 1 到 {PluginPreview.MaxSamples} 則。";
        if (preview.Setup.Count > PluginPreview.MaxSetup) return $"的 setup 最多 {PluginPreview.MaxSetup} 項。";

        return preview.Samples.Select(s => FindProblem("title", s.Title, PluginPreview.MaxTitleLength) ?? FindProblem("body", s.Body, PluginPreview.MaxBodyLength, canBeEmpty: true))
            .Concat(preview.Setup.Select(s => FindProblem("setup", s, PluginPreview.MaxSetupLength)))
            .FirstOrDefault(problem => problem is not null);
    }

    private static string? FindProblem(string name, string text, int maxLength, bool canBeEmpty = false)
    {
        if (text.Length > maxLength) return $"的 {name} 最多 {maxLength} 個字，「{text[..20]}…」太長了。";
        var shown = DisplayText.Clean(text, maxLength);
        if (shown.Length == 0 && !canBeEmpty) return $"的 {name} 有一個是空的。";
        return shown == text ? null : $"的 {name}「{shown}」有換行、多的空白或看不見的字，拿掉再發布。";
    }
}
