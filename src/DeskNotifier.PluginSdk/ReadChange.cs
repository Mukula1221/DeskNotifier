namespace DeskNotifier.PluginSdk;

/// <summary>使用者在主程式把一則通知標成已讀或未讀。從 <see cref="IPluginContext.ReadChanges"/> 讀到。</summary>
/// <param name="ItemId">那一則的 <see cref="NotificationItem.Id"/>。</param>
/// <param name="IsRead">true 是標成已讀，false 是標成未讀。</param>
public sealed record ReadChange(string ItemId, bool IsRead);
