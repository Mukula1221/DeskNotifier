namespace DeskNotifier.PluginSdk;

/// <summary>使用者在主程式把一則通知移到回收桶，或從回收桶移回收件夾。從 <see cref="IPluginContext.TrashChanges"/> 讀到。</summary>
/// <param name="ItemId">那一則的 <see cref="NotificationItem.Id"/>。</param>
/// <param name="IsTrashed">true 是移到回收桶，false 是移回收件夾。</param>
public sealed record TrashChange(string ItemId, bool IsTrashed);
