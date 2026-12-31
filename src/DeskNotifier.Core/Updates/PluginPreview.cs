using System.Text.Json;
using DeskKit.Core.Text;

namespace DeskNotifier.Core.Updates;

/// <summary>通知的範例，讓使用者在安裝之前看得到插件的通知長什麼樣子。</summary>
/// <param name="Title">通知的標題，不是空的。</param>
/// <param name="Body">通知的內文，一行。可以是空字串。</param>
public sealed record PluginSample(string Title, string Body);

/// <summary>插件索引裡給「可安裝插件」小視窗看的介紹。只當純文字顯示。</summary>
/// <param name="Samples">通知的範例，最多 <see cref="MaxSamples"/> 則。</param>
/// <param name="Setup">安裝之前要準備的東西，最多 <see cref="MaxSetup"/> 項。</param>
public sealed record PluginPreview(IReadOnlyList<PluginSample> Samples, IReadOnlyList<string> Setup)
{
    /// <summary>通知的範例最多幾則。</summary>
    public const int MaxSamples = 3;

    /// <summary>要準備的東西最多幾項。</summary>
    public const int MaxSetup = 4;

    /// <summary>範例的標題最多幾個字。</summary>
    public const int MaxTitleLength = 100;

    /// <summary>範例的內文最多幾個字。</summary>
    public const int MaxBodyLength = 200;

    /// <summary>要準備的東西，一項最多幾個字。</summary>
    public const int MaxSetupLength = 100;

    /// <summary>沒有介紹。</summary>
    public static PluginPreview Empty { get; } = new([], []);

    /// <summary>
    /// 讀插件索引裡一個插件的 <c>samples</c> 和 <c>setup</c>。太長的截斷，太多的只留前面的。
    /// 看不懂的略過，不丟例外：介紹寫壞了，插件照樣要能安裝和更新。
    /// </summary>
    internal static PluginPreview Read(JsonElement plugin)
    {
        PluginSample[] samples = [.. Items(plugin, "samples").Select(Sample).OfType<PluginSample>().Take(MaxSamples)];
        string[] setup = [.. Items(plugin, "setup").Select(item => Text(item, MaxSetupLength)).Where(text => text.Length > 0).Take(MaxSetup)];

        // record 比的是清單的物件，都沒有的話用同一份，兩個沒有介紹的插件才比得出相等
        return samples.Length == 0 && setup.Length == 0 ? Empty : new(samples, setup);
    }

    private static PluginSample? Sample(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("title", out var title)) return null;
        var text = Text(title, MaxTitleLength);
        return text.Length == 0 ? null : new(text, item.TryGetProperty("body", out var body) ? Text(body, MaxBodyLength) : "");
    }

    private static IEnumerable<JsonElement> Items(JsonElement plugin, string name) =>
        plugin.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string Text(JsonElement element, int maxLength)
    {
        if (element.ValueKind != JsonValueKind.String) return "";
        try
        {
            return DisplayText.Clean(element.GetString()!, maxLength);
        }
        // 只剩一半的 surrogate 變不成 string，和 SignedIndex.OptionalText 一樣當成看不懂
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return "";
        }
    }
}
