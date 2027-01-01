using System.Text.Json.Serialization;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginProtocol;

/// <summary>主程式送給插件執行程式的訊息。</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TestRequest), "test")]
[JsonDerivedType(typeof(ChoicesRequest), "choices")]
[JsonDerivedType(typeof(RunRequest), "run")]
[JsonDerivedType(typeof(ImageRequest), "load-image")]
[JsonDerivedType(typeof(FileRequest), "load-file")]
[JsonDerivedType(typeof(CancelRequest), "cancel")]
[JsonDerivedType(typeof(ReadChangesRequest), "read-changes")]
[JsonDerivedType(typeof(TrashChangesRequest), "trash-changes")]
[JsonDerivedType(typeof(SecretsRequest), "secrets")]
[JsonDerivedType(typeof(RefreshNowRequest), "refresh")]
public abstract record MainMessage;

/// <summary>呼叫 <see cref="INotifierPlugin.TestConnectionAsync"/>。<see cref="Done"/> 帶回結果。</summary>
public sealed record TestRequest(long Id, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets) : MainMessage;

/// <summary>呼叫 <see cref="INotifierPlugin.LoadChoicesAsync"/>。<see cref="Done"/> 帶回選項。</summary>
public sealed record ChoicesRequest(
    long Id, string FieldKey, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets) : MainMessage;

/// <summary>
/// 呼叫 <see cref="INotifierPlugin.RunAsync"/>。<paramref name="Checkpoint"/> 是上次存的位置，跟著一起送，
/// 插件呼叫 <see cref="IPluginContext.LoadCheckpoint"/> 時才能馬上回答，不用問主程式。
/// </summary>
public sealed record RunRequest(
    long Id, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets, string? Checkpoint) : MainMessage;

/// <summary>
/// 呼叫 <see cref="INotifierPlugin.LoadFileAsync"/>，在插件執行程式裡解開圖檔，用 <see cref="ImageLoaded"/> 送回來，再送 <see cref="Done"/>。
/// </summary>
public sealed record ImageRequest(
    long Id, string Reference, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets) : MainMessage;

/// <summary>呼叫 <see cref="INotifierPlugin.LoadFileAsync"/>，用好幾個 <see cref="FileChunk"/> 送回來，再送 <see cref="Done"/>。</summary>
public sealed record FileRequest(
    long Id, string Reference, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets) : MainMessage;

/// <summary>取消編號 <paramref name="Id"/> 的要求。要求已經結束的話什麼都不做。</summary>
public sealed record CancelRequest(long Id) : MainMessage;

/// <summary>交給編號 <paramref name="RunId"/> 的執行，插件從 <see cref="IPluginContext.ReadChanges"/> 讀到。那一次已經結束的話什麼都不做。</summary>
public sealed record ReadChangesRequest(long RunId, IReadOnlyList<ReadChange> Changes) : MainMessage;

/// <summary>交給編號 <paramref name="RunId"/> 的執行，插件從 <see cref="IPluginContext.TrashChanges"/> 讀到。那一次已經結束的話什麼都不做。</summary>
public sealed record TrashChangesRequest(long RunId, IReadOnlyList<TrashChange> Changes) : MainMessage;

/// <summary>編號 <paramref name="RunId"/> 的執行之後讀到的密碼換成這一份，用瀏覽器登入的通行碼快失效時會送。那一次已經結束的話什麼都不做。</summary>
public sealed record SecretsRequest(long RunId, IReadOnlyDictionary<string, string> Secrets) : MainMessage;

/// <summary>
/// 使用者按了「重新整理」，編號 <paramref name="RunId"/> 的執行從 <see cref="IPluginContext.RefreshRequests"/> 讀到。檢查完用 <see cref="Refreshed"/> 回答。
/// 那一次已經結束的話什麼都不做。
/// </summary>
public sealed record RefreshNowRequest(long RunId) : MainMessage;

/// <summary>插件執行程式送給主程式的訊息。</summary>
/// <remarks>
/// 插件給的值可以是 null，原樣送到主程式，主程式原本的檢查才會給一樣的狀態文字和 log。
/// 例如插件 <c>Publish(null)</c>，主程式照舊寫「略過一則通知：插件送了 null」。
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Loaded), "loaded")]
[JsonDerivedType(typeof(LoadFailed), "load-failed")]
[JsonDerivedType(typeof(InfoFailed), "info-failed")]
[JsonDerivedType(typeof(Done), "done")]
[JsonDerivedType(typeof(CheckpointSaved), "checkpoint")]
[JsonDerivedType(typeof(Connected), "connected")]
[JsonDerivedType(typeof(Published), "published")]
[JsonDerivedType(typeof(ImageLoaded), "image")]
[JsonDerivedType(typeof(FileChunk), "chunk")]
[JsonDerivedType(typeof(MarkedRead), "read")]
[JsonDerivedType(typeof(MarkedDeleted), "deleted")]
[JsonDerivedType(typeof(CaughtUp), "caught-up")]
[JsonDerivedType(typeof(Refreshed), "refreshed")]
[JsonDerivedType(typeof(Logged), "log")]
public abstract record HostMessage;

/// <summary>插件載入了，這是它的介紹和設定欄位。連上之後第一則一定是這個、<see cref="LoadFailed"/> 或 <see cref="InfoFailed"/>。</summary>
public sealed record Loaded(PluginInfo? Info, IReadOnlyList<SettingField> Fields) : HostMessage;

/// <summary>插件載入不了。</summary>
public sealed record LoadFailed(LoadError Error) : HostMessage;

/// <summary>插件載入了，但讀 <see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/> 時丟例外。</summary>
public sealed record InfoFailed(RemoteError Error) : HostMessage;

/// <summary>
/// 編號 <paramref name="RequestId"/> 的要求結束了。<paramref name="Error"/> 是 null 代表成功，
/// <paramref name="Choices"/> 只有 <see cref="ChoicesRequest"/> 成功時有值。
/// </summary>
public sealed record Done(long RequestId, IReadOnlyList<FieldChoice>? Choices, RemoteError? Error) : HostMessage
{
    /// <summary><see cref="ImageRequest"/> 或 <see cref="FileRequest"/> 要的檔案不見了，或不能顯示。</summary>
    public bool IsMissing { get; init; }
}

/// <summary>編號 <paramref name="RequestId"/> 的圖片，已經解開。</summary>
/// <param name="Extension">圖檔真正的格式，不含點，例如 <c>png</c>。</param>
public sealed record ImageLoaded(long RequestId, ImagePixels Image, string Extension) : HostMessage;

/// <summary>編號 <paramref name="RequestId"/> 的檔案，照順序的下一段。</summary>
public sealed record FileChunk(long RequestId, byte[] Bytes) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.SaveCheckpoint"/>。</summary>
public sealed record CheckpointSaved(long RunId, string? Value) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.ReportConnected"/>。</summary>
public sealed record Connected(long RunId) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.Publish"/>。內文已經用 <see cref="Protocol.Shortened"/> 截過。</summary>
public sealed record Published(long RunId, NotificationItem? Item) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.MarkRead"/>。</summary>
public sealed record MarkedRead(long RunId, string? ItemId) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.MarkDeleted"/>。</summary>
public sealed record MarkedDeleted(long RunId, string? ItemId) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.CatchUpFinished"/>。</summary>
public sealed record CaughtUp(long RunId) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.RefreshFinished"/>，或那個插件不處理「重新整理」。</summary>
public sealed record Refreshed(long RunId) : HostMessage;

/// <summary>插件在執行 <paramref name="RunId"/> 時呼叫了 <see cref="IPluginContext.Log"/>。</summary>
public sealed record Logged(long RunId, string? Message) : HostMessage;
