using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private static readonly SettingField[] Fields =
    [
        new("server", "伺服器網址", FieldKind.Url) { IsRequired = true },
        new("inbox", "收信主機，和網址不同時才填", FieldKind.Url),
        new("login", "登入方式", FieldKind.Choice) { Default = "password", Choices = [new("password", "帳號密碼"), new("token", "個人 token")] },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true, VisibleWhen = new("login", "password") },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true, IsIdentity = true, VisibleWhen = new("login", "password") },
        new("token", "token", FieldKind.Secret) { IsRequired = true, VisibleWhen = new("login", "token") },
        new("interval", "多久查一次", FieldKind.Text) { Default = "1" },
    ];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string SettingsPath => Path.Combine(_folder.FullName, "settings.json");

    private JsonStore<AppSettings> Open() => new(SettingsPath, AppSettings.Default);

    [Fact]
    public void Default_IsWhatTheSpecSays()
    {
        var settings = AppSettings.Default;

        Assert.Equal(Appearance.Default, settings.Appearance);
        Assert.True(settings.StartWithSystem);
        Assert.True(settings.AlertWhenDisconnected);
        Assert.False(settings.GroupBySource);
        Assert.False(settings.HideToastContent);
        Assert.False(settings.HasSeenWelcome);
        Assert.Empty(settings.Connections);
    }

    // 0.4.0 的設定檔沒有這個欄位，換到 0.5.0 也要是打開的
    [Fact]
    public void AutoDownloadHostUpdates_IsOn_ByDefaultAndForOldFiles()
    {
        Assert.True(AppSettings.Default.AutoDownloadHostUpdates);

        File.WriteAllText(SettingsPath, """{ "StartWithSystem": false, "HasSeenWelcome": true }""");
        var old = Open();

        Assert.False(old.WasBroken);
        Assert.False(old.Current.StartWithSystem);
        Assert.True(old.Current.AutoDownloadHostUpdates);

        old.Update(s => s with { AutoDownloadHostUpdates = false });
        Assert.False(Open().Current.AutoDownloadHostUpdates);
    }

    // 開發者選項預設關。舊的設定檔沒有這個欄位，讀出來也要是關的
    [Fact]
    public void AllowUnsignedPluginFiles_IsOff_ByDefaultAndForOldFiles()
    {
        Assert.False(AppSettings.Default.AllowUnsignedPluginFiles);

        File.WriteAllText(SettingsPath, """{ "StartWithSystem": false, "HasSeenWelcome": true }""");
        var old = Open();

        Assert.False(old.WasBroken);
        Assert.False(old.Current.AllowUnsignedPluginFiles);

        old.Update(s => s with { AllowUnsignedPluginFiles = true });
        Assert.True(Open().Current.AllowUnsignedPluginFiles);
    }

    [Fact]
    public void ToastRules_SavedAndLoaded()
    {
        var rules = new ToastRules
        {
            QuietOutsideWorkHours = true, WorkStartHour = 8, WorkEndHour = 17, OnlyWithWords = ["緊急"], MutedWords = ["電子報", "廣告"], AlwaysFrom = ["王小明"],
        };
        Open().Update(s => s with { ToastRules = rules });

        var loaded = Open().Current.ToastRules;

        Assert.Equal((true, 8, 17), (loaded.QuietOutsideWorkHours, loaded.WorkStartHour, loaded.WorkEndHour));
        Assert.Equal(["緊急"], loaded.OnlyWithWords);
        Assert.Equal(["電子報", "廣告"], loaded.MutedWords);
        Assert.Equal(["王小明"], loaded.AlwaysFrom);
    }

    // 舊的設定檔沒有通知規則，讀出來是什麼規則都沒有，上班時間是預設的 9 點到 18 點
    [Fact]
    public void OldFile_HasNoToastRules()
    {
        File.WriteAllText(SettingsPath, """{ "StartWithSystem": false, "HasSeenWelcome": true }""");

        var old = Open();

        Assert.False(old.WasBroken);
        Assert.Equal((false, 9, 18), (old.Current.ToastRules.QuietOutsideWorkHours, old.Current.ToastRules.WorkStartHour, old.Current.ToastRules.WorkEndHour));
        Assert.Empty(old.Current.ToastRules.MutedWords);
        Assert.Empty(old.Current.ToastRules.OnlyWithWords);
        Assert.Empty(old.Current.ToastRules.AlwaysFrom);
    }

    // 不能是 null 的欄位是 null，JsonStore 就當成檔案壞掉，所以用到的地方不用再防一次
    [Theory]
    [InlineData("""{ "HideToastContent": true, "ToastRules": null }""")]
    [InlineData("""{ "HideToastContent": true, "ToastRules": { "MutedWords": null } }""")]
    [InlineData("""{ "HideToastContent": true, "Connections": null }""")]
    public void MissingPartWrittenAsNull_IsABrokenFile(string json)
    {
        File.WriteAllText(SettingsPath, json);

        var broken = Open();

        Assert.True(broken.WasBroken);
        Assert.Same(AppSettings.Default, broken.Current);
    }

    // 清單裡的 null JsonStore 不檢查，要自己拿掉。設定檔被改過才會這樣
    [Fact]
    public void NullConnections_AreLeftOut()
    {
        File.WriteAllText(SettingsPath, """
            {
              "Connections": [
                null,
                { "ConnectionId": "chat", "PluginId": "chat", "IsEnabled": true, "Values": {} },
                null,
                { "ConnectionId": "mail", "PluginId": "mail", "IsEnabled": false, "Values": {} }
              ]
            }
            """);

        var settings = Open();

        Assert.False(settings.WasBroken);
        Assert.Equal(["chat", "mail"], settings.Current.Connections.Select(c => c?.ConnectionId));

        // 存回去之後，檔案裡也沒有了
        settings.Update(s => s with { HasSeenWelcome = true });
        Assert.Equal(["chat", "mail"], Open().Current.Connections.Select(c => c?.ConnectionId));
    }

    [Fact]
    public void Settings_SurviveARestart()
    {
        var look = new Appearance(LookStyle.Compact, ColorMode.Dark, AccentColor.Coral);
        var connection = new ConnectionSettings("chat", "chat", IsEnabled: true, Values("https://chat.example.com", "ming"))
        {
            KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>> { ["channels"] = [new("c1", "一般"), new("c2", "公告")] },
        };
        Open().Update(_ => new AppSettings(
            look, GroupBySource: true, StartWithSystem: false, AlertWhenDisconnected: false, HideToastContent: true, HasSeenWelcome: true, [connection]));

        var again = Open();

        Assert.False(again.WasBroken);
        Assert.Equal((look, true, false, false, true, true), (
            again.Current.Appearance, again.Current.GroupBySource, again.Current.StartWithSystem,
            again.Current.AlertWhenDisconnected, again.Current.HideToastContent, again.Current.HasSeenWelcome));
        var loaded = Assert.Single(again.Current.Connections);
        Assert.Equal(("chat", "chat", true), (loaded.ConnectionId, loaded.PluginId, loaded.IsEnabled));
        Assert.Equal(connection.Values, loaded.Values);
        Assert.Equal([new("c1", "一般"), new("c2", "公告")], Assert.Single(loaded.KnownChoices, c => c.Key == "channels").Value);
    }

    // 手寫的舊檔：還沒有「通知不顯示內容」，連線還沒有 KnownChoices
    [Fact]
    public void SettingsFromAnOlderVersion_StillLoadAndSave()
    {
        File.WriteAllText(SettingsPath, """
            {
              "Appearance": { "Style": "Lines", "Mode": "Light" },
              "GroupBySource": true,
              "StartWithSystem": false,
              "Connections": [
                { "ConnectionId": "chat", "PluginId": "chat", "IsEnabled": true, "Values": { "server": "https://chat.example.com" } }
              ]
            }
            """);

        var store = Open();
        store.Update(s => s with { HasSeenWelcome = true });
        var again = Open();

        Assert.False(again.WasBroken);
        // 舊檔沒有寫主題色，用現在的預設
        Assert.Equal(new Appearance(LookStyle.Lines, ColorMode.Light, AccentColor.System), again.Current.Appearance);
        Assert.Equal((true, false, true, false, true), (
            again.Current.GroupBySource, again.Current.StartWithSystem, again.Current.AlertWhenDisconnected,
            again.Current.HideToastContent, again.Current.HasSeenWelcome));
        var connection = Assert.Single(again.Current.Connections);
        Assert.Equal("https://chat.example.com", connection.Values["server"]);
        Assert.Empty(connection.KnownChoices);
    }

    [Fact]
    public void ToString_HasNoAddressAndNoAccount()
    {
        // record 預設會印出每個欄位。用會印出內容的字典和清單，才看得出來有沒有印
        var values = new PrintedValues { ["server"] = "https://secret.example.com", ["account"] = "secret-ming" };
        var connection = new ConnectionSettings("chat", "chat", IsEnabled: true, values);
        var settings = AppSettings.Default with { Connections = new PrintedConnections { connection } };

        Assert.Contains("secret", $"{values}");
        Assert.DoesNotContain("secret", $"{connection}");
        Assert.DoesNotContain("secret", $"{settings}");
    }

    // 名稱是密碼庫裡的 key。算法一改，所有人存過的密碼都找不到。
    // 期望值是用 PowerShell 另外算的：註解裡的文字，UTF-16（little-endian）的 SHA-256
    [Fact]
    public void SecretName_NeverChangesBetweenVersions()
    {
        // 7:account4:ming6:server16:chat.example.com3:443
        Assert.Equal("connection/chat/password@dbd5d5dadd50eabbc0ed53f4aa5bb96b", NameFor(Values("https://chat.example.com", "ming")));

        // 8:calendar15:dav.example.com4:84438:calendar21:/ming?view=week#today
        Assert.Equal("connection/cal/password@2e9a0943f72872e79523cf2e25b8ab28", NameForCalendar("https://dav.example.com:8443/ming/?view=week#today"));
    }

    // 插件更新之後調換欄位的順序，使用者不用重新輸入密碼
    [Fact]
    public void SecretName_DoesNotDependOnTheOrderOfTheFields()
    {
        var values = Values("https://chat.example.com", "ming");
        values["inbox"] = "https://imap.example.com";

        Assert.Equal(NameFor(values), SecretNames.ForConnection("chat", "password", [.. Fields.Reverse()], values));
    }

    [Fact]
    public void SecretName_ChangesWithServerPortAndAccount()
    {
        var name = NameFor(Values("https://chat.example.com", "ming"));

        Assert.NotNull(name);
        Assert.NotEqual(name, NameFor(Values("https://chat.evil.example", "ming")));
        Assert.NotEqual(name, NameFor(Values("https://chat.example.com:8443", "ming")));
        Assert.NotEqual(name, NameFor(Values("https://chat.example.com", "anna")));
        Assert.NotEqual(name, NameFor(Values("https://chat.example.com", "Ming")));

        // 一樣的伺服器和帳號，只是寫法不同
        Assert.Equal(name, NameFor(Values("https://chat.example.com/", "ming")));
        Assert.Equal(name, NameFor(Values("https://chat.example.com/team/", "ming")));
        Assert.Equal(name, NameFor(Values("https://chat.example.com:443", "ming")));
        Assert.Equal(name, NameFor(Values("HTTPS://Chat.Example.COM", "ming")));
        Assert.Equal(name, NameFor(Values(" https://chat.example.com ", " ming ")));
    }

    // 兩種寫法連到同一台，看起來一樣但連到別台的要分得出來
    [Fact]
    public void SecretName_UsesTheHostThatIsReallyContacted()
    {
        Assert.Equal(NameFor(Values("https://xn--bcher-kva.example", "ming")), NameFor(Values("https://BÜCHER.example", "ming")));

        // 第二個的 a 是俄文字母
        Assert.NotEqual(NameFor(Values("https://chat.example.com", "ming")), NameFor(Values("https://ch\u0430t.example.com", "ming")));
    }

    [Fact]
    public void SecretName_IsDifferentForEachConnectionAndField()
    {
        var values = Values("https://chat.example.com", "ming");

        var names = new[]
        {
            SecretNames.ForConnection("chat", "password", Fields, values),
            SecretNames.ForConnection("chat", "token", Fields, values),
            SecretNames.ForConnection("chat2", "password", Fields, values),
        };

        Assert.Equal(3, names.Distinct().Count());
        Assert.StartsWith("connection/chat/password@", names[0]);
        Assert.StartsWith("connection/chat/token@", names[1]);
        Assert.StartsWith("connection/chat2/password@", names[2]);
    }

    [Fact]
    public void SecretName_IgnoresHiddenAndOtherFields()
    {
        var values = Values("https://chat.example.com", "ming");
        var name = NameFor(values);

        Assert.Equal(name, NameFor(new(values) { ["interval"] = "5" }));
        Assert.Equal(name, NameFor(new(values) { ["unknown"] = "x" }));

        // 用 token 登入時看不到帳號，以前填過的帳號不影響
        var token = new Dictionary<string, string>(values) { ["login"] = "token" };
        Assert.NotEqual(name, NameFor(token));
        Assert.Equal(NameFor(token), NameFor(new(token) { ["account"] = "anna" }));
    }

    // 看不到的網址欄位填錯也沒關係，看得到才要檢查
    [Fact]
    public void SecretName_IgnoresAHiddenAddress()
    {
        SettingField[] fields =
        [
            new("server", "伺服器網址", FieldKind.Url) { IsRequired = true },
            new("proxy", "轉送的主機", FieldKind.Url) { IsRequired = true, VisibleWhen = new("useProxy", "true") },
            new("useProxy", "經過別台主機", FieldKind.Toggle) { Default = "false" },
        ];
        var values = new Dictionary<string, string> { ["server"] = "https://chat.example.com", ["proxy"] = "not an address" };

        Assert.NotNull(SecretNames.ForConnection("chat", "password", fields, values));
        Assert.Null(SecretNames.ForConnection("chat", "password", fields, new Dictionary<string, string>(values) { ["useProxy"] = "true" }));
    }

    // 密碼不會放進設定，但是別人給的設定檔可能硬加一個
    [Fact]
    public void SecretName_NeverDependsOnASecret()
    {
        var values = Values("https://chat.example.com", "ming");

        Assert.Equal(NameFor(values), NameFor(new(values) { ["password"] = "s3cret" }));
    }

    [Fact]
    public void SecretName_UsesTheDefault_ForAMissingValue()
    {
        SettingField[] fields = [.. Fields.Select(f => f.Key == "server" ? f with { Default = "https://chat.example.com" } : f)];
        var complete = new Dictionary<string, string> { ["server"] = "https://chat.example.com", ["login"] = "password", ["account"] = "ming" };
        var name = SecretNames.ForConnection("chat", "password", fields, complete);

        // 設定檔裡的 null 也算沒有
        Assert.Equal(name, SecretNames.ForConnection("chat", "password", fields, new Dictionary<string, string> { ["account"] = "ming" }));
        Assert.Equal(name, SecretNames.ForConnection("chat", "password", fields, new Dictionary<string, string>(complete) { ["server"] = null! }));

        // 沒有 login 的時候，預設值是 password，所以看得到帳號，帳號變了就要換
        Assert.NotEqual(name, SecretNames.ForConnection("chat", "password", fields, new Dictionary<string, string> { ["account"] = "anna" }));
    }

    [Fact]
    public void SecretName_AllowsAnEmptyOptionalAddress()
    {
        var values = Values("https://chat.example.com", "ming");
        var name = NameFor(values);

        Assert.NotNull(name);
        Assert.Equal(name, NameFor(new(values) { ["inbox"] = "" }));
        Assert.Equal(name, NameFor(new(values) { ["inbox"] = " " }));

        // 填了就是另一台會收到密碼的主機
        Assert.NotEqual(name, NameFor(new(values) { ["inbox"] = "https://imap.example.com" }));
        Assert.Null(NameFor(new(values) { ["inbox"] = "imap.example.com" }));
    }

    // 直接把文字接起來的話，這些會一樣
    [Fact]
    public void SecretName_KeepsTheFieldsApart()
    {
        SettingField[] fields =
        [
            new("a", "公司", FieldKind.Text) { IsIdentity = true },
            new("b", "帳號", FieldKind.Text) { IsIdentity = true },
        ];
        string? Name(string a, string b) => SecretNames.ForConnection("chat", "password", fields, new Dictionary<string, string> { ["a"] = a, ["b"] = b });

        string?[] names = [Name("x", "yz"), Name("xy", "z"), Name("xyz", ""), Name("", "xyz"), Name("xbyz", ""), Name("x1:b2:yz", "")];

        Assert.Equal(names.Length, names.Distinct().Count());
    }

    // 插件作者只標了 IsHost、忘了標身分，換了主機一樣不能拿到舊密碼。兩個都標的，名稱要和以前只標身分的一樣，不然存過的密碼會找不到
    [Fact]
    public void SecretName_ChangesWithTheHost()
    {
        var host = new SettingField("host", "收信主機", FieldKind.Text) { IsHost = true };
        string? Name(SettingField field, string value) => SecretNames.ForConnection("mail", "password", [field], new Dictionary<string, string> { ["host"] = value });

        Assert.NotEqual(Name(host, "imap.example.com"), Name(host, "imap.evil.example"));
        Assert.Equal(Name(host with { IsHost = false, IsIdentity = true }, "imap.example.com"), Name(host with { IsIdentity = true }, "imap.example.com"));
    }

    // 例如 https://dav.example.com/ming/，帳號在路徑裡
    [Fact]
    public void SecretName_ChangesWithThePath_OfAnIdentityAddress()
    {
        string[] addresses =
        [
            "https://dav.example.com/ming", "https://dav.example.com/anna", "https://dav.example.com/Ming", "https://dav.example.com",
            "https://dav.example.com/?user=ming", "https://dav.example.com/?user=anna", "https://dav.example.com/#ming", "https://dav.evil.example/ming",
        ];
        Assert.Equal(addresses.Length, addresses.Select(NameForCalendar).Distinct().Count());

        // 一樣的地方，只是寫法不同
        Assert.Equal(NameForCalendar("https://dav.example.com/ming"), NameForCalendar("https://DAV.example.com:443/ming/"));
        Assert.Equal(NameForCalendar("https://BÜCHER.example/ming"), NameForCalendar("https://xn--bcher-kva.example/ming"));
        Assert.Equal(NameForCalendar("https://dav.example.com"), NameForCalendar("https://dav.example.com/"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("chat.example.com")]
    [InlineData("http://chat.example.com")]
    [InlineData("file:///c:/x")]
    [InlineData("/team")]
    [InlineData("https://")]
    [InlineData("https://ming:1234@chat.example.com")]
    [InlineData("https://chat.example.com@evil.example/")]
    [InlineData("https://@chat.example.com")]
    // .NET 的 Uri 讀這兩個，丟的是 IndexOutOfRangeException。別人給的設定檔可以放任何文字
    [InlineData("//\u202E")]
    [InlineData("file://\u202E")]
    // Uri 接受這一個，要算成 ASCII 的時候才發現不行
    [InlineData("https://ü-.example")]
    public void SecretName_IsNull_WithoutAValidAddress(string address) => Assert.Null(NameFor(Values(address, "ming")));

    private static Dictionary<string, string> Values(string server, string account) => new() { ["server"] = server, ["account"] = account };

    private static string? NameFor(Dictionary<string, string> values) => SecretNames.ForConnection("chat", "password", Fields, values);

    private static string? NameForCalendar(string address) => SecretNames.ForConnection(
        "cal", "password", [new("calendar", "行事曆網址", FieldKind.Url) { IsRequired = true, IsIdentity = true }],
        new Dictionary<string, string> { ["calendar"] = address });

    private sealed class PrintedValues : Dictionary<string, string>
    {
        public override string ToString() => string.Join(' ', Values);
    }

    private sealed class PrintedConnections : List<ConnectionSettings>
    {
        public override string ToString() => string.Join(' ', this.SelectMany(c => c.Values.Values));
    }
}
