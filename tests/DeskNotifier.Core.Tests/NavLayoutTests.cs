using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Tests;

/// <summary>左側欄的插件怎麼排。排法寫成一行，例如 <c>a [工作: b c] d</c>，收合的群組名稱後面加 <c>-</c>。</summary>
public sealed class NavLayoutTests
{
    [Theory]
    [InlineData("a b c", "c", "a", false, "c a b")]
    [InlineData("a b c", "a", "c", true, "b c a")]
    [InlineData("a b c", "a", "a", true, "a b c")]
    [InlineData("a b c", "x", "a", true, "a b c")]
    // 放在群組裡的連線旁邊，就進到那個群組
    [InlineData("a [工作: b c] d", "a", "c", false, "[工作: b a c] d")]
    [InlineData("a [工作: b c] d", "b", "c", true, "a [工作: c b] d")]
    [InlineData("a [工作: b c] d", "b", "d", true, "a [工作: c] d b")]
    // 放在群組的旁邊
    [InlineData("a [工作: b c] d", "d", "工作", false, "a d [工作: b c]")]
    [InlineData("a [工作: b c] d", "b", "工作", true, "a [工作: c] b d")]
    // 最後一組搬走，群組就消失
    [InlineData("a [工作: b] d", "b", "a", false, "b a d")]
    [InlineData("a [工作: b] d", "b", "工作", true, "a b d")]
    // 群組
    [InlineData("a [工作: b c] d", "工作", "d", true, "a d [工作: b c]")]
    [InlineData("[工作: a b] [開發: c d] e", "工作", "c", true, "[開發: c d] [工作: a b] e")]
    [InlineData("a [工作: b c] d", "工作", "b", true, "a [工作: b c] d")]
    public void Move(string before, string id, string target, bool isAfter, string expected) =>
        Assert.Equal(expected, Text(Parse(before).Move(IdOf(before, id), IdOf(before, target), isAfter)));

    [Theory]
    [InlineData("a b c", "a c", "[新群組: a c] b")]
    [InlineData("a b c", "b", "a [新群組: b] c")]
    [InlineData("a b c", "a b c", "[新群組: a b c]")]
    [InlineData("a [工作: b c] d", "c a", "[工作: b] [新群組: c a] d")]
    [InlineData("a [工作: b c] d", "b d", "a [工作: c] [新群組: b d]")]
    [InlineData("a [工作: b c] d", "b c", "a [新群組: b c] d")]
    [InlineData("a [工作: b] d", "b", "a [新群組: b] d")]
    [InlineData("a [工作: b] d", "a b", "[新群組: a b] d")]
    public void NewGroup(string before, string connections, string expected)
    {
        var (layout, id) = Parse(before).NewGroup(connections.Split(' '));

        Assert.Equal(expected, Text(layout));
        Assert.Equal("新群組", layout.FindGroup(id!)!.Name);
        Assert.True(NavLayout.IsGroupId(id!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a x")]
    public void NewGroup_WithSomethingItDoesNotKnow_ChangesNothing(string connections)
    {
        var before = Parse("a b");
        var (layout, id) = before.NewGroup(connections.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Same(before, layout);
        Assert.Null(id);
    }

    // 選起來的一起拖
    [Theory]
    [InlineData("a b c d", "a c", "d", true, "b d a c")]
    [InlineData("a b c d", "b d", "a", false, "b d a c")]
    [InlineData("a [工作: b c] d", "a d", "c", false, "[工作: b a d c]")]
    [InlineData("a [工作: b c] d", "b c", "a", false, "b c a d")]
    [InlineData("a [工作: b c] d", "b d", "工作", false, "a b d [工作: c]")]
    public void Move_Several_KeepsThemTogether(string before, string ids, string target, bool isAfter, string expected) =>
        Assert.Equal(expected, Text(Parse(before).Move(ids.Split(' '), IdOf(before, target), isAfter)));

    [Theory]
    [InlineData("a [工作: b c] d", "a d", "[工作: b c a d]")]
    [InlineData("a [工作: b] d", "b d", "a [工作: b d]")]
    [InlineData("a [工作: b c] d", "b c d", "a [工作: b c d]")]
    public void AddTo_Several(string before, string ids, string expected) => Assert.Equal(expected, Text(Parse(before).AddTo(ids.Split(' '), IdOf(before, "工作"))));

    [Theory]
    [InlineData("a [工作: b c]", "a", "[工作: b c a]")]
    [InlineData("a [工作: b c]", "b", "a [工作: c b]")]
    [InlineData("a [工作: b]", "b", "a [工作: b]")]
    [InlineData("a [工作-: b] [開發: c]", "c", "a [工作: b c]")]
    public void AddTo_PutsItLast_AndOpensTheGroup(string before, string connection, string expected) =>
        Assert.Equal(expected, Text(Parse(before).AddTo(connection, IdOf(before, "工作"))));

    [Theory]
    [InlineData("a [工作: b c] d", "b", "a [工作: c] b d")]
    [InlineData("a [工作: b] d", "b", "a b d")]
    [InlineData("a b", "b", "a b")]
    public void TakeOut(string before, string connection, string expected) => Assert.Equal(expected, Text(Parse(before).TakeOut(connection)));

    [Fact]
    public void Dissolve_LeavesTheConnectionsInPlace() =>
        Assert.Equal("a b c d", Text(Parse("a [工作: b c] d").Dissolve(IdOf("a [工作: b c] d", "工作"))));

    [Theory]
    [InlineData("  專案  ", "專案")]
    [InlineData("一\n二", "一 二")]
    [InlineData("   ", "工作")]
    public void Rename_CleansTheName(string name, string expected) =>
        Assert.Equal($"[{expected}: a]", Text(Parse("[工作: a]").Rename(IdOf("[工作: a]", "工作"), name)));

    [Fact]
    public void Rename_CutsLongNames() => Assert.Equal(30, Parse("[工作: a]").Rename(IdOf("[工作: a]", "工作"), new string('長', 50)).Entries[0].Group!.Name.Length);

    // 右鍵選單的「上移」「下移」
    [Theory]
    [InlineData("a [工作: b c] d", "a", 1, "[工作: b c] a d")]
    [InlineData("a [工作: b c] d", "d", -1, "a d [工作: b c]")]
    [InlineData("a [工作: b c] d", "工作", -1, "[工作: b c] a d")]
    [InlineData("a [工作: b c] d", "工作", 1, "a d [工作: b c]")]
    [InlineData("a [工作: b c] d", "b", 1, "a [工作: c b] d")]
    [InlineData("a [工作: b c] d", "a", -1, null)]
    [InlineData("a [工作: b c] d", "d", 1, null)]
    [InlineData("a [工作: b c] d", "b", -1, null)]
    [InlineData("a [工作: b c] d", "c", 1, null)]
    [InlineData("a", "x", 1, null)]
    public void Shift(string before, string id, int step, string? expected)
    {
        var layout = Parse(before);

        Assert.Equal(expected is not null, layout.CanShift(IdOf(before, id), step));
        Assert.Equal(expected ?? before, Text(layout.Shift(IdOf(before, id), step)));
    }

    // 從舊版升上來，照原本的順序
    [Fact]
    public void WithoutSettings_KeepsTheGivenOrder() => Assert.Equal("c a b", Text(NavLayout.Of(AppSettings.Default, ["c", "a", "b"])));

    // 設定檔可能被改過，也可能有已經移除的連線
    [Fact]
    public void Of_SkipsWhatItCannotUse()
    {
        var settings = AppSettings.Default with
        {
            NavGroups =
            [
                new("group:1", "工作", ["a", "gone", "a", "b"]), new("group:1", "一樣的識別碼", ["c"]), new("group:2", "空的", []), new("group:3", "都不在了", ["gone"]),
                new("bad id", "識別碼不對", ["c"]), new("group:4", "  ", ["d"]), null!,
            ],
            NavOrder = ["gone", "group:3", "b", "e", "group:1", "e", null!, "group:9"],
        };

        Assert.Equal("e [工作: a b] [新群組: d] c f", Text(NavLayout.Of(settings, ["a", "b", "c", "d", "e", "f"])));
    }

    [Fact]
    public void NewConnections_GoLast() => Assert.Equal("b [工作: a] c d", Text(NavLayout.Of(Saved("b [工作: a]", ["a", "b"]), ["a", "b", "c", "d"])));

    [Fact]
    public void SaveTo_ThenOf_IsTheSame()
    {
        var saved = Saved("a [工作-: b c] d [開發: e]", ["a", "b", "c", "d", "e"]);

        Assert.Equal("a [工作-: b c] d [開發: e]", Text(NavLayout.Of(saved, ["e", "d", "c", "b", "a"])));
    }

    // 插件這次沒有載入，使用者又搬了別的。下次載入時還在原本的群組
    [Fact]
    public void SaveTo_KeepsConnectionsThatAreNotShownNow()
    {
        var saved = Saved("x [工作: a b] [開發: c] d", ["a", "b", "c", "d", "x"]);

        var moved = NavLayout.Of(saved, ["a", "d"]).Move("d", "a", isAfter: false).SaveTo(saved);
        Assert.Equal("[工作: d a b] x [開發: c]", Text(NavLayout.Of(moved, ["a", "b", "c", "d", "x"])));

        // 真的移除的就不留
        var removed = saved with { Connections = [.. saved.Connections.Where(c => c.ConnectionId != "c")] };
        Assert.DoesNotContain(NavLayout.Of(removed, ["a", "b", "d", "x"]).SaveTo(removed).NavGroups, g => g.Name == "開發");
    }

    [Fact]
    public void Settings_SurviveTheFile()
    {
        var folder = Directory.CreateTempSubdirectory("desk-notifier-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var saved = Saved("a [工作-: b] c", ["a", "b", "c"]) with { SideNavWidth = 300, IsSideNavCollapsed = true };
            new JsonStore<AppSettings>(path, AppSettings.Default).Update(_ => saved);

            var read = new JsonStore<AppSettings>(path, AppSettings.Default).Current;
            Assert.Equal("a [工作-: b] c", Text(NavLayout.Of(read, ["a", "b", "c"])));
            Assert.Equal((300, true), (read.SideNavWidth, read.IsSideNavCollapsed));

            // 1.11.0 的設定檔有這一項，沒有新的那幾項
            File.WriteAllText(path, """{"IsAllNotificationsCollapsed":true}""");
            var old = new JsonStore<AppSettings>(path, AppSettings.Default);
            Assert.False(old.WasBroken);
            Assert.Equal((224, false, 0, 0), (old.Current.SideNavWidth, old.Current.IsSideNavCollapsed, old.Current.NavGroups.Count, old.Current.NavOrder.Count));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static AppSettings Saved(string layout, string[] connections)
    {
        var settings = AppSettings.Default with { Connections = [.. connections.Select(id => new ConnectionSettings(id, id, true, new Dictionary<string, string>()))] };
        return Parse(layout).SaveTo(settings);
    }

    private static string Text(NavLayout layout) =>
        string.Join(' ', layout.Entries.Select(e => e.Group is { } group ? $"[{group.Name}{(group.IsCollapsed ? "-" : "")}: {string.Join(' ', group.Connections)}]" : e.ConnectionId));

    // 測試裡用群組的名稱稱呼群組
    private static string IdOf(string text, string name) => Parse(text).Entries.FirstOrDefault(e => e.Group?.Name == name)?.Id ?? name;

    private static NavLayout Parse(string text)
    {
        var (groups, order, all) = (new List<NavGroup>(), new List<string>(), new List<string>());
        foreach (System.Text.RegularExpressions.Match part in System.Text.RegularExpressions.Regex.Matches(text, @"\[(?<name>[^:\-]+)(?<closed>-?): (?<ids>[^\]]+)\]|(?<id>\w+)"))
        {
            if (part.Groups["id"].Success)
            {
                order.Add(part.Value);
                all.Add(part.Value);
                continue;
            }

            string[] ids = part.Groups["ids"].Value.Split(' ');
            var group = new NavGroup($"group:{part.Groups["name"].Value}", part.Groups["name"].Value, ids) { IsCollapsed = part.Groups["closed"].Length > 0 };
            groups.Add(group);
            order.Add(group.Id);
            all.AddRange(ids);
        }

        return NavLayout.Of(AppSettings.Default with { NavGroups = groups, NavOrder = order }, all);
    }
}
