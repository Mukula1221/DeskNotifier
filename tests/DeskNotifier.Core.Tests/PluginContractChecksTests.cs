using System.Diagnostics;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

public sealed class PluginContractChecksTests : IDisposable
{
    private const string Secret = "p@ss/w0rd";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // 檢查工具等假插件停下來的時間。假插件永遠不會停，所以短一點
    private static readonly TimeSpan ShortLimit = TimeSpan.FromMilliseconds(300);

    private static readonly FieldValues Values = new(new Dictionary<string, string>(), _ => Secret);

    // 放開故意卡住的執行緒
    private readonly ManualResetEventSlim _release = new();

    public void Dispose() => _release.Set();

    [Fact]
    public async Task ContractChecks_PassForTheDemoPlugin()
    {
        foreach (var scenario in new[] { "normal", "burst", "catch-up", "unreachable", "sign-in", "crash" })
        {
            var plugin = new DemoPlugin(new WaitingTimeProvider());
            var values = new FieldValues(plugin.Fields.ToDictionary(f => f.Key, f => f.Key == "scenario" ? scenario : f.Default), _ => Secret);

            PluginContractChecks.CheckDescription(plugin);
            await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, values, [Secret]);
            if (scenario is "unreachable" or "sign-in" or "crash") continue;

            await PluginContractChecks.CheckStopsQuicklyAsync(plugin, values, Limit);
            PluginContractChecks.CheckCalls(await RecordAsync(plugin, values));
        }
    }

    // 下面每個違反都是從這個插件改一個地方，所以找到的一定是改的那個地方
    [Fact]
    public async Task ContractChecks_PassForTheFakePlugin()
    {
        var plugin = new FakePlugin();

        PluginContractChecks.CheckDescription(plugin);
        await PluginContractChecks.CheckStopsQuicklyAsync(plugin, Values, Limit);
        await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, [Secret]);
        PluginContractChecks.CheckCalls(await RecordAsync(plugin, Values));
    }

    [Theory]
    [InlineData("Id 有大寫")]
    [InlineData("Id 有路徑")]
    [InlineData("Id 是空的")]
    [InlineData("Id 開頭是 -")]
    [InlineData("Id 結尾有換行")]
    [InlineData("Id 有 65 個字")]
    [InlineData("欄位 Key 重複")]
    [InlineData("顯示條件指到不存在的欄位")]
    [InlineData("顯示條件的值不是選項")]
    [InlineData("顯示條件的值不是 true 或 false")]
    [InlineData("顯示條件指到密碼欄位")]
    [InlineData("顯示條件是密碼欄位沒有值")]
    [InlineData("瀏覽器登入不是密碼欄位")]
    [InlineData("瀏覽器登入的網址不是 https")]
    [InlineData("瀏覽器登入沒有程式編號的欄位")]
    [InlineData("瀏覽器登入的帳號欄位不存在")]
    [InlineData("瀏覽器登入的程式編號不是身分")]
    [InlineData("主機不是文字欄位")]
    [InlineData("刪掉的 Id 有密碼")]
    [InlineData("建構式一定要參數")]
    [InlineData("代表色是名稱")]
    [InlineData("代表色只有 3 碼")]
    [InlineData("圖示是空的")]
    [InlineData("圖示是檔名")]
    [InlineData("圖示超出 24x24")]
    [InlineData("先存 checkpoint 再送通知")]
    [InlineData("送了通知但沒有存 checkpoint")]
    [InlineData("沒有回報已連上")]
    [InlineData("沒有回報補漏完成")]
    [InlineData("先回報補漏完成才回報已連上")]
    [InlineData("第一次連上沒有存位置")]
    [InlineData("一直呼叫，多到記不下來")]
    [InlineData("記滿了也沒有存過 checkpoint")]
    [InlineData("補漏完成之後又補了一則")]
    [InlineData("通知的 Id 是空的")]
    [InlineData("通知的 Id 重複")]
    [InlineData("通知的網址是 http")]
    [InlineData("通知的網址是檔案")]
    [InlineData("通知的網址不完整")]
    [InlineData("通知的網址有帳號")]
    [InlineData("通知沒有網址")]
    [InlineData("不理會取消")]
    [InlineData("剛補完時會看取消，等待時不理會")]
    [InlineData("卡住執行緒")]
    [InlineData("取消時卡住")]
    [InlineData("自己結束")]
    [InlineData("還沒取消就丟例外")]
    [InlineData("取消時說成斷線")]
    [InlineData("關掉連線造成的例外直接往外丟")]
    [InlineData("log 有密碼")]
    [InlineData("標題有密碼")]
    [InlineData("內文有密碼")]
    [InlineData("網址有密碼")]
    [InlineData("完整內文有密碼")]
    [InlineData("附件檔名有密碼")]
    [InlineData("完整內文是 null")]
    [InlineData("附件清單是 null")]
    [InlineData("附件裡有 null")]
    [InlineData("log 寫了完整內文")]
    [InlineData("log 寫了附件檔名")]
    [InlineData("通知的 Id 有密碼")]
    [InlineData("種類有密碼")]
    [InlineData("已讀的 Id 有密碼")]
    [InlineData("checkpoint 有密碼")]
    [InlineData("第二次執行才寫出密碼")]
    [InlineData("例外訊息有密碼")]
    [InlineData("內層例外有密碼")]
    [InlineData("測試連線的例外有密碼")]
    [InlineData("載入選項的例外有密碼")]
    [InlineData("選項有密碼")]
    [InlineData("一直呼叫，檢查不完有沒有密碼")]
    [InlineData("選項清單是 null")]
    [InlineData("選項裡有 null")]
    [InlineData("選項沒有名稱")]
    public async Task ContractChecks_FindEachViolation(string violation)
    {
        var (check, rule) = Violations[violation];

        var error = await Assert.ThrowsAsync<PluginContractException>(() => check(this));

        // 只找到一個問題，而且是對的那一個
        Assert.Contains(rule, error.Message);
        Assert.DoesNotContain("\n", error.Message);

        // 檢查的結果會出現在別人的 CI，不能把找到的密碼再印一次
        Assert.DoesNotContain(Secret, error.ToString());
    }

    [Fact]
    public void ContractChecks_ReportAllProblemsAtOnce()
    {
        var plugin = new FakePlugin { Info = FakePlugin.GoodInfo with { Id = "Bad Id", AccentColor = "red", Icon = "" } };

        var error = Assert.Throws<PluginContractException>(() => PluginContractChecks.CheckDescription(plugin));

        Assert.Equal(3, error.Message.Split('\n').Length);
    }

    [Theory]
    [InlineData("M4 4h16v12H7l-3 4z")]
    [InlineData("M12,2 C6.48,2 2,6.48 2,12 s4.48,10 10,10 10-4.48 10-10 S17.52,2 12,2 Z")]
    [InlineData("m4 4 16 0 0 16-16 0z")] // M 後面多的座標是直線
    [InlineData("M2 12a10 10 0 1020 0 10 10 0 10-20 0z")] // 弧線的兩個旗標可以和後面的數字連在一起
    [InlineData("M4,4Q12 0 20 4T20 20L.5.5V1e-1H1.2E+1Z\n")] // 小數可以省略 0，也可以寫成指數
    [InlineData("M0 0H24V24H0ZM6 6h12v12H6z")]
    [InlineData("M4 4h16v16zl1 1")] // z 之後回到起點 (4, 4)
    public void Icons_InTheirManySpellings_AreAccepted(string icon) =>
        PluginContractChecks.CheckDescription(new FakePlugin { Info = FakePlugin.GoodInfo with { Icon = icon } });

    [Theory]
    [InlineData("L4 4")] // 沒有先移到起點
    [InlineData("M4")]
    [InlineData("M4 4 L5")]
    [InlineData("M4 4 X 5 5")]
    [InlineData("M4 4 A 5 5 0 2 0 8 8")] // 旗標只能是 0 或 1
    [InlineData("M4 4 L 1e+999 4")]
    [InlineData("M4 4 V 1e1")] // SVG 允許，但是主程式用 Avalonia 畫，Avalonia 的指數一定要有正負號
    [InlineData("M4 4, L 5 5")]
    [InlineData("M4 4 L 5,,5")]
    [InlineData("M4 4 z 5 5")]
    [InlineData("M4 4 h 20.1")]
    [InlineData("M4 4 v -5")]
    [InlineData("M480-80q-83 0-156 31")] // 960x960 的圖示，忘了換成 24x24 的
    [InlineData("<path d=\"M4 4h16\"/>")] // 只要 d 的內容
    public void Icons_ThatCannotBeDrawn_AreRejected(string icon) =>
        Assert.Throws<PluginContractException>(() => PluginContractChecks.CheckDescription(new FakePlugin { Info = FakePlugin.GoodInfo with { Icon = icon } }));

    [Fact]
    public async Task ContractChecks_WithNothingToLookFor_AreRejected()
    {
        // 空的 secrets 什麼都找不到，空字串到處都找得到
        await Assert.ThrowsAsync<ArgumentException>(() => PluginContractChecks.CheckNeverLogsSecretsAsync(new FakePlugin(), Values, []));
        await Assert.ThrowsAsync<ArgumentException>(() => PluginContractChecks.CheckNeverLogsSecretsAsync(new FakePlugin(), Values, [Secret, ""]));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => PluginContractChecks.CheckStopsQuicklyAsync(new FakePlugin(), Values, Timeout.InfiniteTimeSpan));
    }

    [Fact]
    public async Task RecordingContext_WaitsForACall_ButNotForever()
    {
        var context = new RecordingContext(Values);
        var waiting = context.WaitForAsync(calls => calls.Count == 2);
        context.ReportConnected();
        Assert.False(waiting.IsCompleted);
        context.Log("第二個");
        await waiting;

        var error = await Assert.ThrowsAsync<TimeoutException>(() => context.WaitForAsync(calls => calls.Count == 3, ShortLimit));
        Assert.Contains("ReportConnected", error.Message);
    }

    [Fact]
    public void RecordingContext_RemembersTheCheckpoint()
    {
        var context = new RecordingContext(Values, checkpoint: "1");
        Assert.Equal("1", context.LoadCheckpoint());

        context.SaveCheckpoint("2");

        Assert.Equal("2", context.LoadCheckpoint());
        Assert.Equal("2", context.Checkpoint);
        Assert.Equal(["LoadCheckpoint", "SaveCheckpoint 2", "LoadCheckpoint"], context.Calls);
    }

    [Fact]
    public void RecordingContext_StopsRecording_After100000Calls()
    {
        var context = new RecordingContext(Values);

        for (var i = 0; i < 100_001; i++) context.Log("又查了一次");

        Assert.Equal(100_000, context.Calls.Count);
    }

    [Fact]
    public async Task RecordingContext_GivesUpInTime_WhenTheCallsNeverStop()
    {
        var context = new RecordingContext(Values);
        var watch = Stopwatch.StartNew();

        // 每次問夠了沒有的時候都剛好又有新的呼叫。5 秒是給壞掉的版本停下來用的，不然會一直問下去
        var error = await Assert.ThrowsAsync<TimeoutException>(() => context.WaitForAsync(
            _ =>
            {
                context.Log("又查了一次");
                return watch.Elapsed > TimeSpan.FromSeconds(5);
            },
            ShortLimit));

        // 訊息只列最後幾個呼叫，不然有好幾 MB
        Assert.True(error.Message.Length < 1_000, $"訊息有 {error.Message.Length} 個字");
    }

    [Fact]
    public void ReportingTheConnectionTwice_IsAllowed()
    {
        var context = new RecordingContext(Values, checkpoint: "1");
        context.ReportConnected();
        context.CatchUpFinished();
        context.ReportConnected();

        PluginContractChecks.CheckCalls(context);
    }

    [Fact]
    public async Task StopCheck_IsNotHeldUp_ByAPluginThatNeverStopsCalling()
    {
        RecordingContext? recording = null;
        var calls = 0L;
        var plugin = new FakePlugin
        {
            Run = (context, _) =>
            {
                recording = (RecordingContext)context;
                while (!_release.IsSet)
                {
                    context.Log("又查了一次");
                    Interlocked.Increment(ref calls);
                }

                return Task.CompletedTask;
            },
        };

        await Assert.ThrowsAsync<PluginContractException>(() => CheckStopAsync(plugin).WaitAsync(Limit, TestContext.Current.CancellationToken));

        // 插件還在背景跑，但是檢查已經放棄了，不能一直記下去
        var (recorded, called) = (recording!.Calls.Count, Interlocked.Read(ref calls));
        await Task.Delay(ShortLimit, TestContext.Current.CancellationToken);
        Assert.True(Interlocked.Read(ref calls) > called);
        Assert.Equal(recorded, recording.Calls.Count);
    }

    [Fact]
    public async Task StopCheck_IgnoresCalls_ThatComeAfterItGaveUp()
    {
        // 只呼叫幾次，遠遠不到記不下來的數量
        RecordingContext? recording = null;
        var plugin = new FakePlugin
        {
            Run = async (context, _) =>
            {
                recording = (RecordingContext)context;
                FakePlugin.Connect(context);
                await new TaskCompletionSource().Task;
            },
        };
        await Assert.ThrowsAsync<PluginContractException>(() => CheckStopAsync(plugin));
        var recorded = recording!.Calls.Count;

        recording.Log("太晚了");

        Assert.Equal(recorded, recording.Calls.Count);
    }

    [Fact]
    public async Task StopCheck_WaitsForTheCatchUp_AsLongAsItIsTold()
    {
        // 伺服器一直不回應，所以永遠補不完
        var watch = Stopwatch.StartNew();
        var stops = new FakePlugin { Run = (_, ct) => Task.Delay(Timeout.Infinite, ct) };
        await PluginContractChecks.CheckStopsQuicklyAsync(stops, Values, Limit, patience: ShortLimit);

        var ignores = new FakePlugin { Run = (_, _) => new TaskCompletionSource().Task };
        await Assert.ThrowsAsync<PluginContractException>(() => PluginContractChecks.CheckStopsQuicklyAsync(ignores, Values, ShortLimit, patience: ShortLimit));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"花了 {watch.Elapsed}");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => PluginContractChecks.CheckStopsQuicklyAsync(stops, Values, Limit, patience: Timeout.InfiniteTimeSpan));
    }

    // 假的伺服器一被問就有新內容的話，補完漏之後也會一直送，寫得對的插件也會記滿。
    // 剛好停在 Publish 和 SaveCheckpoint 中間，不能說是沒有存
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FullRecording_OfACorrectPlugin_IsAccepted(int extraCalls)
    {
        var context = new RecordingContext(Values, checkpoint: "0");
        context.ReportConnected();
        context.CatchUpFinished();
        for (var i = 0; i < extraCalls; i++) context.Log("連上了");
        for (var i = 1; i <= 60_000; i++)
        {
            context.Publish(FakePlugin.Item($"{i}"));
            context.SaveCheckpoint($"{i}");
        }

        Assert.StartsWith(extraCalls == 0 ? "SaveCheckpoint" : "Publish", context.Calls[^1]);
        Assert.Equal(100_000, context.Calls.Count);
        PluginContractChecks.CheckCalls(context);
    }

    [Fact]
    public async Task SecretCheck_AcceptsAServer_ThatAlwaysHasSomethingNew()
    {
        var runs = 0;
        var plugin = new FakePlugin
        {
            Run = async (context, ct) =>
            {
                Interlocked.Increment(ref runs);
                FakePlugin.Connect(context);
                _ = int.TryParse(context.LoadCheckpoint(), out var last);
                for (var i = last + 1; i <= last + 60_000; i++)
                {
                    context.Publish(FakePlugin.Item($"{i}"));
                    context.SaveCheckpoint($"{i}");
                }

                await Task.Delay(Timeout.Infinite, ct);
            },
        };

        await CheckSecretsAsync(plugin);

        // 記滿了也要執行第二次，接著 checkpoint 的那一次才會補漏
        Assert.Equal(2, runs);
    }

    // Task.Delay 最長只能等 49.7 天，超過的話檢查會變成什麼都沒做
    [Fact]
    public async Task StopCheck_RejectsTimes_ThatAreTooLongToWait()
    {
        var longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        var ignores = new FakePlugin { Run = (_, _) => new TaskCompletionSource().Task };

        foreach (var tooLong in new[] { longest + TimeSpan.FromMilliseconds(1), TimeSpan.MaxValue })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                "patience", () => PluginContractChecks.CheckStopsQuicklyAsync(ignores, Values, ShortLimit, patience: tooLong));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                "limit", () => PluginContractChecks.CheckStopsQuicklyAsync(ignores, Values, tooLong, patience: ShortLimit));
        }

        await PluginContractChecks.CheckStopsQuicklyAsync(new FakePlugin(), Values, longest, patience: longest);
    }

    // 錯誤訊息教人這樣寫，所以這樣寫要過
    [Fact]
    public async Task StopCheck_AcceptsALibraryWithoutATokenThatIsClosed_WhenTheAdviceIsFollowed()
    {
        var plugin = new FakePlugin
        {
            Run = async (context, ct) =>
            {
                FakePlugin.Connect(context);
                try
                {
                    await ReceiveUntilClosedAsync(ct);
                }
                catch (IOException e)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new PluginUnreachableException("斷線了", e);
                }
            },
        };

        await CheckStopAsync(plugin);
    }

    [Fact]
    public void RecordingContext_WithParallelSaves_KeepsTheLastRecordedCheckpoint()
    {
        for (var round = 0; round < 3_000; round++)
        {
            var context = new RecordingContext(Values);
            Parallel.For(0, 64, i => context.SaveCheckpoint($"{i}"));

            Assert.Equal(context.Calls[^1], $"SaveCheckpoint {context.Checkpoint}");
        }
    }

    // 這些條件都可能成立，不能說是錯的
    [Theory]
    [InlineData("password")]
    [InlineData("")] // 沒有必填，使用者可以選空的
    public void Conditions_ThatCanBeTrue_AreAccepted(string value)
    {
        SettingField[] fields =
        [
            new("login", "登入方式", FieldKind.Choice) { Choices = [new("password", "帳號密碼")] },
            new("account", "帳號", FieldKind.Text) { VisibleWhen = new("login", value) },
            new("room", "聊天室", FieldKind.Choice) { LoadsChoices = true },
            new("topic", "主題", FieldKind.Text) { VisibleWhen = new("room", "伺服器才知道有哪些") },
            new("direct", "私訊", FieldKind.Toggle),
            new("sound", "音效", FieldKind.Text) { VisibleWhen = new("direct", "true") },
            new("silent", "靜音", FieldKind.Text) { VisibleWhen = new("direct", "false") },
        ];

        PluginContractChecks.CheckDescription(new FakePlugin { Fields = fields });
    }

    private static readonly SettingField Client = new("client", "程式編號", FieldKind.Text) { IsIdentity = true };

    private static FieldSignIn Login() => new(new Uri("https://login.example.com/authorize"), new Uri("https://login.example.com/token"), ["mail.read"], "client");

    private static readonly Dictionary<string, (Func<PluginContractChecksTests, Task> Check, string Rule)> Violations = new()
    {
        ["Id 有大寫"] = (Description(i => i with { Id = "Demo" }), "Info.Id"),
        ["Id 有路徑"] = (Description(i => i with { Id = "../evil" }), "Info.Id"),
        ["Id 是空的"] = (Description(i => i with { Id = "" }), "Info.Id"),
        ["Id 開頭是 -"] = (Description(i => i with { Id = "-demo" }), "Info.Id"),
        ["Id 結尾有換行"] = (Description(i => i with { Id = "demo\n" }), "Info.Id"),
        ["Id 有 65 個字"] = (Description(i => i with { Id = new string('a', 65) }), "Info.Id"),
        ["代表色是名稱"] = (Description(i => i with { AccentColor = "red" }), "AccentColor"),
        ["代表色只有 3 碼"] = (Description(i => i with { AccentColor = "#FFF" }), "AccentColor"),
        ["圖示是空的"] = (Description(i => i with { Icon = "" }), "Icon"),
        ["圖示是檔名"] = (Description(i => i with { Icon = "icon.svg" }), "Icon"),
        ["圖示超出 24x24"] = (Description(i => i with { Icon = "M0 0h512v512H0z" }), "24"),
        ["欄位 Key 重複"] = (Fields(new("server", "網址", FieldKind.Url), new("server", "伺服器", FieldKind.Text)), "server"),
        ["顯示條件指到不存在的欄位"] = (Fields(new SettingField("token", "Token", FieldKind.Secret) { VisibleWhen = new("login", "token") }), "login"),
        ["顯示條件的值不是選項"] = (Fields(
            new SettingField("login", "登入方式", FieldKind.Choice) { IsRequired = true, Default = "password", Choices = [new("password", "帳號密碼"), new("token", "Token")] },
            new SettingField("token", "Token", FieldKind.Secret) { VisibleWhen = new("login", "Token") }), "「Token」"),
        ["顯示條件的值不是 true 或 false"] = (Fields(
            new SettingField("direct", "私訊", FieldKind.Toggle),
            new SettingField("sound", "音效", FieldKind.Text) { VisibleWhen = new("direct", "True") }), "「True」"),
        ["顯示條件指到密碼欄位"] = (Fields(
            new SettingField("password", "密碼", FieldKind.Secret),
            new SettingField("hint", "提示", FieldKind.Text) { VisibleWhen = new("password", "x") }), "密碼欄位「password」"),
        ["顯示條件是密碼欄位沒有值"] = (Fields(
            new SettingField("password", "密碼", FieldKind.Secret),
            new SettingField("hint", "提示", FieldKind.Text) { VisibleWhen = new("password", "") }), "密碼欄位「password」"),
        ["瀏覽器登入不是密碼欄位"] = (Fields(Client, new SettingField("signIn", "登入", FieldKind.Text) { SignIn = Login() }), "「signIn」"),
        ["瀏覽器登入的網址不是 https"] = (Fields(Client, new SettingField("signIn", "登入", FieldKind.Secret) { SignIn = Login() with { TokenAddress = new("http://login.example.com/token") } }), "https"),
        ["瀏覽器登入沒有程式編號的欄位"] = (Fields(new SettingField("signIn", "登入", FieldKind.Secret) { SignIn = Login() }), "「client」"),
        ["瀏覽器登入的帳號欄位不存在"] = (Fields(Client, new SettingField("signIn", "登入", FieldKind.Secret) { SignIn = Login() with { AccountKey = "who" } }), "「who」"),
        ["瀏覽器登入的程式編號不是身分"] = (Fields(Client with { IsIdentity = false }, new SettingField("signIn", "登入", FieldKind.Secret) { SignIn = Login() }), "IsIdentity"),
        ["主機不是文字欄位"] = (Fields(new SettingField("server", "伺服器", FieldKind.Url) { IsHost = true }), "IsHost"),
        ["建構式一定要參數"] = (_ =>
        {
            PluginContractChecks.CheckDescription(new PluginWithAnOptionalArgument());
            return Task.CompletedTask;
        }, "建構式"),

        ["先存 checkpoint 再送通知"] = (Calls(c =>
        {
            c.SaveCheckpoint("1");
            c.Publish(FakePlugin.Item("1"));
            c.CatchUpFinished();
        }), "SaveCheckpoint"),
        ["送了通知但沒有存 checkpoint"] = (Calls(c =>
        {
            c.Publish(FakePlugin.Item("1"));
            c.CatchUpFinished();
        }), "SaveCheckpoint"),
        ["沒有回報已連上"] = (Run(CheckCallsAsync, (context, _) =>
        {
            context.CatchUpFinished();
            return Task.CompletedTask;
        }), "ReportConnected"),
        ["沒有回報補漏完成"] = (Calls(_ => { }), "CatchUpFinished"),
        ["先回報補漏完成才回報已連上"] = (Run(CheckCallsAsync, (context, _) =>
        {
            context.CatchUpFinished();
            context.ReportConnected();
            return Task.CompletedTask;
        }), "CatchUpFinished"),
        ["第一次連上沒有存位置"] = (Run(CheckFirstCallsAsync, (context, _) =>
        {
            context.ReportConnected();
            context.CatchUpFinished();
            context.Publish(FakePlugin.Item("1"));
            context.SaveCheckpoint("1");
            return Task.CompletedTask;
        }), "第一次"),
        ["一直呼叫，多到記不下來"] = (Calls(c =>
        {
            for (var i = 0; i < 100_000; i++) c.Log("又查了一次");
        }), "100,000"),
        ["記滿了也沒有存過 checkpoint"] = (Calls(c =>
        {
            c.SaveCheckpoint("1");
            c.CatchUpFinished();
            for (var i = 0; i < 100_000; i++) c.Publish(FakePlugin.Item($"{i}"));
        }), "SaveCheckpoint"),
        ["補漏完成之後又補了一則"] = (Calls(c =>
        {
            c.CatchUpFinished();
            c.Publish(FakePlugin.Item("1") with { IsCatchUp = true });
            c.SaveCheckpoint("1");
        }), "CatchUpFinished"),
        ["通知的 Id 是空的"] = (Item(i => i with { Id = " " }), "Id"),
        ["通知的 Id 重複"] = (Calls(c =>
        {
            c.Publish(FakePlugin.Item("1"));
            c.Publish(FakePlugin.Item("1"));
            c.SaveCheckpoint("1");
            c.CatchUpFinished();
        }), "重複"),
        ["通知的網址是 http"] = (Item(i => i with { OpenUri = new Uri("http://example.com/") }), "OpenUri"),
        ["通知的網址是檔案"] = (Item(i => i with { OpenUri = new Uri("file:///c:/x") }), "OpenUri"),
        ["通知的網址不完整"] = (Item(i => i with { OpenUri = new Uri("messages/1", UriKind.Relative) }), "OpenUri"),
        ["通知的網址有帳號"] = (Item(i => i with { OpenUri = new Uri("https://chat.example.com@evil.example/") }), "OpenUri"),
        ["通知沒有網址"] = (Item(i => i with { OpenUri = null! }), "OpenUri"),

        ["不理會取消"] = (Run(CheckStopAsync, async (context, _) =>
        {
            FakePlugin.Connect(context);
            await new TaskCompletionSource().Task;
        }), "取消"),
        ["剛補完時會看取消，等待時不理會"] = (Run(CheckStopAsync, async (context, ct) =>
        {
            FakePlugin.Connect(context);
            await Task.Yield();
            if (!ct.IsCancellationRequested) await new TaskCompletionSource().Task;
        }), "取消"),
        ["卡住執行緒"] = (test => CheckStopAsync(new FakePlugin
        {
            Run = (context, _) =>
            {
                FakePlugin.Connect(context);
                test._release.Wait(CancellationToken.None);
                return Task.CompletedTask;
            },
        }), "取消"),
        ["取消時卡住"] = (test => CheckStopAsync(new FakePlugin
        {
            Run = async (context, ct) =>
            {
                FakePlugin.Connect(context);
                var cancelled = new TaskCompletionSource();
                await using var registration = ct.Register(() =>
                {
                    test._release.Wait(CancellationToken.None);
                    cancelled.SetResult();
                });
                await cancelled.Task;
            },
        }), "取消"),
        ["自己結束"] = (Run(CheckStopAsync, (context, _) =>
        {
            FakePlugin.Connect(context);
            return Task.CompletedTask;
        }), "自己結束"),
        ["還沒取消就丟例外"] = (Run(CheckStopAsync, (_, _) => throw new PluginUnreachableException("連不到")), "例外"),
        ["取消時說成斷線"] = (Run(CheckStopAsync, async (context, ct) =>
        {
            FakePlugin.Connect(context);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (Exception e)
            {
                throw new PluginUnreachableException("斷線了", e);
            }
        }), "PluginUnreachableException"),

        ["關掉連線造成的例外直接往外丟"] = (Run(CheckStopAsync, async (context, ct) =>
        {
            FakePlugin.Connect(context);
            await ReceiveUntilClosedAsync(ct);
        }), "ThrowIfCancellationRequested"),

        ["log 有密碼"] = (Leak(c => c.Log($"登入 {Secret}")), "Log"),
        ["標題有密碼"] = (LeakingItem(i => i with { Title = $"標題 {Secret}" }), "標題"),
        ["內文有密碼"] = (LeakingItem(i => i with { Body = $"內文 {Secret}" }), "內文"),
        ["網址有密碼"] = (LeakingItem(i => i with { OpenUri = new Uri($"https://example.com/?t={Uri.EscapeDataString(Secret)}") }), "OpenUri"),
        ["通知的 Id 有密碼"] = (LeakingItem(i => i with { Id = Secret }), "Id"),
        ["完整內文有密碼"] = (LeakingItem(i => i with { Content = new($"登入用 {Secret}", ContentFormat.PlainText) }), "完整內文"),
        ["附件檔名有密碼"] = (LeakingItem(i => i with { Content = new("內文", ContentFormat.PlainText) { Attachments = [new(Secret, 1)] } }), "附件"),
        ["完整內文是 null"] = (Item(i => i with { Content = new(null!, ContentFormat.PlainText) }), "Content"),
        ["附件清單是 null"] = (Item(i => i with { Content = new("內文", ContentFormat.PlainText) { Attachments = null! } }), "Content"),
        ["附件裡有 null"] = (Item(i => i with { Content = new("內文", ContentFormat.PlainText) { Attachments = [null!] } }), "Content"),
        ["log 寫了完整內文"] = (Calls(c =>
        {
            c.Publish(FakePlugin.Item("1") with { Content = new("明天早上十點在三樓會議室開季度檢討會議，請準時", ContentFormat.PlainText) });
            c.SaveCheckpoint("1");
            c.Log("收到：明天早上十點在三樓會議室開季度檢討會議，請準時");
            c.CatchUpFinished();
        }), "Log"),
        ["log 寫了附件檔名"] = (Calls(c =>
        {
            c.Publish(FakePlugin.Item("1") with { Content = new("內文", ContentFormat.PlainText) { Attachments = [new("報價單.pdf", 1)] } });
            c.SaveCheckpoint("1");
            c.Log("附件 報價單.pdf");
            c.CatchUpFinished();
        }), "Log"),
        ["種類有密碼"] = (LeakingItem(i => i with { Kind = new("則", Secret) }), "Kind"),
        ["已讀的 Id 有密碼"] = (Leak(c => c.MarkRead(Secret)), "MarkRead"),
        ["刪掉的 Id 有密碼"] = (Leak(c => c.MarkDeleted(Secret)), "MarkDeleted"),
        ["checkpoint 有密碼"] = (Leak(c => c.SaveCheckpoint($"{Secret}:1")), "SaveCheckpoint"),
        ["第二次執行才寫出密碼"] = (Leak(c =>
        {
            // 定時查詢的插件第一次只記位置，有了 checkpoint 才會送東西
            if (c.LoadCheckpoint() is null) c.SaveCheckpoint("1");
            else c.Log(Secret);
        }), "Log"),
        ["例外訊息有密碼"] = (Run(CheckSecretsAsync, (_, _) => throw new PluginSignInException($"{Secret} 不對")), "RunAsync"),
        ["內層例外有密碼"] = (Run(CheckSecretsAsync, (_, _) => throw new PluginSignInException("密碼不對", new IOException(Secret))), "RunAsync"),
        ["測試連線的例外有密碼"] = (_ => CheckSecretsAsync(new FakePlugin { Test = () => throw new PluginSignInException(Secret) }), "TestConnectionAsync"),
        ["載入選項的例外有密碼"] = (_ => CheckSecretsAsync(new FakePlugin { Load = () => throw new PluginSignInException(Secret) }), "LoadChoicesAsync"),
        ["選項有密碼"] = (_ => CheckSecretsAsync(new FakePlugin { Load = () => [new("a", Secret)] }), "LoadChoicesAsync"),
        ["一直呼叫，檢查不完有沒有密碼"] = (Run(CheckSecretsAsync, async (context, ct) =>
        {
            await Task.Yield();
            while (!ct.IsCancellationRequested) context.Log("又查了一次");
        }), "100,000"),
        ["選項清單是 null"] = (_ => CheckSecretsAsync(new FakePlugin { Load = () => null! }), "LoadChoicesAsync"),
        ["選項裡有 null"] = (_ => CheckSecretsAsync(new FakePlugin { Load = () => [new("a", "聊天室 A"), null!] }), "LoadChoicesAsync"),
        ["選項沒有名稱"] = (_ => CheckSecretsAsync(new FakePlugin { Load = () => [new("a", null!)] }), "LoadChoicesAsync"),
    };

    private static Func<PluginContractChecksTests, Task> Description(Func<PluginInfo, PluginInfo> change) => _ =>
    {
        PluginContractChecks.CheckDescription(new FakePlugin { Info = change(FakePlugin.GoodInfo) });
        return Task.CompletedTask;
    };

    private static Func<PluginContractChecksTests, Task> Fields(params SettingField[] fields) => _ =>
    {
        PluginContractChecks.CheckDescription(new FakePlugin { Fields = fields });
        return Task.CompletedTask;
    };

    private static Func<PluginContractChecksTests, Task> Run(Func<FakePlugin, Task> check, Func<IPluginContext, CancellationToken, Task> run) =>
        _ => check(new FakePlugin { Run = run });

    // 連上之後做這些事
    private static Func<PluginContractChecksTests, Task> Calls(Action<IPluginContext> afterConnecting) => Run(CheckCallsAsync, (context, _) =>
    {
        context.ReportConnected();
        afterConnecting(context);
        return Task.CompletedTask;
    });

    private static Func<PluginContractChecksTests, Task> Item(Func<NotificationItem, NotificationItem> change) => Calls(c =>
    {
        c.Publish(change(FakePlugin.Item("1")));
        c.SaveCheckpoint("1");
        c.CatchUpFinished();
    });

    private static Func<PluginContractChecksTests, Task> Leak(Action<IPluginContext> leak) => Run(CheckSecretsAsync, async (context, ct) =>
    {
        leak(context);
        FakePlugin.Connect(context);
        await Task.Delay(Timeout.Infinite, ct);
    });

    private static Func<PluginContractChecksTests, Task> LeakingItem(Func<NotificationItem, NotificationItem> change) =>
        Leak(c => c.Publish(change(FakePlugin.Item("1"))));

    // 以前連上過
    private static Task CheckCallsAsync(FakePlugin plugin) => CheckCallsAsync(plugin, checkpoint: "0");

    private static Task CheckFirstCallsAsync(FakePlugin plugin) => CheckCallsAsync(plugin, checkpoint: null);

    private static async Task CheckCallsAsync(FakePlugin plugin, string? checkpoint)
    {
        var context = new RecordingContext(Values, checkpoint);
        await plugin.RunAsync(context, CancellationToken.None);
        PluginContractChecks.CheckCalls(context);
    }

    private static Task CheckStopAsync(FakePlugin plugin) => PluginContractChecks.CheckStopsQuicklyAsync(plugin, Values, ShortLimit);

    private static Task CheckSecretsAsync(FakePlugin plugin) => PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, [Secret]);

    private static async Task<RecordingContext> RecordAsync(INotifierPlugin plugin, FieldValues values)
    {
        var context = new RecordingContext(values);
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);
        await context.WaitForAsync(calls => calls.Contains("CatchUpFinished"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        return context;
    }

    // 不收 token 的函式庫只能從外面關掉連線，正在收的那一個呼叫會丟 IOException
    private static async Task ReceiveUntilClosedAsync(CancellationToken ct)
    {
        var received = new TaskCompletionSource();
        await using var closing = ct.Register(() => received.TrySetException(new IOException("連線關掉了")));
        await received.Task;
    }

    // 完全遵守約定的插件，測試再改壞一個地方
    private class FakePlugin : INotifierPlugin
    {
        public static readonly PluginInfo GoodInfo = new(
            "fake", "假插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v16H4z", "#336699");

        public PluginInfo Info { get; init; } = GoodInfo;

        public IReadOnlyList<SettingField> Fields { get; init; } =
        [
            new("password", "密碼", FieldKind.Secret),
            new("rooms", "聊天室", FieldKind.MultiChoice) { LoadsChoices = true },
        ];

        public Func<IPluginContext, CancellationToken, Task> Run { get; init; } = async (context, ct) =>
        {
            Connect(context);
            await Task.Delay(Timeout.Infinite, ct);
        };

        public Action Test { get; init; } = () => { };

        public Func<IReadOnlyList<FieldChoice>> Load { get; init; } = () => [new("a", "聊天室 A")];

        public Task TestConnectionAsync(FieldValues values, CancellationToken ct)
        {
            Test();
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) => Task.FromResult(Load());

        public Task RunAsync(IPluginContext context, CancellationToken ct) => Run(context, ct);

        // 每次連上補一則沒有送過的
        public static void Connect(IPluginContext context)
        {
            _ = int.TryParse(context.LoadCheckpoint(), out var last);
            var next = $"{last + 1}";
            context.ReportConnected();
            context.Publish(Item(next) with { IsCatchUp = true });
            context.SaveCheckpoint(next);
            context.CatchUpFinished();
        }

        public static NotificationItem Item(string id) =>
            new(id, "標題", "內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/"), new NotificationKind("封", "新信"), IsCatchUp: false);
    }

    // 參數有預設值，所以寫 new() 沒有問題，但是主程式建立不了
    private sealed class PluginWithAnOptionalArgument : FakePlugin
    {
        public PluginWithAnOptionalArgument(TimeProvider? time = null) => Time = time;

        public TimeProvider? Time { get; }
    }
}
