using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>收件夾或回收桶裡的一則通知。</summary>
/// <param name="ConnectionId">哪一組連線收到的。</param>
/// <param name="Item">通知的內容。</param>
/// <param name="VisibleAt">到這個時間才讓使用者看到，是收到的時間加上 <see cref="NotificationItem.HoldFor"/>。</param>
/// <param name="IsRead">使用者讀過了。在回收桶裡的也有已讀和未讀。</param>
/// <param name="InboxSince">進收件夾的時間，收件夾的 30 天從這裡算。從回收桶移回來的，是移回來的時間。</param>
/// <param name="TrashedAt">移進回收桶的時間，回收桶的 30 天從這裡算。在收件夾裡就是 null。</param>
public sealed record StoredItem(
    string ConnectionId, NotificationItem Item, DateTimeOffset VisibleAt, bool IsRead, DateTimeOffset InboxSince, DateTimeOffset? TrashedAt)
{
    /// <summary>清單裡認得出這一則的東西。Id 由插件決定，不同的連線可能一樣，所以要連著連線一起看。</summary>
    public (string ConnectionId, string ItemId) Key => (ConnectionId, Item.Id);

    /// <summary>在回收桶裡就是 true。</summary>
    public bool IsInTrash => TrashedAt is not null;

    /// <summary>稍後提醒的時間。沒有設定稍後提醒就是 null。</summary>
    public DateTimeOffset? RemindAt { get; init; }

    /// <summary>設定稍後提醒之前是不是已讀，取消提醒時照這個還原。沒有設定稍後提醒就是 null。</summary>
    public bool? WasRead { get; init; }

    /// <summary>上一次稍後提醒到時間的時間，清單照這個時間排。沒提醒過就是 null。</summary>
    public DateTimeOffset? RemindedAt { get; init; }

    /// <summary>正在等稍後提醒就是 true。等待中的一律存成未讀，<see cref="WasRead"/> 才是原本的狀態。</summary>
    public bool IsSnoozed => RemindAt is not null;

    /// <summary>使用者加了星號。移進回收桶也留著，移回收件夾後還在。</summary>
    public bool IsStarred { get; init; }
}
