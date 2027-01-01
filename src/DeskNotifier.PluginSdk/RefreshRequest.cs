namespace DeskNotifier.PluginSdk;

/// <summary>使用者按了「重新整理」，要插件現在就檢查有沒有新的。從 <see cref="IPluginContext.RefreshRequests"/> 讀到。</summary>
/// <remarks>以後要增加內容，只會加上有預設值的 init 屬性。</remarks>
public sealed record RefreshRequest;
