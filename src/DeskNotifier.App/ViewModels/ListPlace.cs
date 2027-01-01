namespace DeskNotifier.App.ViewModels;

/// <summary>「通知」畫面在看哪一種地方。</summary>
public enum ListKind
{
    /// <summary>所有插件的收件夾。</summary>
    All,

    /// <summary>一個插件的收件夾。</summary>
    Plugin,

    /// <summary>左側選單一個群組的收件夾，裡面的插件放在一起。</summary>
    Group,

    /// <summary>回收桶，所有插件的放在一起。</summary>
    Trash,

    /// <summary>等稍後提醒的，所有插件的放在一起。</summary>
    Snoozed,

    /// <summary>收件夾裡有星號的，所有插件的放在一起。</summary>
    Starred,
}

/// <summary>「通知」畫面在看的地方，例如「所有通知」、某個插件、某個群組、稍後提醒、已加星號或回收桶。</summary>
/// <param name="Kind">哪一種地方。</param>
/// <param name="ConnectionId">插件的連線 Id，只有 <see cref="ListKind.Plugin"/> 有。還不知道連線 Id 的插件是 null，清單是空的。</param>
/// <param name="Title">清單上方的標題。</param>
public sealed record ListPlace(ListKind Kind, string? ConnectionId, string Title)
{
    /// <summary>左側選單群組的識別碼，只有 <see cref="ListKind.Group"/> 有。</summary>
    public string? GroupId { get; private init; }

    /// <summary>群組裡有哪些連線，只有 <see cref="ListKind.Group"/> 有，其他是空的。</summary>
    public IReadOnlyList<string> Connections { get; private init; } = [];

    /// <summary>同一個地方，只是標題或群組裡的插件可能不一樣。</summary>
    public bool IsSameAs(ListPlace? other) => other is not null && Kind == other.Kind && ConnectionId == other.ConnectionId && GroupId == other.GroupId;

    /// <summary>所有插件的收件夾。</summary>
    public static ListPlace All { get; } = new(ListKind.All, null, "所有通知");

    /// <summary>回收桶。</summary>
    public static ListPlace Trash { get; } = new(ListKind.Trash, null, "回收桶");

    /// <summary>稍後提醒。</summary>
    public static ListPlace Snoozed { get; } = new(ListKind.Snoozed, null, "稍後提醒");

    /// <summary>已加星號。</summary>
    public static ListPlace Starred { get; } = new(ListKind.Starred, null, "已加星號");

    /// <summary>一個插件的收件夾。</summary>
    /// <param name="connectionId">插件的連線 Id，還不知道的話是 null。</param>
    /// <param name="name">插件的顯示名稱，當成標題。</param>
    public static ListPlace Plugin(string? connectionId, string name) => new(ListKind.Plugin, connectionId, name);

    /// <summary>一個群組的收件夾。</summary>
    /// <param name="groupId">左側選單群組的識別碼。</param>
    /// <param name="name">群組的名稱，當成標題。</param>
    /// <param name="connections">群組裡的連線。</param>
    public static ListPlace Group(string groupId, string name, IReadOnlyList<string> connections) =>
        new(ListKind.Group, null, name) { GroupId = groupId, Connections = connections };
}
