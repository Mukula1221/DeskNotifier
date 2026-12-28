using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Tests.Try;

/// <summary>
/// packaging/macos/try.sh 在真的主程式上用的插件，不用填設定，啟用後就送兩則通知，中間隔一段時間，才不會合併成一則。
/// </summary>
public sealed class TryPlugin : INotifierPlugin
{
    // 10 秒內的兩則會合併成一則。try.sh 還要在第二則來之前看完第一則，大約 10 秒，GitHub 的 Mac 忙的時候會更久
    private static readonly TimeSpan BetweenNotifications = TimeSpan.FromSeconds(25);

    /// <inheritdoc />
    public PluginInfo Info { get; } = new(
        "try", "試用插件", "自動試用時用的，不要裝。", new Version(0, 1, 0), new Version(0, 5, 0), "M4 4h16v12H7l-3 4z", "#1565C0");

    /// <inheritdoc />
    public IReadOnlyList<SettingField> Fields { get; } = [];

    /// <inheritdoc />
    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

    /// <inheritdoc />
    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ReportConnected();
        context.CatchUpFinished();

        // 每次執行都是新的，重開程式之後才會再跳
        var run = DateTimeOffset.Now.ToUnixTimeSeconds();

        // % 開頭的字在 macOS 的通知裡可能被當成格式，要確認照原樣顯示
        Publish(context, $"mail-{run}", "小明", "會議改到三點，進度 100% %@ %d", new NotificationKind("封", "新信"));
        await Task.Delay(BetweenNotifications, ct);
        Publish(context, $"chat-{run}", "小美", "中午要一起吃飯嗎？", new NotificationKind("則", "私訊"));
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    private static void Publish(IPluginContext context, string id, string title, string body, NotificationKind kind) =>
        context.Publish(new NotificationItem(id, title, body, DateTimeOffset.Now, new Uri($"https://example.com/{id}"), kind, IsCatchUp: false)
        {
            Content = new MessageContent($"{body}\n\n這是自動試用時送的假內容。", ContentFormat.PlainText),
        });
}
