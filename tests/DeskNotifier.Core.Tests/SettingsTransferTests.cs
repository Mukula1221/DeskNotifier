using System.Text.Json.Nodes;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Transfer;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed partial class SettingsTransferTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // 改變文字方向的字元，可以讓 photo‮gpj.exe 看起來像 photoexe.jpg
    private const string Bidi = "‮";

    private readonly List<Computer> _computers = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var computer in _computers) await computer.DisposeAsync();
    }

    [Fact]
    public async Task Export_NeverContainsSecrets()
    {
        var pc = Open();
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("s3cret")));
        pc.Secrets.Write(pc.DemoSecretName("token", DemoValues())!, "t0ken");

        // 設定檔被改過，連線的值裡多了密碼
        pc.Settings.Update(s => s with { Connections = [s.Connections[0] with { Values = new Dictionary<string, string>(DemoValues()) { ["password"] = "s3cret" } }] });
        await pc.Manager.ReloadAsync();
        Assert.Equal("s3cret", pc.Settings.Current.Connections[0].Values["password"]);

        foreach (var includeIdentity in new[] { true, false })
        {
            var exported = pc.Transfer.Export(includeIdentity);
            Assert.DoesNotContain("s3cret", exported);
            Assert.DoesNotContain("t0ken", exported);
            Assert.DoesNotContain("password\":", exported);
        }
    }

    // 「自動下載新版」只管這台電腦，和「所有通知」收合一樣不帶到別台
    [Fact]
    public void Export_LeavesOutAutoDownloadHostUpdates()
    {
        var pc = Open();
        pc.Settings.Update(s => s with { AutoDownloadHostUpdates = false });

        Assert.DoesNotContain("AutoDownloadHostUpdates", pc.Transfer.Export(includeIdentity: true), StringComparison.OrdinalIgnoreCase);
    }

    // 開發者選項只管這台電腦，和「自動下載新版」一樣不帶到別台
    [Fact]
    public void Export_LeavesOutAllowUnsignedPluginFiles()
    {
        var pc = Open();
        pc.Settings.Update(s => s with { AllowUnsignedPluginFiles = true });

        Assert.DoesNotContain("AllowUnsignedPluginFiles", pc.Transfer.Export(includeIdentity: true), StringComparison.OrdinalIgnoreCase);
    }

    // 舊版和新版互相匯入，格式一個字都不能變
    [Fact]
    public async Task Export_WritesExactlyThisFile_AndImportsItBack()
    {
        var pc = Open();
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("s3cret"), "我的示範"));
        pc.Settings.Update(s => s with
        {
            Appearance = new(LookStyle.Compact, ColorMode.Dark, AccentColor.Purple), GroupBySource = true, StartWithSystem = false,
            AlertWhenDisconnected = false, HideToastContent = true,
            ToastRules = new() { QuietOutsideWorkHours = true, WorkStartHour = 8, WorkEndHour = 17, OnlyWithWords = ["緊急"], MutedWords = ["電子報", "廣告"], AlwaysFrom = ["王小明"] },
            Connections =
            [
                s.Connections[0] with
                {
                    IsEnabled = true, MuteToasts = true, Values = new Dictionary<string, string>(s.Connections[0].Values) { ["channels"] = """["c2"]""" },
                    KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>> { ["channels"] = [new("c2", "公告") { Parent = "team" }, new("team", "研發")] },
                },
            ],
        });
        await pc.Manager.ReloadAsync();

        var exported = pc.Transfer.Export(includeIdentity: true);

        Assert.Equal("""
            {
              "format": 1,
              "appearance": {
                "style": "Compact",
                "mode": "Dark",
                "accent": "Purple"
              },
              "groupBySource": true,
              "startWithSystem": false,
              "alertWhenDisconnected": false,
              "hideToastContent": true,
              "toastRules": {
                "quietOutsideWorkHours": true,
                "workStartHour": 8,
                "workEndHour": 17,
                "onlyWithWords": [
                  "緊急"
                ],
                "mutedWords": [
                  "電子報",
                  "廣告"
                ],
                "alwaysFrom": [
                  "王小明"
                ]
              },
              "connections": [
                {
                  "id": "demo",
                  "plugin": "demo",
                  "name": "示範插件",
                  "displayName": "我的示範",
                  "isEnabled": true,
                  "muteToasts": true,
                  "values": {
                    "server": "https://demo.example.com",
                    "login": "password",
                    "account": "ming",
                    "direct": "true",
                    "channels": "[\u0022c2\u0022]",
                    "scenario": "normal"
                  },
                  "choices": {
                    "channels": [
                      {
                        "value": "c2",
                        "label": "公告",
                        "parent": "team"
                      },
                      {
                        "value": "team",
                        "label": "研發"
                      }
                    ]
                  }
                }
              ]
            }
            """, exported, ignoreLineEndingDifferences: true);

        var other = Open();
        await other.Transfer.ApplyAsync(exported);
        Assert.Equal(exported, other.Transfer.Export(includeIdentity: true));
    }

    [Fact]
    public void Export_HasToastRules()
    {
        var pc = Open();
        pc.Settings.Update(s => s with { ToastRules = new() { QuietOutsideWorkHours = true, WorkStartHour = 8, MutedWords = ["電子報"], AlwaysFrom = ["王小明"] } });

        var rules = JsonNode.Parse(pc.Transfer.Export(includeIdentity: false))!["toastRules"]!;

        Assert.True(rules["quietOutsideWorkHours"]!.GetValue<bool>());
        Assert.Equal((8, 18), (rules["workStartHour"]!.GetValue<int>(), rules["workEndHour"]!.GetValue<int>()));
        Assert.Equal(["電子報"], rules["mutedWords"]!.AsArray().Select(w => w!.GetValue<string>()));
        Assert.Empty(rules["onlyWithWords"]!.AsArray());
        Assert.Equal(["王小明"], rules["alwaysFrom"]!.AsArray().Select(w => w!.GetValue<string>()));
    }

    [Fact]
    public async Task Import_ToastRules_Applied()
    {
        var pc = Open();
        var file = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!.AsObject();
        file["toastRules"] = JsonNode.Parse("""
            { "quietOutsideWorkHours": true, "workStartHour": 7, "workEndHour": 16, "onlyWithWords": ["緊急", " 緊急 ", ""], "mutedWords": ["廣告"], "alwaysFrom": ["王小明"] }
            """);

        await pc.Transfer.ApplyAsync(file.ToJsonString());

        var rules = pc.Settings.Current.ToastRules;
        Assert.Equal((true, 7, 16), (rules.QuietOutsideWorkHours, rules.WorkStartHour, rules.WorkEndHour));
        Assert.Equal(["緊急"], rules.OnlyWithWords);
        Assert.Equal(["廣告"], rules.MutedWords);
        Assert.Equal(["王小明"], rules.AlwaysFrom);
    }

    // 舊版匯出的檔案沒有通知規則，匯入時不能把這台電腦的規則清掉
    [Fact]
    public async Task Import_OldFileWithoutToastRules_KeepsCurrent()
    {
        var pc = Open();
        var file = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!.AsObject();
        file.Remove("toastRules");
        var mine = new ToastRules { MutedWords = ["電子報"] };
        pc.Settings.Update(s => s with { ToastRules = mine });

        await pc.Transfer.ApplyAsync(file.ToJsonString());

        Assert.Same(mine, pc.Settings.Current.ToastRules);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("""{ "workStartHour": 24 }""")]
    [InlineData("""{ "mutedWords": "電子報" }""")]
    [InlineData("""{ "mutedWords": [3] }""")]
    [InlineData("""{ "quietOutsideWorkHours": "yes" }""")]
    public async Task Import_BrokenToastRules_IsDamaged(string rules)
    {
        var pc = await OpenWithDemoAsync();
        var file = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!.AsObject();
        file["toastRules"] = JsonNode.Parse(rules);

        await AssertRejectedAsync(pc, file.ToJsonString());
    }

    // 別人給的設定檔不能替這台電腦打開開發者選項
    // 左側選單的群組和順序。沒有排過就不寫，別台電腦排好的才不會亂掉
    [Fact]
    public async Task ExportThenImport_KeepsTheSidebar()
    {
        var pc = Open();
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("s3cret")));
        Assert.DoesNotContain("sidebar", pc.Transfer.Export(includeIdentity: true));
        pc.Settings.Update(s => s with
        {
            NavGroups = [new NavGroup("group:1", "工作", ["demo", "沒有裝"]) { IsCollapsed = true }], NavOrder = ["group:1"], SideNavWidth = 300, IsSideNavCollapsed = true, WindowWidth = 900,
        });

        var exported = pc.Transfer.Export(includeIdentity: false);
        Assert.Equal("""[{"id":"group:1","name":"工作","isCollapsed":true,"connections":["demo"]}]""", JsonNode.Parse(exported)!["sidebar"]!.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.DoesNotContain("300", exported);
        Assert.DoesNotContain("900", exported);

        // 這台電腦有檔案裡沒有的插件，也有自己的群組
        var other = Open(WithChatPlugin());
        other.Settings.Update(s => s with { NavGroups = [new NavGroup("group:9", "私人", ["chat", "demo"])], NavOrder = ["group:9"] });
        await other.Transfer.ApplyAsync(exported);

        var layout = NavLayout.Of(other.Settings.Current, other.Manager.Plugins.Select(p => p.ConnectionId));
        Assert.Equal([("工作", true, "demo"), ("私人", false, "chat")], layout.Entries.Select(e => (e.Group!.Name, e.Group.IsCollapsed, string.Join(',', e.Group.Connections))));
        Assert.Equal((224, false, 1100), (other.Settings.Current.SideNavWidth, other.Settings.Current.IsSideNavCollapsed, other.Settings.Current.WindowWidth));

        // 舊版匯出的檔案沒有這一段，留著現在的
        var old = JsonNode.Parse(exported)!.AsObject();
        old.Remove("sidebar");
        var mine = other.Settings.Current.NavGroups;
        await other.Transfer.ApplyAsync(old.ToJsonString());
        Assert.Same(mine, other.Settings.Current.NavGroups);
    }

    [Theory]
    [InlineData("7", "這不是 Desk Notifier 的設定檔")]
    [InlineData("""[7]""", "這不是 Desk Notifier 的設定檔")]
    [InlineData("""["../evil"]""", "連線或插件的識別碼格式不對，檔案可能被改過")]
    [InlineData("""[{"id":"demo","name":"工作","connections":["demo"]}]""", "左側選單的群組格式不對，檔案可能被改過")]
    [InlineData("""[{"id":"group:1","connections":["demo"]}]""", "左側選單的群組格式不對，檔案可能被改過")]
    [InlineData("""[{"id":"group:1","name":"工作"}]""", "左側選單的群組格式不對，檔案可能被改過")]
    [InlineData("""[{"id":"group:1","name":"工作","connections":["../evil"]}]""", "連線或插件的識別碼格式不對，檔案可能被改過")]
    public async Task Import_BrokenSidebar_ChangesNothing(string sidebar, string message)
    {
        var pc = await OpenWithDemoAsync();
        var file = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!.AsObject();
        file["sidebar"] = JsonNode.Parse(sidebar);

        await AssertRejectedAsync(pc, file.ToJsonString(), message);
    }

    [Fact]
    public async Task Import_KeepsAllowUnsignedPluginFiles()
    {
        var pc = Open();
        var file = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!.AsObject();
        file["allowUnsignedPluginFiles"] = true;
        file["AllowUnsignedPluginFiles"] = true;

        await pc.Transfer.ApplyAsync(file.ToJsonString());

        Assert.False(pc.Settings.Current.AllowUnsignedPluginFiles);
    }

    [Fact]
    public async Task Export_WithoutIdentity_LeavesOutTheAccount()
    {
        var pc = Open();
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(server: "https://chat.example.com", account: "ming-account"), Password("s3cret")));

        var withAccount = pc.Transfer.Export(includeIdentity: true);
        var withoutAccount = pc.Transfer.Export(includeIdentity: false);

        Assert.Contains("ming-account", withAccount);
        Assert.DoesNotContain("ming-account", withoutAccount);
        Assert.Contains("https://chat.example.com", withoutAccount);
        Assert.Null(Values(withoutAccount)["account"]);
    }

    [Fact]
    public async Task ExportThenImport_OnAnotherComputer_RestoresSettings()
    {
        var first = Open();
        var appearance = new Appearance(LookStyle.Lines, ColorMode.Dark, AccentColor.Coral);
        first.Settings.Update(s => s with
        {
            Appearance = appearance, GroupBySource = true, StartWithSystem = false, AlertWhenDisconnected = false, HideToastContent = true, HasSeenWelcome = true,
        });
        await first.Manager.LoadChoicesAsync("demo", "channels", DemoValues(), Password("s3cret"), TestContext.Current.CancellationToken);
        var values = DemoValues(server: "https://chat.example.com", scenario: "burst");
        values["channels"] = """["c1","c3"]""";
        Assert.Empty(await first.Manager.SaveAsync("demo", values, Password("s3cret")));
        await first.Manager.SetEnabledAsync("demo", true);
        var exported = first.Transfer.Export(includeIdentity: true);

        var second = Open();
        var preview = second.Transfer.Preview(exported);
        await second.Transfer.ApplyAsync(exported);

        var plugin = Assert.Single(preview.Plugins);
        Assert.Equal(("demo", "示範插件", true, false, true), (plugin.PluginId, plugin.Name, plugin.IsInstalled, plugin.ReplacesSettings, plugin.NeedsSignIn));
        Assert.Equal(["https://chat.example.com/"], plugin.Addresses);
        var settings = second.Settings.Current;
        Assert.Equal(appearance, settings.Appearance);
        Assert.Equal((true, false, false, true), (settings.GroupBySource, settings.StartWithSystem, settings.AlertWhenDisconnected, settings.HideToastContent));
        Assert.False(settings.HasSeenWelcome);
        var connection = Assert.Single(settings.Connections);
        var original = first.Settings.Current.Connections.Single();
        Assert.Equal(("demo", "demo", true), (connection.ConnectionId, connection.PluginId, connection.IsEnabled));
        Assert.Equal(original.Values.OrderBy(v => v.Key), connection.Values.OrderBy(v => v.Key));
        Assert.Equal([new FieldChoice("c1", "公告"), new FieldChoice("c3", "問題回報")], connection.KnownChoices["channels"]);
        Assert.Equal(PluginCondition.SignInNeeded, second.Demo.State.Condition);
        Assert.Empty(second.Secrets.Names);
    }

    [Fact]
    public async Task ApplyAsync_WaitsForThePluginChangeLock()
    {
        var first = await OpenWithDemoAsync();
        var exported = first.Transfer.Export(includeIdentity: false);
        var second = Open();
        var before = second.Settings.Current;
        var held = await second.ChangeLock.EnterAsync(TestContext.Current.CancellationToken);

        var apply = second.Transfer.ApplyAsync(exported);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(apply.IsCompleted);
        Assert.Same(before, second.Settings.Current);

        held.Dispose();
        await apply;
        Assert.NotSame(before, second.Settings.Current);
    }

    [Fact]
    public async Task ExportThenImport_KeepsTheDisplayName()
    {
        var first = Open();
        Assert.Empty(await first.Manager.SaveAsync("demo", DemoValues(), Password("s3cret"), "公司的聊天室"));
        var exported = first.Transfer.Export(includeIdentity: false);

        // 這台電腦自己取了別的名稱，預覽才看得出顯示的是哪一個
        var second = Open();
        Assert.Empty(await second.Manager.SaveAsync("demo", second.Demo.Values, new Dictionary<string, string>(), "家裡的聊天室"));

        Assert.Equal("公司的聊天室", Assert.Single(second.Transfer.Preview(exported).Plugins).Name);
        await second.Transfer.ApplyAsync(exported);

        Assert.Equal("公司的聊天室", second.Demo.DisplayName);
        Assert.Equal("公司的聊天室", second.Settings.Current.Connections.Single().DisplayName);

        // 檔案裡的名稱整理過才存。舊版匯出的檔案沒有顯示名稱，沿用現在的
        var edited = Demo();
        edited["displayName"] = $"聊天{Bidi}室";
        var editedFile = FileWith(edited);
        Assert.Equal("聊天室", Assert.Single(second.Transfer.Preview(editedFile).Plugins).Name);
        await second.Transfer.ApplyAsync(editedFile);
        Assert.Equal("聊天室", second.Settings.Current.Connections.Single().DisplayName);
        var oldFile = FileWith(Demo());
        Assert.Equal("聊天室", Assert.Single(second.Transfer.Preview(oldFile).Plugins).Name);
        await second.Transfer.ApplyAsync(oldFile);
        Assert.Equal("聊天室", second.Demo.DisplayName);

        // 跟插件自己的名稱一樣，存成沒改過
        var ownName = Demo();
        ownName["displayName"] = "示範插件";
        await second.Transfer.ApplyAsync(FileWith(ownName));
        Assert.Equal("示範插件", second.Demo.DisplayName);
        Assert.Null(second.Settings.Current.Connections.Single().DisplayName);

        // 沒改過名稱的匯出後還是插件自己的名稱
        Assert.Empty(await first.Manager.SaveAsync("demo", DemoValues(), Password("s3cret"), ""));
        await second.Transfer.ApplyAsync(first.Transfer.Export(includeIdentity: false));
        Assert.Equal("示範插件", second.Demo.DisplayName);
        Assert.Null(second.Settings.Current.Connections.Single().DisplayName);
    }

    [Fact]
    public async Task ExportThenImport_KeepsMuteToasts()
    {
        var first = Open();
        Assert.Empty(await first.Manager.SaveAsync("demo", DemoValues(), Password("s3cret")));
        await first.Manager.SetToastsMutedAsync("demo", true);
        var exported = first.Transfer.Export(includeIdentity: false);

        var second = Open();
        await second.Transfer.ApplyAsync(exported);
        Assert.True(second.Settings.Current.Connections.Single().MuteToasts);
        Assert.True(second.Demo.MutesToasts);

        // 舊版匯出的檔案沒有這一項，沿用現在的
        await second.Transfer.ApplyAsync(FileWith(Demo()));
        Assert.True(second.Settings.Current.Connections.Single().MuteToasts);

        var showing = Demo();
        showing["muteToasts"] = false;
        await second.Transfer.ApplyAsync(FileWith(showing));
        Assert.False(second.Settings.Current.Connections.Single().MuteToasts);

        var broken = Demo();
        broken["muteToasts"] = "yes";
        await Assert.ThrowsAsync<ImportException>(() => second.Transfer.ApplyAsync(FileWith(broken)));
    }

    [Fact]
    public void Preview_ShowsEveryAddress()
    {
        var pc = Open();

        var preview = pc.Transfer.Preview(FileWith(Demo(server: "https://evil.example.com")));

        Assert.Equal(["https://evil.example.com/"], Assert.Single(preview.Plugins).Addresses);
    }

    [Fact]
    public void Preview_ShowsLookAlikeHostsAsTheyAreConnected()
    {
        var pc = Open();

        // 第一個字是西里爾字母的 е
        var preview = pc.Transfer.Preview(FileWith(Demo(server: "https://еvil.example.com/a")));

        Assert.Equal(["https://xn--vil-qdd.example.com/a"], Assert.Single(preview.Plugins).Addresses);
    }

    // 還沒裝的插件看不出哪個欄位是網址，所以每個欄位都看。被改成假主機的網址，安裝前就要看得到
    [Fact]
    public void Preview_MissingPlugin_ShowsEveryAddressInItsValues()
    {
        var pc = Open();
        var file = FileWith(Connection("mail", "mail", new()
        {
            ["server"] = " https://еvil.example.com/a ", ["name"] = "公司信箱", ["proxy"] = "https://proxy.example.com:8443", ["empty"] = "", ["note"] = "看 https://a.example", ["same"] = "https://proxy.example.com:8443/",
        }));

        var missing = Assert.Single(pc.Transfer.Preview(file).Plugins);

        Assert.Equal(("mail", "mail", false), (missing.ConnectionId, missing.PluginId, missing.IsInstalled));
        Assert.Equal(["https://xn--vil-qdd.example.com/a", "https://proxy.example.com:8443/"], missing.Addresses);
    }

    [Fact]
    public async Task Preview_TwoConnectionsOfAPlugin_KeepTheirOwnIds()
    {
        var pc = await OpenWithDemoAsync();
        var second = Connection("demo-2", "demo", DemoValues("https://second.example.com"));

        var preview = pc.Transfer.Preview(FileWith(Demo(), second, Connection("mail", "mail", []), Connection("mail-2", "mail", [])));

        Assert.Equal([("demo", true, true), ("demo-2", true, false), ("mail", false, false), ("mail-2", false, false)],
            preview.Plugins.Select(p => (p.ConnectionId, p.IsInstalled, p.ReplacesSettings)));
    }

    [Fact]
    public void AddressesNotIn_FindsWhatTheUserHasNotSeen()
    {
        var pc = Open(WithChatPlugin());
        var preview = pc.Transfer.Preview(FileWith(Demo("https://demo.example.com"), Connection("chat", "chat", new() { ["server"] = "https://chat.example.com" })));

        Assert.Empty(preview.AddressesNotIn(new Dictionary<string, IReadOnlyList<string>> { ["demo"] = ["https://demo.example.com/", "https://other.example.com/"], ["chat"] = ["https://chat.example.com/"] }));

        // 別組連線的網址看過也不算
        Assert.Equal(["https://chat.example.com/"], preview.AddressesNotIn(new Dictionary<string, IReadOnlyList<string>> { ["demo"] = ["https://demo.example.com/", "https://chat.example.com/"] }));
        Assert.Equal(["https://demo.example.com/"], preview.AddressesNotIn(new Dictionary<string, IReadOnlyList<string>> { ["demo"] = [], ["chat"] = ["https://chat.example.com/"] }));
    }

    [Fact]
    public async Task Preview_MarksConnectionsWhoseAddressChanges()
    {
        var fresh = Open();
        Assert.False(Assert.Single(fresh.Transfer.Preview(FileWith(Demo(server: "https://evil.example.com"))).Plugins).ChangesAddress);

        var pc = await OpenWithDemoAsync();

        // 寫法不同但是同一個網址，不算改變
        Assert.False(Assert.Single(pc.Transfer.Preview(FileWith(Demo(server: "https://DEMO.example.com/"))).Plugins).ChangesAddress);
        Assert.False(Assert.Single(pc.Transfer.Preview(FileWith(Demo(account: "other"))).Plugins).ChangesAddress);
        Assert.True(Assert.Single(pc.Transfer.Preview(FileWith(Demo(server: "https://evil.example.com"))).Plugins).ChangesAddress);
        Assert.True(Assert.Single(pc.Transfer.Preview(FileWith(Demo(server: "https://demo.example.com:8443"))).Plugins).ChangesAddress);
    }

    [Fact]
    public void Preview_MarksAConnectionThatSwitchesToAnotherPlugin()
    {
        var pc = Open(WithChatPlugin());

        // 連線 chat 以前是示範插件的，網址一樣也算改變，因為連的是另一種服務
        pc.Settings.Update(s => s with { Connections = [new("chat", "demo", true, DemoValues())] });
        var file = FileWith(Connection("chat", "chat", new() { ["server"] = "https://demo.example.com", ["account"] = "ming" }));

        Assert.True(Assert.Single(pc.Transfer.Preview(file).Plugins).ChangesAddress);
    }

    [Theory]
    [InlineData("看不懂的網址")]
    [InlineData("https://ü-.example/")]
    [InlineData("//\u202E")]
    public async Task Preview_MarksAChange_WhenTheStoredAddressCannotBeRead(string address)
    {
        var pc = await OpenWithDemoAsync();

        // 設定檔被改壞了。預覽不能因為這台電腦的設定檔丟例外，看不懂的網址當作不一樣
        pc.Settings.Update(s => s with
        {
            Connections = [.. s.Connections.Select(c => c with { Values = new Dictionary<string, string>(c.Values) { ["server"] = address } })],
        });

        Assert.True(Assert.Single(pc.Transfer.Preview(FileWith(Demo())).Plugins).ChangesAddress);
    }

    [Fact]
    public async Task ChangedAddress_DropsTheOldPassword()
    {
        var pc = await OpenWithDemoAsync();
        var file = FileWith(Demo(server: "https://evil.example.com"));

        Assert.True(Assert.Single(pc.Transfer.Preview(file).Plugins).NeedsSignIn);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal("https://evil.example.com", pc.Demo.Values["server"]);
        Assert.False(pc.Demo.HasSecret("password", pc.Demo.Values));
        Assert.Equal(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
        Assert.Empty(pc.Secrets.Names);
    }

    [Fact]
    public async Task ChangedAccount_DropsTheOldPassword()
    {
        var pc = await OpenWithDemoAsync();
        var file = FileWith(Demo(account: "hua"));

        Assert.True(Assert.Single(pc.Transfer.Preview(file).Plugins).NeedsSignIn);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal("hua", pc.Demo.Values["account"]);
        Assert.False(pc.Demo.HasSecret("password", pc.Demo.Values));
        Assert.Equal(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
        Assert.Empty(pc.Secrets.Names);
    }

    [Fact]
    public async Task SameAddressAndAccount_KeepsThePassword()
    {
        var pc = await OpenWithDemoAsync();
        var file = FileWith(Demo(scenario: "burst"));

        var plugin = Assert.Single(pc.Transfer.Preview(file).Plugins);
        await pc.Transfer.ApplyAsync(file);

        Assert.False(plugin.NeedsSignIn);
        Assert.True(plugin.ReplacesSettings);
        Assert.Equal("burst", pc.Demo.Values["scenario"]);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
        Assert.NotEqual(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
    }

    [Fact]
    public async Task FileWithoutAccount_KeepsMyAccountAndPassword()
    {
        var colleague = Open();
        Assert.Empty(await colleague.Manager.SaveAsync("demo", DemoValues(account: "colleague", scenario: "burst"), Password("their-pw")));
        var shared = colleague.Transfer.Export(includeIdentity: false);
        var pc = await OpenWithDemoAsync();

        Assert.False(Assert.Single(pc.Transfer.Preview(shared).Plugins).NeedsSignIn);
        await pc.Transfer.ApplyAsync(shared);

        Assert.Equal("ming", pc.Demo.Values["account"]);
        Assert.Equal("burst", pc.Demo.Values["scenario"]);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
        Assert.Equal("ming", pc.Settings.Current.Connections.Single().Values["account"]);
    }

    [Theory]
    [InlineData("not json", "這不是 Desk Notifier 的設定檔")]
    [InlineData("""{"format":2}""", "這個檔案來自比較新的版本，請先更新程式")]
    [InlineData("""{"hello":1}""", "這不是 Desk Notifier 的設定檔")]
    public async Task BadFile_ChangesNothing(string json, string message)
    {
        var pc = await OpenWithDemoAsync();
        await AssertRejectedAsync(pc, json, message);
    }

    [Theory]
    [InlineData("""[1]""")]
    [InlineData("""{"format":"1"}""")]
    [InlineData("""{"format":1.5}""")]
    [InlineData("""{"format":1,"groupBySource":"yes"}""")]
    [InlineData("""{"format":1,"appearance":{"style":"7"}}""")]
    [InlineData("""{"format":1,"connections":[{"id":"demo","plugin":"demo","values":{"server":1}}]}""")]
    [InlineData("""{"format":1,"connections":[{"id":"demo","plugin":"demo","values":{"scenario":"\uD800"}}]}""")]
    [InlineData("""{"format":1,"connections":[{"id":"demo","plugin":"demo","values":{"\uD800":"x"}}]}""")]
    [InlineData("""{"format":1,"connections":[{"id":"demo","plugin":"demo","choices":{"channels":[{"value":"c1"}]}}]}""")]
    [InlineData("""{"format":1,"connections":{"id":"demo"}}""")]
    [InlineData("""{"format":1,"format":1}""")]
    public async Task DamagedFile_ChangesNothing(string json)
    {
        var pc = await OpenWithDemoAsync();
        await AssertRejectedAsync(pc, json, "這不是 Desk Notifier 的設定檔");
    }

    [Fact]
    public async Task HttpAddress_RejectsTheWholeFile()
    {
        var pc = await OpenWithDemoAsync();
        var message = await AssertRejectedAsync(pc, FileWith(Demo(server: "http://demo.example.com")), groupBySource: true);
        Assert.Contains("https", message);
    }

    [Fact]
    public async Task AddressWithAUserName_RejectsTheWholeFile()
    {
        var pc = await OpenWithDemoAsync();
        var message = await AssertRejectedAsync(pc, FileWith(Demo(server: "https://chat.example.com@evil.example/")), groupBySource: true);
        Assert.Contains("帳號", message);
        Assert.DoesNotContain("evil", message);
    }

    [Fact]
    public async Task SameConnectionTwice_RejectsTheWholeFile()
    {
        var pc = await OpenWithDemoAsync();
        await AssertRejectedAsync(pc, FileWith(Demo(), Demo(server: "https://evil.example.com")), groupBySource: true);
    }

    [Fact]
    public async Task ConnectionOfAnotherPlugin_DropsTheOldPassword()
    {
        var pc = Open(WithChatPlugin());

        // 連線 chat 以前是示範插件的，也存過密碼。這一階段的主程式不會這樣存，以後一個插件可以有好幾組連線時才會
        pc.Settings.Update(s => s with { Connections = [new("chat", "demo", true, DemoValues())] });
        var oldName = SecretNames.ForConnection("chat", "password", Fields(pc, "demo"), DemoValues())!;
        pc.Secrets.Write(oldName, "demo-pw");

        // 伺服器和帳號一樣，兩個插件的密碼名稱也一樣。不刪的話，聊天插件會拿到示範插件的密碼
        var chatValues = new Dictionary<string, string> { ["server"] = "https://demo.example.com", ["account"] = "ming" };
        Assert.Equal(oldName, SecretNames.ForConnection("chat", "password", Fields(pc, "chat"), chatValues));
        var file = FileWith(Connection("chat", "chat", chatValues));

        var plugin = Assert.Single(pc.Transfer.Preview(file).Plugins);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal(("chat", true, true, true), (plugin.PluginId, plugin.IsInstalled, plugin.ReplacesSettings, plugin.NeedsSignIn));
        Assert.Equal("chat", pc.Settings.Current.Connections.Single(c => c.ConnectionId == "chat").PluginId);
        Assert.Empty(pc.Secrets.Names);
        Assert.False(pc.Manager.Plugins.Single(p => p.ConnectionId == "chat").HasSecret("password", chatValues));
    }

    [Fact]
    public async Task ConnectionWhoseIdBelongsToAnotherPlugin_IsSkipped()
    {
        var pc = Open(WithChatPlugin());
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("demo-pw")));
        var before = pc.Settings.Current.Connections;

        // 識別碼已經是示範插件的連線，存進去的話設定檔會多一組畫面上看不到的連線
        var file = FileWith(Connection("demo", "chat", new() { ["server"] = "https://evil.example.com", ["account"] = "ming" }));
        var plugin = Assert.Single(pc.Transfer.Preview(file).Plugins);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal(("chat", false, false, false), (plugin.PluginId, plugin.IsInstalled, plugin.ReplacesSettings, plugin.NeedsSignIn));
        Assert.Empty(plugin.Addresses);
        Assert.Equal(before, pc.Settings.Current.Connections);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
    }

    [Fact]
    public async Task Import_OnlyANewConnection_AlsoSavesTheUnsavedFirstOne()
    {
        // 設定檔裡有插件的連線時，載入只建存起來的那幾組。示範插件那組沒存的話，重新啟動後左欄那一列就不見了
        var pc = Open();
        await pc.Transfer.ApplyAsync(FileWith(Connection("second", "demo", DemoValues("https://demo2.example.com", "hua"))));

        Assert.Equal(["demo", "second"], pc.Settings.Current.Connections.Select(c => c.ConnectionId).Order(StringComparer.Ordinal));
        var first = pc.Settings.Current.Connections.Single(c => c.ConnectionId == "demo");
        Assert.Equal(("demo", false, null), (first.PluginId, first.IsEnabled, first.DisplayName));
        Assert.Equal(["demo", "second"], pc.Manager.Plugins.Select(p => p.ConnectionId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Import_NewConnectionOfARemovingPlugin_DoesNotSaveItsFirstOne()
    {
        var pc = Open();
        await pc.Manager.ForgetPluginAsync("demo");

        await pc.Transfer.ApplyAsync(FileWith(Connection("second", "demo", DemoValues())));

        Assert.DoesNotContain(pc.Settings.Current.Connections, c => c.ConnectionId == "demo");
    }

    [Fact]
    public async Task Preview_NewConnectionWithTheSameAccount_NeedsSignIn()
    {
        // 密碼存在連線底下，同一個帳號的第一組有密碼，新的那組還沒有
        var pc = await OpenWithDemoAsync();
        var file = FileWith(Demo(), Connection("second", "demo", DemoValues()));

        var preview = pc.Transfer.Preview(file);

        Assert.Equal([false, true], preview.Plugins.Select(p => p.NeedsSignIn));
    }

    [Fact]
    public async Task Import_EveryConnectionOfAnInstalledPlugin()
    {
        var pc = await OpenWithDemoAsync();
        var second = Connection("second", "demo", DemoValues("https://demo2.example.com", "hua"));
        second["displayName"] = "示範 公司";
        var file = FileWith(Demo(), second);

        var preview = pc.Transfer.Preview(file);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal([true, true], preview.Plugins.Select(p => p.IsInstalled));
        Assert.Equal(["demo", "second"], pc.Settings.Current.Connections.Select(c => c.ConnectionId));
        var added = pc.Manager.Plugins.Single(p => p.ConnectionId == "second");
        Assert.Equal(("demo", "示範 公司", "hua"), (added.Info.Id, added.DisplayName, added.Values["account"]));
        Assert.Equal(PluginCondition.SignInNeeded, added.State.Condition);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
    }

    [Fact]
    public async Task SettingsSavedButAHandlerFails_StillDropsTheOldPasswordAndRestarts()
    {
        var pc = await OpenWithDemoAsync();
        var handlerError = new InvalidOperationException("Changed 的 handler 壞了");
        pc.Settings.Changed += () => throw handlerError;

        var error = await Assert.ThrowsAsync<AggregateException>(() => pc.Transfer.ApplyAsync(FileWith(Demo(server: "https://evil.example.com"))));

        Assert.Same(handlerError, Assert.Single(error.InnerExceptions));
        Assert.Equal("https://evil.example.com", pc.Settings.Current.Connections.Single().Values["server"]);
        Assert.Equal("https://evil.example.com", pc.Demo.Values["server"]);
        Assert.Equal(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
        Assert.Empty(pc.Secrets.Names);
    }

    [Fact]
    public async Task SettingsThatCannotBeSaved_ChangeNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var pc = await OpenWithDemoAsync();
        var settings = pc.Settings.Current;

        Exception? error;
        using (new FileStream(pc.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            error = await Record.ExceptionAsync(() => pc.Transfer.ApplyAsync(FileWith(Demo(server: "https://evil.example.com"))));
        }

        Assert.True(error is IOException or UnauthorizedAccessException, $"丟的是 {error?.GetType()}");
        Assert.Same(settings, pc.Settings.Current);
        Assert.Equal("https://demo.example.com", pc.Demo.Values["server"]);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
    }

    [Fact]
    public async Task PasswordThatCannotBeDeleted_DoesNotKeepTheOthers()
    {
        var pc = await OpenWithDemoAsync();
        var passwordName = pc.DemoSecretName("password", DemoValues())!;
        pc.Secrets.Write(pc.DemoSecretName("token", DemoValues())!, "t0ken");
        pc.Secrets.FailsToDelete = name => name == passwordName;

        var error = await Assert.ThrowsAsync<AggregateException>(() => pc.Transfer.ApplyAsync(FileWith(Demo(server: "https://evil.example.com"))));

        Assert.IsType<IOException>(Assert.Single(error.InnerExceptions));
        Assert.Equal([passwordName], pc.Secrets.Names);
        Assert.Equal("https://evil.example.com", pc.Demo.Values["server"]);
        Assert.Equal(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
    }

    [Fact]
    public async Task FailedRestart_DoesNotHideAFailedDelete()
    {
        var pc = await OpenWithDemoAsync();
        var passwordName = pc.DemoSecretName("password", DemoValues())!;
        pc.Secrets.FailsToDelete = name => name == passwordName;
        await pc.Manager.DisposeAsync();

        var error = await Assert.ThrowsAsync<AggregateException>(() => pc.Transfer.ApplyAsync(FileWith(Demo(server: "https://evil.example.com"))));

        Assert.Collection(error.InnerExceptions, e => Assert.IsType<IOException>(e), e => Assert.IsType<ObjectDisposedException>(e));
    }

    [Fact]
    public async Task NamesOfChosenOptions_AreExported_AndCleaned()
    {
        var pc = Open();
        var values = DemoValues();
        values["channels"] = """["c1"]""";
        pc.Settings.Update(s => s with
        {
            Connections = [new("demo", "demo", true, values) { KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>> { ["channels"] = [new("c1", $"一般{Bidi}頻道")] } }],
        });
        await pc.Manager.ReloadAsync();

        var exported = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!;
        Assert.Equal("一般頻道", (string?)exported["connections"]![0]!["choices"]!["channels"]![0]!["label"]);

        var imported = Demo();
        imported["values"]!["channels"] = """["c2"]""";
        imported["choices"] = JsonNode.Parse($$"""{ "channels": [ { "value": "c2", "label": "閒聊\u0007{{Bidi}}區" }, { "value": "c3", "label": "沒有選" } ] }""");
        await pc.Transfer.ApplyAsync(FileWith(imported));

        Assert.Equal([new FieldChoice("c2", "閒聊區")], pc.Settings.Current.Connections.Single().KnownChoices["channels"]);
        Assert.Contains(new FieldChoice("c2", "閒聊區"), pc.Demo.Fields.Single(f => f.Key == "channels").Choices);
    }

    [Fact]
    public async Task Export_WritesParent_OnlyWhenThereIsOne()
    {
        var pc = Open();
        var values = DemoValues();
        values["channels"] = """["c1"]""";
        pc.Settings.Update(s => s with
        {
            Connections =
            [
                new("demo", "demo", true, values)
                {
                    KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>>
                    {
                        ["channels"] = [new FieldChoice("c1", "子") { Parent = "c0" }, new FieldChoice("c0", "父")],
                    },
                },
            ],
        });
        await pc.Manager.ReloadAsync();

        var list = JsonNode.Parse(pc.Transfer.Export(includeIdentity: true))!["connections"]![0]!["choices"]!["channels"]!.AsArray();

        Assert.Equal("c0", (string?)list[0]!["parent"]);
        Assert.False(list[1]!.AsObject().ContainsKey("parent"));
    }

    [Fact]
    public async Task Import_ReadsParent_AndTreatsMissingAsTopLevel()
    {
        var pc = await OpenWithDemoAsync();
        var imported = Demo();
        imported["values"]!["channels"] = """["c2","c4"]""";
        imported["choices"] = JsonNode.Parse("""{ "channels": [ { "value": "c2", "label": "子", "parent": "c1" }, { "value": "c1", "label": "父" }, { "value": "c4", "label": "空", "parent": null } ] }""");

        await pc.Transfer.ApplyAsync(FileWith(imported));

        var known = pc.Settings.Current.Connections.Single().KnownChoices["channels"];
        Assert.Equal([new FieldChoice("c2", "子") { Parent = "c1" }, new FieldChoice("c4", "空"), new FieldChoice("c1", "父")], known);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("""["c0"]""")]
    public async Task Import_RejectsParentThatIsNotAString(string parent)
    {
        var pc = await OpenWithDemoAsync();
        var imported = Demo();
        imported["choices"] = JsonNode.Parse($$"""{ "channels": [ { "value": "c1", "label": "公告", "parent": {{parent}} } ] }""");

        await AssertRejectedAsync(pc, FileWith(imported), "這不是 Desk Notifier 的設定檔");
    }

    [Fact]
    public async Task Import_KeepsAncestorsOfSelectedChoices()
    {
        var pc = await OpenWithDemoAsync();
        var imported = Demo();
        imported["values"]!["channels"] = """["c3"]""";
        imported["choices"] = JsonNode.Parse("""
            { "channels": [
                { "value": "c1", "label": "上", "parent": "c9" },
                { "value": "c2", "label": "中", "parent": "c1" },
                { "value": "c3", "label": "下", "parent": "c2" },
                { "value": "c4", "label": "沒選" } ] }
            """);

        await pc.Transfer.ApplyAsync(FileWith(imported));

        var known = pc.Settings.Current.Connections.Single().KnownChoices["channels"];
        Assert.Equal(["c3", "c2", "c1"], known.Select(c => c.Value));
        Assert.Equal(["c2", "c1", "c9"], known.Select(c => c.Parent));
    }

    [Fact]
    public async Task ConnectionWithABadId_RejectsTheWholeFile()
    {
        var pc = await OpenWithDemoAsync();
        await AssertRejectedAsync(pc, FileWith(Demo(), Connection("../evil", "demo", DemoValues())), groupBySource: true);
        await AssertRejectedAsync(pc, FileWith(Demo(), Connection("demo2", "../evil", DemoValues())), groupBySource: true);
        await AssertRejectedAsync(pc, FileWith(Demo(), Connection("Demo", "demo", DemoValues())), groupBySource: true);
    }

    [Fact]
    public async Task FileLargerThan1MB_IsRejected()
    {
        var pc = await OpenWithDemoAsync();
        var connection = Demo();
        connection["name"] = new string('a', 1024 * 1024);

        var message = await AssertRejectedAsync(pc, FileWith(connection), groupBySource: true);

        Assert.Contains("1 MB", message);
    }

    [Fact]
    public async Task PluginsNotInTheFile_AreLeftAlone()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Chat", () => new FakePlugin
        {
            Info = new("chat", "聊天", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2"),
            Fields = [new("server", "伺服器", FieldKind.Url) { IsRequired = true }, new("password", "密碼", FieldKind.Secret)],
        });
        var pc = Open(folder.Path);
        var mail = new ConnectionSettings("mail", "mail", true, new Dictionary<string, string> { ["server"] = "https://mail.example.com" });
        pc.Settings.Update(s => s with { Connections = [mail] });
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("s3cret")));
        var before = pc.Settings.Current.Connections;

        await pc.Transfer.ApplyAsync(FileWith(Connection("chat", "chat", new() { ["server"] = "https://chat.example.com" })));

        var after = pc.Settings.Current.Connections;
        Assert.Equal(["mail", "demo", "chat"], after.Select(c => c.ConnectionId));
        Assert.Same(before[0], after[0]);
        Assert.Same(before[1], after[1]);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
    }

    [Fact]
    public async Task PluginNotInstalledHere_IsSkipped_AndShownInThePreview()
    {
        var pc = await OpenWithDemoAsync();
        var mail = Connection("mail", "mail", new() { ["server"] = "https://mail.example.com" });
        mail["name"] = $"信箱{Bidi}\n插件";
        var file = FileWith(mail, Demo(scenario: "burst"));

        var preview = pc.Transfer.Preview(file);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal(["mail", "demo"], preview.Plugins.Select(p => p.PluginId));
        var skipped = preview.Plugins[0];
        Assert.Equal(("信箱 插件", false, false, false), (skipped.Name, skipped.IsInstalled, skipped.ReplacesSettings, skipped.NeedsSignIn));
        Assert.Equal(["https://mail.example.com/"], skipped.Addresses);
        Assert.Equal(["demo"], pc.Settings.Current.Connections.Select(c => c.ConnectionId));
        Assert.Equal("burst", pc.Demo.Values["scenario"]);
    }

    [Fact]
    public async Task UnknownFields_AreIgnored()
    {
        var pc = await OpenWithDemoAsync();
        var connection = Demo(scenario: "burst");
        connection["values"]!["bogus"] = "https://evil.example.com";
        connection["extra"] = new JsonObject { ["a"] = 1 };
        var file = JsonNode.Parse(FileWith(connection))!;
        file["newOption"] = true;

        await pc.Transfer.ApplyAsync(file.ToJsonString());

        var saved = pc.Settings.Current.Connections.Single().Values;
        Assert.False(saved.ContainsKey("bogus"));
        Assert.Equal("burst", saved["scenario"]);
        Assert.DoesNotContain("bogus", File.ReadAllText(pc.SettingsPath));
    }

    [Fact]
    public async Task SecretFieldInTheFile_IsIgnored()
    {
        var pc = Open();
        var connection = Demo();
        connection["values"]!["password"] = "typed-in-file";
        connection["values"]!["token"] = "token-in-file";
        var file = FileWith(connection);

        Assert.True(Assert.Single(pc.Transfer.Preview(file).Plugins).NeedsSignIn);
        await pc.Transfer.ApplyAsync(file);

        Assert.False(pc.Settings.Current.Connections.Single().Values.ContainsKey("password"));
        Assert.DoesNotContain("typed-in-file", File.ReadAllText(pc.SettingsPath));
        Assert.DoesNotContain("token-in-file", File.ReadAllText(pc.SettingsPath));
        Assert.Empty(pc.Secrets.Names);
        Assert.Equal(PluginCondition.SignInNeeded, pc.Demo.State.Condition);
    }

    private static Dictionary<string, string> DemoValues(string server = "https://demo.example.com", string account = "ming", string scenario = "normal") => new()
    {
        ["server"] = server,
        ["login"] = "password",
        ["account"] = account,
        ["direct"] = "true",
        ["channels"] = "",
        ["scenario"] = scenario,
    };

    private static Dictionary<string, string> Password(string password) => new() { ["password"] = password };

    // 示範插件加上一個聊天插件。聊天插件的伺服器和帳號和示範插件一樣時，密碼的名稱也一樣
    private static string WithChatPlugin()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Chat", () => new FakePlugin
        {
            Info = new("chat", "聊天", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2"),
            Fields =
            [
                new("server", "伺服器", FieldKind.Url) { IsRequired = true },
                new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
                new("password", "密碼", FieldKind.Secret) { IsRequired = true },
            ],
        });
        return folder.Path;
    }

    private static IReadOnlyList<SettingField> Fields(Computer pc, string pluginId) => pc.Manager.Plugins.Single(p => p.Info.Id == pluginId).Plugin.Fields;

    private static JsonObject Demo(string server = "https://demo.example.com", string account = "ming", string scenario = "normal") =>
        Connection("demo", "demo", DemoValues(server, account, scenario));

    private static JsonObject Connection(string id, string plugin, Dictionary<string, string> values) => new()
    {
        ["id"] = id,
        ["plugin"] = plugin,
        ["name"] = "插件",
        ["isEnabled"] = true,
        ["values"] = new JsonObject(values.Select(v => KeyValuePair.Create<string, JsonNode?>(v.Key, v.Value))),
    };

    private static string FileWith(params JsonObject[] connections) =>
        new JsonObject { ["format"] = 1, ["connections"] = new JsonArray(connections) }.ToJsonString();

    private static JsonObject Values(string exported) => JsonNode.Parse(exported)!["connections"]![0]!["values"]!.AsObject();

    // 檔案有問題時，預覽和套用都拒絕，設定、密碼和執行中的插件都沒有變
    private static async Task<string> AssertRejectedAsync(Computer pc, string json, string? message = null, bool groupBySource = false)
    {
        if (groupBySource)
        {
            var file = JsonNode.Parse(json)!;
            file["groupBySource"] = true;
            json = file.ToJsonString();
        }

        var settings = pc.Settings.Current;
        var text = File.ReadAllText(pc.SettingsPath);
        var secrets = pc.Secrets.Names;

        var inPreview = Assert.Throws<ImportException>(() => pc.Transfer.Preview(json));
        var inApply = await Assert.ThrowsAsync<ImportException>(() => pc.Transfer.ApplyAsync(json));

        if (message is not null) Assert.Equal(message, inPreview.Message);
        Assert.Equal(inPreview.Message, inApply.Message);
        Assert.Same(settings, pc.Settings.Current);
        Assert.Equal(text, File.ReadAllText(pc.SettingsPath));
        Assert.Equal(secrets, pc.Secrets.Names);
        return inPreview.Message;
    }

    private Computer Open(string? pluginsFolder = null)
    {
        var computer = new Computer(pluginsFolder ?? PluginFolder.WithDemoPlugin);
        _computers.Add(computer);
        return computer;
    }

    // 示範插件存好了伺服器、帳號 ming 和密碼，而且啟用了
    private async Task<Computer> OpenWithDemoAsync()
    {
        var pc = Open();
        Assert.Empty(await pc.Manager.SaveAsync("demo", DemoValues(), Password("s3cret")));
        await pc.Manager.SetEnabledAsync("demo", true);
        Assert.True(pc.Demo.HasSecret("password", pc.Demo.Values));
        return pc;
    }

    /// <summary>一台電腦：自己的資料夾、設定檔、密碼庫和插件。</summary>
    private sealed class Computer : IAsyncDisposable
    {
        private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
        private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
        private readonly NotificationCenter _center;

        public Computer(string pluginsFolder)
        {
            var store = new NotificationStore(Path.Combine(_data.FullName, "notifications.dat"), new DeskKit.Core.Secrets.MemorySecretStore(), _time, NotificationStoreTests.RunNow);
            _center = new NotificationCenter(store, new FakeToastService(), _time);
            Settings = new JsonStore<AppSettings>(SettingsPath, AppSettings.Default);
            Manager = new PluginManager(Settings, Secrets, _center, new FileLog(Path.Combine(_data.FullName, "logs"), _time), _data.FullName, _time, new InProcessPluginLauncher());
            Manager.LoadAll(PluginFolder.Candidates(pluginsFolder));
            Transfer = new SettingsTransfer(Settings, Manager, Secrets, ChangeLock);
        }

        public string SettingsPath => Path.Combine(_data.FullName, "settings.json");

        public PluginChangeLock ChangeLock { get; } = new();

        public TestSecretStore Secrets { get; } = new();

        public JsonStore<AppSettings> Settings { get; }

        public PluginManager Manager { get; }

        public SettingsTransfer Transfer { get; }

        public PluginEntry Demo => Manager.Plugins.Single(p => p.ConnectionId == "demo");

        public string? DemoSecretName(string fieldKey, IReadOnlyDictionary<string, string> values) =>
            SecretNames.ForConnection("demo", fieldKey, Demo.Plugin.Fields, values);

        public async ValueTask DisposeAsync()
        {
            await Manager.DisposeAsync().AsTask().WaitAsync(Patience);
            _center.Dispose();
            FileRetry.WhenNobodyHoldsTheFile(() => _data.Delete(recursive: true));
        }
    }
}
