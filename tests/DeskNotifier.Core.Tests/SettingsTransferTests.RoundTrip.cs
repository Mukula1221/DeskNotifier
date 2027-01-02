using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskKit.Core.Look;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

public sealed partial class SettingsTransferTests
{
    // 只管這台電腦的設定，刻意不匯出。加了新的設定時，要嘛匯出，要嘛寫在這裡
    private static readonly string[] StaysHere =
    [
        nameof(AppSettings.HasSeenWelcome), nameof(AppSettings.AutoDownloadHostUpdates), nameof(AppSettings.AllowUnsignedPluginFiles),
        nameof(AppSettings.SideNavWidth), nameof(AppSettings.IsSideNavCollapsed),
        nameof(AppSettings.WindowWidth), nameof(AppSettings.WindowHeight), nameof(AppSettings.WindowX), nameof(AppSettings.WindowY), nameof(AppSettings.IsWindowMaximized),
    ];

    [Fact]
    public async Task EverySetting_ComesBack_OrStaysOnThisComputer()
    {
        var first = Open();
        first.Settings.Update(_ => EverythingChanged());
        await first.Manager.ReloadAsync();
        var before = first.Settings.Current;

        // 這個測試也要跟得上：加了新的設定卻沒有在 EverythingChanged 改掉的話，匯不匯得出去看不出來
        AssertEveryPropertyDiffers(before, AppSettings.Default);
        AssertEveryPropertyDiffers(before.ToastRules, ToastRules.None);
        AssertEveryPropertyDiffers(before.Appearance, Appearance.Default);
        AssertEveryPropertyDiffers(before.Connections[0], new("", "", false, new Dictionary<string, string>()));
        AssertEveryPropertyDiffers(before.NavGroups[0], new("", "", []));

        var second = Open();
        await second.Transfer.ApplyAsync(first.Transfer.Export(includeIdentity: true));
        var after = second.Settings.Current;

        foreach (var property in PropertiesOf<AppSettings>())
            AssertSame(property.GetValue(StaysHere.Contains(property.Name) ? AppSettings.Default : before), property.GetValue(after), property.Name);
    }

    // 1.0.0、1.6.0、1.10.0 匯出同樣的設定，寫出來的檔案一個字都沒有差
    [Fact]
    public async Task FileFromOldVersions_StillImports()
    {
        var pc = Open();

        await pc.Transfer.ApplyAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Exports", "1.0.0-to-1.10.0.json"), TestContext.Current.CancellationToken));

        var settings = pc.Settings.Current;
        Assert.Equal(new Appearance(LookStyle.Compact, ColorMode.Dark, AccentColor.Purple), settings.Appearance);
        Assert.Equal((true, false, false, true), (settings.GroupBySource, settings.StartWithSystem, settings.AlertWhenDisconnected, settings.HideToastContent));
        var rules = settings.ToastRules;
        Assert.Equal((true, 8, 17), (rules.QuietOutsideWorkHours, rules.WorkStartHour, rules.WorkEndHour));
        Assert.Equal(["緊急"], rules.OnlyWithWords);
        Assert.Equal(["電子報", "廣告"], rules.MutedWords);
        Assert.Equal(["王小明"], rules.AlwaysFrom);
        Assert.Equal([("demo", "我的示範", true, true), ("demo-2", "第二組", false, false)], settings.Connections.Select(c => (c.ConnectionId, c.DisplayName, c.IsEnabled, c.MuteToasts)));
        Assert.Equal(new Dictionary<string, string>(DemoValues()) { ["channels"] = """["c2"]""" }, settings.Connections[0].Values);
        Assert.Equal(DemoValues("https://second.example.com", "hua", "burst"), settings.Connections[1].Values);
        Assert.Equal([new FieldChoice("c2", "公告")], settings.Connections[0].KnownChoices["channels"]);
    }

    // 檔案裡的群組有這台電腦沒裝的插件：略過那一個，群組和其他插件的順序都留著
    [Fact]
    public async Task GroupWithAMissingPlugin_KeepsTheGroupAndTheOrder()
    {
        var pc = Open(WithChatPlugin());
        var file = JsonNode.Parse(FileWith(Demo(), Connection("mail", "mail", []), Connection("chat", "chat", new() { ["server"] = "https://chat.example.com" })))!;
        file["sidebar"] = JsonNode.Parse("""["chat",{"id":"group:1","name":"工作","connections":["mail","demo"]}]""");

        await pc.Transfer.ApplyAsync(file.ToJsonString());

        var layout = NavLayout.Of(pc.Settings.Current, pc.Manager.Plugins.Select(p => p.ConnectionId));
        Assert.Equal(["chat", "工作：demo"], layout.Entries.Select(e => e.Group is { } group ? $"{group.Name}：{string.Join(',', group.Connections)}" : e.ConnectionId));
    }

    private static AppSettings EverythingChanged() => new(
        new(LookStyle.Compact, ColorMode.Dark, AccentColor.Purple), GroupBySource: true, StartWithSystem: false, AlertWhenDisconnected: false, HideToastContent: true, HasSeenWelcome: true,
        [
            new("demo", "demo", true, new Dictionary<string, string>(DemoValues()) { ["channels"] = """["c2"]""" })
            {
                DisplayName = "我的示範", MuteToasts = true, KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>> { ["channels"] = [new("c2", "公告") { Parent = "team" }, new("team", "研發")] },
            },
            new("demo-2", "demo", false, DemoValues("https://second.example.com", "hua", "burst")) { DisplayName = "第二組" },
        ])
    {
        NavGroups = [new("group:1", "工作", ["demo-2"]) { IsCollapsed = true }], NavOrder = ["demo", "group:1"],
        SideNavWidth = 300, IsSideNavCollapsed = true, WindowWidth = 900, WindowHeight = 600, WindowX = 10, WindowY = 20, IsWindowMaximized = true,
        AutoDownloadHostUpdates = false, AllowUnsignedPluginFiles = true,
        ToastRules = new() { QuietOutsideWorkHours = true, WorkStartHour = 8, WorkEndHour = 17, OnlyWithWords = ["緊急"], MutedWords = ["電子報", "廣告"], AlwaysFrom = ["王小明"] },
    };

    private static IEnumerable<PropertyInfo> PropertiesOf<T>() => typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);

    private static void AssertEveryPropertyDiffers<T>(T changed, T original)
    {
        foreach (var property in PropertiesOf<T>())
            Assert.False(JsonNode.DeepEquals(ToJson(property.GetValue(changed)), ToJson(property.GetValue(original))), $"{typeof(T).Name}.{property.Name} 還是預設值，要在 {nameof(EverythingChanged)} 改掉");
    }

    private static void AssertSame(object? expected, object? actual, string name) =>
        Assert.True(JsonNode.DeepEquals(ToJson(expected), ToJson(actual)), $"{name}\n應該是：{ToJson(expected)}\n實際上：{ToJson(actual)}");

    private static JsonNode? ToJson(object? value) => JsonSerializer.SerializeToNode(value);
}
