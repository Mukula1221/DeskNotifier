using System.Collections.Immutable;

namespace DeskNotifier.Core;

/// <summary>左側欄的一個群組，存在 <see cref="AppSettings.NavGroups"/>。</summary>
/// <param name="Id">群組的識別碼，不會和連線的一樣，看 <see cref="NavLayout.IsGroupId"/>。</param>
/// <param name="Name">使用者取的名稱。</param>
/// <param name="Connections">群組裡的連線，由上到下。</param>
public sealed record NavGroup(string Id, string Name, IReadOnlyList<string> Connections)
{
    /// <summary>收合起來了。</summary>
    public bool IsCollapsed { get; init; }
}

/// <summary>左側欄中間由上到下的一項：一組連線，或一個群組。</summary>
/// <param name="ConnectionId">連線的識別碼，群組是 null。</param>
/// <param name="Group">群組，連線是 null。</param>
public sealed record NavEntry(string? ConnectionId, NavGroup? Group)
{
    /// <summary>連線或群組的識別碼。</summary>
    public string Id => ConnectionId ?? Group!.Id;
}

/// <summary>
/// 左側欄的插件怎麼排、怎麼分群組。只有順序和群組，不知道畫面長什麼樣子。物件不可變，每個動作都回傳新的。
/// </summary>
/// <remarks>
/// 從設定檔讀出來的可能被改過，或有已經移除的連線。<see cref="Of"/> 會整理：找不到的略過，同一組連線只算第一次出現的，空的群組不要，
/// 沒有寫到的連線放在最後面。
/// </remarks>
public sealed class NavLayout
{
    /// <summary>群組名稱最多幾個字。</summary>
    public const int MaxNameLength = 30;

    /// <summary>新群組一開始的名稱。</summary>
    public const string NewGroupName = "新群組";

    // 連線的識別碼不能有冒號，所以不會撞在一起
    private const string GroupPrefix = "group:";

    private readonly ImmutableList<NavEntry> _entries;

    private NavLayout(ImmutableList<NavEntry> entries) => _entries = entries;

    /// <summary>由上到下的連線和群組。群組至少有一組連線。</summary>
    public IReadOnlyList<NavEntry> Entries => _entries;

    /// <summary>這個識別碼是群組的，不是連線的。</summary>
    public static bool IsGroupId(string id) => id.StartsWith(GroupPrefix, StringComparison.Ordinal);

    /// <summary>照設定排出現在有的連線。</summary>
    /// <param name="settings">程式的設定。</param>
    /// <param name="connectionIds">現在有的連線，照沒有排過時的順序。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public static NavLayout Of(AppSettings settings, IEnumerable<string> connectionIds)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(connectionIds);

        List<string> known = [.. connectionIds.Distinct()];
        var left = known.ToHashSet();
        var groups = new Dictionary<string, NavGroup>();
        foreach (var group in settings.NavGroups)
        {
            if (group?.Id is not { } id || !IsGroupId(id) || group.Name is null || group.Connections is null || groups.ContainsKey(id)) continue;
            List<string> connections = [.. group.Connections.Where(c => c is not null && left.Remove(c))];
            if (connections.Count > 0) groups[id] = group with { Name = CleanName(group.Name) ?? NewGroupName, Connections = connections };
        }

        var entries = ImmutableList.CreateBuilder<NavEntry>();
        foreach (var id in settings.NavOrder)
        {
            if (id is null) continue;
            if (groups.Remove(id, out var group)) entries.Add(new NavEntry(null, group));
            else if (left.Remove(id)) entries.Add(new NavEntry(id, null));
        }

        // 沒有寫到的：新裝的插件，或設定檔少了一段
        entries.AddRange(settings.NavGroups.Where(g => g?.Id is { } id && groups.ContainsKey(id)).Select(g => g.Id).Distinct().Select(id => new NavEntry(null, groups[id])));
        entries.AddRange(known.Where(left.Contains).Select(id => new NavEntry(id, null)));
        return new NavLayout(entries.ToImmutable());
    }

    /// <summary>
    /// 寫進設定。現在看不到的連線（例如插件這次沒有載入）留在原本的群組和順序裡，下次看得到時還在一樣的地方。
    /// </summary>
    /// <param name="settings">現在的設定。</param>
    /// <param name="others">還有哪些連線要留著，例如裝了但是還沒填設定的插件。<see cref="AppSettings.Connections"/> 裡的本來就會留。</param>
    /// <exception cref="ArgumentNullException"><paramref name="settings"/> 是 null。</exception>
    public AppSettings SaveTo(AppSettings settings, IEnumerable<string>? others = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var shown = _entries.SelectMany(e => e.Group?.Connections ?? [e.ConnectionId!]).ToHashSet();
        var known = settings.Connections.Select(c => c.ConnectionId).Concat(others ?? []).ToHashSet();
        var groups = new List<NavGroup>();
        foreach (var group in _entries.Select(e => e.Group).OfType<NavGroup>())
        {
            var hidden = settings.NavGroups.FirstOrDefault(g => g?.Id == group.Id)?.Connections?.Where(c => c is not null && !shown.Contains(c) && known.Contains(c)) ?? [];
            groups.Add(group with { Connections = [.. group.Connections, .. hidden] });
        }

        // 整個都看不到的群組和連線，放在最後面
        var hiddenGroups = settings.NavGroups.Where(g => g?.Id is { } id && FindGroup(id) is null && g.Connections?.Any(c => c is not null && !shown.Contains(c) && known.Contains(c)) == true)
            .Select(g => g with { Connections = [.. g.Connections.Where(c => c is not null && !shown.Contains(c) && known.Contains(c))] }).ToList();
        groups.AddRange(hiddenGroups);
        var kept = hiddenGroups.Select(g => g.Id).ToHashSet();
        var hiddenOrder = settings.NavOrder.Where(id => id is not null && (kept.Contains(id) || (known.Contains(id) && !shown.Contains(id))));
        return settings with { NavGroups = groups, NavOrder = [.. _entries.Select(e => e.Id), .. hiddenOrder] };
    }

    /// <summary>移除了這幾組連線，從群組和順序拿掉。不拿掉的話，之後用一樣的識別碼加回來時，會跑進以前的群組。</summary>
    /// <param name="settings">現在的設定。</param>
    /// <param name="connectionIds">移除的連線。</param>
    internal static AppSettings Forget(AppSettings settings, IReadOnlyCollection<string> connectionIds)
    {
        List<NavGroup> groups = [.. settings.NavGroups.Where(g => g is not null)
            .Select(g => g with { Connections = [.. (g.Connections ?? []).Where(c => !connectionIds.Contains(c))] }).Where(g => g.Connections.Count > 0)];
        var gone = settings.NavGroups.Where(g => g is not null).Select(g => g.Id).Except(groups.Select(g => g.Id)).Concat(connectionIds).ToHashSet();
        return settings with { NavGroups = groups, NavOrder = [.. settings.NavOrder.Where(id => !gone.Contains(id))] };
    }

    /// <summary>連線在哪個群組，不在群組裡是 null。</summary>
    public NavGroup? GroupOf(string connectionId) => _entries.Select(e => e.Group).FirstOrDefault(g => g?.Connections.Contains(connectionId) == true);

    /// <summary>找群組，沒有是 null。</summary>
    public NavGroup? FindGroup(string groupId) => _entries.FirstOrDefault(e => e.Group?.Id == groupId)?.Group;

    /// <summary>把連線或群組搬到另一個的前面或後面。目標在群組裡的話，連線也會進到那個群組。</summary>
    /// <param name="id">要搬的連線或群組。</param>
    /// <param name="targetId">放在哪一個旁邊，連線或群組都可以。</param>
    /// <param name="isAfter">放在後面。目標是群組時，是整個群組的後面。</param>
    /// <returns>搬好的。群組不能放進群組裡，會放在目標那個群組的旁邊。找不到，或放在自己旁邊的話不變。</returns>
    public NavLayout Move(string id, string targetId, bool isAfter)
    {
        if (id == targetId || !Has(id) || !Has(targetId)) return this;

        var target = targetId;
        if (GroupOf(targetId) is { } home)
        {
            if (home.Id == id) return this;
            if (!IsGroupId(id))
            {
                var inside = Without(id);
                var group = inside.FindGroup(home.Id)!;
                var at = group.Connections.ToList().IndexOf(targetId) + (isAfter ? 1 : 0);
                return inside.Replace(group, group with { Connections = [.. group.Connections.Take(at), id, .. group.Connections.Skip(at)] });
            }

            target = home.Id;
        }

        var entry = EntryOf(id);
        var rest = Without(id);

        // 群組只剩這一組連線，又放在那個群組旁邊：群組消失了，留在原本的地方
        var index = rest._entries.FindIndex(e => e.Id == target);
        if (index < 0) return new NavLayout(_entries.SetItem(_entries.FindIndex(e => e.Id == target), entry));
        return new NavLayout(rest._entries.Insert(index + (isAfter ? 1 : 0), entry));
    }

    /// <summary>把好幾組連線搬到另一個的前面或後面，照給的順序排在一起。其他和 <see cref="Move(string, string, bool)"/> 一樣。</summary>
    public NavLayout Move(IReadOnlyList<string> ids, string targetId, bool isAfter)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var layout = this;
        foreach (var id in ids)
        {
            layout = layout.Move(id, targetId, isAfter);
            (targetId, isAfter) = (id, true);
        }

        return layout;
    }

    /// <summary>幾組連線組成新的群組，放在第一組原本的地方。第一組本來就在群組裡的話，放在那個群組後面。</summary>
    /// <param name="connectionIds">放進去的連線，由上到下。</param>
    /// <returns>新的排法，和新群組的識別碼。有找不到的連線，或一組都沒有的話不變，識別碼是 null。</returns>
    public (NavLayout Layout, string? GroupId) NewGroup(IReadOnlyList<string> connectionIds)
    {
        ArgumentNullException.ThrowIfNull(connectionIds);
        if (connectionIds.Count == 0 || connectionIds.Any(id => IsGroupId(id) || !Has(id))) return (this, null);

        var first = connectionIds[0];
        var group = new NavGroup($"{GroupPrefix}{Guid.NewGuid():N}", NewGroupName, [first]);
        var entry = new NavEntry(null, group);
        NavLayout layout;
        if (GroupOf(first) is { } home)
        {
            var at = _entries.FindIndex(e => e.Group == home);
            var rest = Without(first);
            layout = new NavLayout(rest._entries.Insert(rest.FindGroup(home.Id) is null ? at : at + 1, entry));
        }
        else
        {
            layout = new NavLayout(_entries.SetItem(_entries.FindIndex(e => e.Id == first), entry));
        }

        return (layout.AddTo([.. connectionIds.Skip(1)], group.Id), group.Id);
    }

    /// <summary>把好幾組連線放進群組的最後面，照給的順序。</summary>
    public NavLayout AddTo(IReadOnlyList<string> connectionIds, string groupId)
    {
        ArgumentNullException.ThrowIfNull(connectionIds);
        return connectionIds.Aggregate(this, (layout, id) => layout.AddTo(id, groupId));
    }

    /// <summary>把連線放進群組的最後面。已經在裡面的搬到最後面。群組會展開。</summary>
    public NavLayout AddTo(string connectionId, string groupId)
    {
        if (IsGroupId(connectionId) || !Has(connectionId) || FindGroup(groupId) is not { } group) return this;
        if (group.Connections is [var only] && only == connectionId) return this;

        var rest = Without(connectionId);
        group = rest.FindGroup(groupId)!;
        return rest.Replace(group, group with { Connections = [.. group.Connections, connectionId], IsCollapsed = false });
    }

    /// <summary>把連線從群組拿出來，放在那個群組的後面。</summary>
    public NavLayout TakeOut(string connectionId) => GroupOf(connectionId) is { } group ? Move(connectionId, group.Id, isAfter: true) : this;

    /// <summary>解散群組，裡面的連線留在原本的地方。</summary>
    public NavLayout Dissolve(string groupId)
    {
        var at = _entries.FindIndex(e => e.Group?.Id == groupId);
        return at < 0 ? this : new NavLayout(_entries.RemoveAt(at).InsertRange(at, _entries[at].Group!.Connections.Select(c => new NavEntry(c, null))));
    }

    /// <summary>改群組的名稱，會整理過。整理完是空的就不變。</summary>
    public NavLayout Rename(string groupId, string name) =>
        FindGroup(groupId) is { } group && CleanName(name) is { } clean ? Replace(group, group with { Name = clean }) : this;

    /// <summary>收合或展開群組。</summary>
    public NavLayout Collapse(string groupId, bool isCollapsed) => FindGroup(groupId) is { } group ? Replace(group, group with { IsCollapsed = isCollapsed }) : this;

    /// <summary>能不能往上或往下一格。群組裡的連線只在群組裡換順序。</summary>
    /// <param name="id">連線或群組。</param>
    /// <param name="step">-1 是往上，1 是往下。</param>
    public bool CanShift(string id, int step)
    {
        var (at, count) = PlaceOf(id);
        return at >= 0 && at + step >= 0 && at + step < count;
    }

    /// <summary>往上或往下一格，和旁邊的換位置。不能的話不變。</summary>
    /// <param name="id">連線或群組。</param>
    /// <param name="step">-1 是往上，1 是往下。</param>
    public NavLayout Shift(string id, int step)
    {
        if (!CanShift(id, step)) return this;

        var (at, _) = PlaceOf(id);
        var neighbour = GroupOf(id) is { } group ? group.Connections[at + step] : _entries[at + step].Id;
        return Move(id, neighbour, isAfter: step > 0);
    }

    private static string? CleanName(string name)
    {
        var clean = DeskKit.Core.Text.DisplayText.Clean(name, MaxNameLength);
        return string.IsNullOrWhiteSpace(clean) ? null : clean.Trim();
    }

    private bool Has(string id) => _entries.Any(e => e.Id == id) || GroupOf(id) is not null;

    private NavEntry EntryOf(string id) => _entries.FirstOrDefault(e => e.Id == id) ?? new NavEntry(id, null);

    private (int At, int Count) PlaceOf(string id) =>
        GroupOf(id) is { } group ? (group.Connections.ToList().IndexOf(id), group.Connections.Count) : (_entries.FindIndex(e => e.Id == id), _entries.Count);

    private NavLayout Replace(NavGroup old, NavGroup updated) => new(_entries.SetItem(_entries.FindIndex(e => e.Group == old), new NavEntry(null, updated)));

    // 拿掉最後一組連線的群組也一起拿掉
    private NavLayout Without(string id)
    {
        if (GroupOf(id) is not { } group) return new NavLayout(_entries.RemoveAll(e => e.Id == id));
        List<string> left = [.. group.Connections.Where(c => c != id)];
        return left.Count > 0 ? Replace(group, group with { Connections = left }) : new NavLayout(_entries.RemoveAll(e => e.Group == group));
    }
}
