using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginProtocol;

/// <summary>訊息和 JSON 之間的轉換，以及兩邊共用的上限。</summary>
public static class Protocol
{
    /// <summary>一則訊息最多幾個 byte。</summary>
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    /// <summary>通知的標題、內文和完整內文，送出前各截到這麼多字。主程式自己的上限更小，使用者看到的結果不變。</summary>
    public const int MaxTextLength = 100_000;

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AllowNullsFromPlugin } },
    };

    /// <summary>把主程式的訊息轉成 JSON。</summary>
    public static byte[] Write(MainMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>把插件執行程式的訊息轉成 JSON。</summary>
    public static byte[] Write(HostMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>讀主程式送來的訊息。</summary>
    /// <exception cref="JsonException">不是看得懂的訊息：種類不認得、少了欄位、不該是 null 的是 null。</exception>
    public static MainMessage ReadMain(ReadOnlySpan<byte> json) => Read<MainMessage>(json);

    /// <summary>讀插件執行程式送來的訊息。</summary>
    /// <exception cref="JsonException">不是看得懂的訊息：種類不認得、少了欄位、不該是 null 的是 null。</exception>
    public static HostMessage ReadHost(ReadOnlySpan<byte> json) => Read<HostMessage>(json);

    /// <summary>標題、內文、完整內文超過 <see cref="MaxTextLength"/> 字的截短，其他欄位不動。都沒超過就回傳同一個物件。</summary>
    public static NotificationItem Shortened(NotificationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var content = item.Content is { Text.Length: > MaxTextLength } full
            ? full with { Text = full.Text[..MaxTextLength], IsTruncated = true }
            : item.Content;
        if ((item.Title?.Length ?? 0) <= MaxTextLength && (item.Body?.Length ?? 0) <= MaxTextLength && ReferenceEquals(content, item.Content))
            return item;

        return item with { Title = Cut(item.Title), Body = Cut(item.Body), Content = content };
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

    private static T Read<T>(ReadOnlySpan<byte> json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("訊息是 null。");
        }
        // 沒有 type 的時候，System.Text.Json 會說不能建立抽象型別，丟的是 NotSupportedException
        catch (NotSupportedException e)
        {
            throw new JsonException($"看不懂的訊息：{e.Message}", e);
        }
    }

    // 訊息本身的欄位照宣告檢查 null。PluginSdk 和 DeskKit.Forms 的型別是插件給的，寫壞的插件會放 null，
    // 這些要原樣送到主程式，由主程式原本的檢查處理
    private static void AllowNullsFromPlugin(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object || type.Type.Assembly == typeof(Protocol).Assembly) return;
        foreach (var property in type.Properties.Where(p => !p.PropertyType.IsValueType))
        {
            property.IsGetNullable = true;
            property.IsSetNullable = true;
        }
    }

    // 插件可能沒照約定傳 null，留給主程式照原本的規則處理
    private static string Cut(string? text) => text is { Length: > MaxTextLength } ? text[..MaxTextLength] : text!;
}
