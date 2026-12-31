using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

public class DemoPluginTests
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly WaitingTimeProvider _time = new();

    [Fact]
    public void Description_IsWhatTheProgramExpects()
    {
        // 主程式建立插件時不給參數
        var info = new DemoPlugin().Info;

        Assert.Equal(("demo", "示範插件"), (info.Id, info.Name));
        Assert.Equal(new Version(1, 9, 0), info.MinimumHostVersion);
    }

    // 送圖片要主程式 1.9.0 以上
    [Fact]
    public async Task Items_HaveTheWholeContent_AndSomeAttachmentsAndImages()
    {
        var context = await RunAsync("burst");

        Assert.All(context.Items, item =>
        {
            var content = Assert.IsType<MessageContent>(item.Content);
            Assert.Equal(ContentFormat.Markdown, content.Format);
            Assert.StartsWith(item.Body, content.Text);
            Assert.Contains("https://demo.example.com/help", content.Text);
        });
        Assert.Contains(context.Items, item => item.Content!.Attachments.Count == 2);
        Assert.Contains(context.Items, item => item.Content!.Attachments.Count == 0);

        var withImage = context.Items.First(item => item.Content!.Media.Count > 0).Content!;
        var image = Assert.Single(withImage.Media);
        Assert.Contains($"]({image.Address})", withImage.Text, StringComparison.Ordinal);

        // 送出去的每一個檔案都下載得到
        var plugin = new DemoPlugin();
        foreach (var reference in withImage.Attachments.Select(a => a.Reference).Append(image.Reference))
        {
            using var file = new MemoryStream();
            Assert.True(await plugin.LoadFileAsync(reference!, context.Values, file, TestContext.Current.CancellationToken));
            Assert.True(file.Length > 0);
            if (reference == image.Reference) Assert.NotNull(DeskNotifier.PluginHost.ImageDecoder.Decode(file.ToArray()));
        }

        Assert.False(await plugin.LoadFileAsync("沒有這個", context.Values, Stream.Null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Fields_CoverEveryKind()
    {
        var fields = new DemoPlugin().Fields;

        Assert.Equal(["server", "login", "account", "password", "token", "direct", "channels", "scenario"], fields.Select(f => f.Key));
        Assert.Equal(Enum.GetValues<FieldKind>().Order(), fields.Select(f => f.Kind).Distinct().Order());
        Assert.Equal(["account"], fields.Where(f => f.IsIdentity).Select(f => f.Key));
    }

    [Fact]
    public void DefaultValues_PassTheRules_ExceptAccountAndPassword()
    {
        var fields = new DemoPlugin().Fields;
        var values = fields.ToDictionary(f => f.Key, f => f.Default);

        Assert.Equal(["account", "password"], FormRules.Check(fields, values, _ => false).Select(p => p.FieldKey));

        // 改用 token 登入，就換成要填 token
        values["login"] = "token";
        Assert.Equal(["token"], FormRules.Check(fields, values, _ => false).Select(p => p.FieldKey));
        Assert.Empty(FormRules.Check(fields, values, _ => true));
    }

    [Fact]
    public async Task Channels_AreLoaded()
    {
        var plugin = new DemoPlugin();
        var field = Assert.Single(plugin.Fields, f => f.LoadsChoices);

        var choices = await plugin.LoadChoicesAsync(field.Key, Values("normal"), TestContext.Current.CancellationToken);

        Assert.Equal("channels", field.Key);
        Assert.Equal(3, choices.Select(c => c.Value).Distinct().Count());
        await Assert.ThrowsAsync<ArgumentException>(() => plugin.LoadChoicesAsync("server", Values("normal"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Normal_SendsOneItem_Every20Seconds()
    {
        var context = await RunAsync("normal", liveRounds: 2);

        Assert.All(_time.Waits, wait => Assert.Equal(TimeSpan.FromSeconds(20), wait));
        Assert.Equal(2, context.Items.Count);
        Assert.All(context.Items, item => Assert.False(item.IsCatchUp));
        Assert.Equal(["CatchUpFinished", "Publish", "SaveCheckpoint", "Publish", "SaveCheckpoint"], Names(context).SkipWhile(c => c != "CatchUpFinished"));
    }

    [Fact]
    public async Task Burst_Sends5ItemsAtOnce()
    {
        var context = await RunAsync("burst");

        Assert.Equal(5, context.Items.Count);
        Assert.All(context.Items, item => Assert.False(item.IsCatchUp));
        Assert.Equal([.. Enumerable.Repeat("Publish", 5), "SaveCheckpoint"], Names(context).SkipWhile(c => c != "CatchUpFinished").Skip(1));
    }

    [Fact]
    public async Task CatchUp_PublishesBeforeFinishing()
    {
        var context = await RunAsync("catch-up", liveRounds: 1);

        var missed = Names(context).TakeWhile(c => c != "CatchUpFinished").Count(c => c == "Publish");
        Assert.Equal(7, missed);
        Assert.Equal([("新信", 5), ("私訊", 2)], context.Items.Take(7).GroupBy(i => i.Kind.Name).Select(g => (g.Key, g.Count())));

        // 補完之後和 normal 一樣，所以第 8 則是即時的
        Assert.Equal([true, true, true, true, true, true, true, false], context.Items.Select(i => i.IsCatchUp));
    }

    [Fact]
    public async Task CatchUp_ComesWithEveryConnection_AndNewIds()
    {
        var first = await RunAsync("catch-up");
        var second = await RunAsync("catch-up", context: new RecordingContext(Values("catch-up"), first.Checkpoint));

        // 主程式記得收過的 Id。再用一樣的 Id，第二次就什麼都不會跳
        Assert.Equal(14, first.Items.Concat(second.Items).Select(i => i.Id).Distinct().Count());
        PluginContractChecks.CheckCalls(first);
        PluginContractChecks.CheckCalls(second);
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("burst")]
    public async Task CatchUpFinished_IsCalled_EvenWithNothingMissed(string scenario)
    {
        var context = await RunAsync(scenario, context: new RecordingContext(Values(scenario), checkpoint: "3"));

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "CatchUpFinished"], context.Calls.Take(3));
    }

    // 剛設定好就關機的話，重開之後才知道從哪裡開始補
    [Theory]
    [InlineData("normal", null)]
    [InlineData("burst", null)]
    [InlineData("normal", "看不懂")]
    public async Task Position_IsSaved_OnTheFirstConnection(string scenario, string? checkpoint)
    {
        var context = await RunAsync(scenario, context: new RecordingContext(Values(scenario), checkpoint));

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "SaveCheckpoint 0", "CatchUpFinished"], context.Calls.Take(4));
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("burst")]
    [InlineData("catch-up")]
    public async Task Checkpoint_IsSavedAfterPublishing(string scenario)
    {
        var context = await RunAsync(
            scenario, liveRounds: scenario == "burst" ? 0 : 1, context: new RecordingContext(Values(scenario), checkpoint: "3"));

        var calls = Names(context).ToList();
        Assert.True(calls.LastIndexOf("Publish") < calls.LastIndexOf("SaveCheckpoint"));
        Assert.DoesNotContain("SaveCheckpoint", calls.TakeWhile(c => c != "Publish"));
    }

    [Fact]
    public async Task Checkpoint_ThatMakesNoSense_StartsOver()
    {
        var context = await RunAsync("burst", context: new RecordingContext(Values("burst"), checkpoint: "看不懂"));

        Assert.Equal(5, context.Items.Count);
    }

    [Theory]
    [InlineData("unreachable", typeof(PluginUnreachableException), "連不到主機，請確認有沒有連上公司網路或 VPN")]
    [InlineData("sign-in", typeof(PluginSignInException), "帳號或密碼錯誤")]
    [InlineData("crash", typeof(InvalidOperationException), "示範插件故意出錯")]
    public async Task FailingScenarios_ThrowTheRightException(string scenario, Type exception, string message)
    {
        var plugin = new DemoPlugin(_time);
        var context = new RecordingContext(Values(scenario));
        var ct = TestContext.Current.CancellationToken;

        var errors = new[]
        {
            await Record.ExceptionAsync(() => plugin.RunAsync(context, ct)),
            await Record.ExceptionAsync(() => plugin.TestConnectionAsync(context.Values, ct)),
            await Record.ExceptionAsync(() => plugin.LoadChoicesAsync("channels", context.Values, ct)),
        };

        Assert.All(errors, e => Assert.IsType(exception, e));
        Assert.All(errors, e => Assert.Equal(message, e!.Message));
        Assert.DoesNotContain("ReportConnected", context.Calls);
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("burst")]
    [InlineData("catch-up")]
    public async Task TestConnection_Succeeds_InTheOtherScenarios(string scenario) =>
        await new DemoPlugin(_time).TestConnectionAsync(Values(scenario), TestContext.Current.CancellationToken);

    private static FieldValues Values(string scenario) =>
        new(new DemoPlugin().Fields.ToDictionary(f => f.Key, f => f.Key == "scenario" ? scenario : f.Default), _ => "fake-password");

    private static IEnumerable<string> Names(RecordingContext context) => context.Calls.Select(c => c.Split(' ')[0]);

    // 補漏完之後再送 liveRounds 次，然後停掉
    private async Task<RecordingContext> RunAsync(string scenario, int liveRounds = 0, RecordingContext? context = null)
    {
        context ??= new RecordingContext(Values(scenario));
        using var stop = new CancellationTokenSource();

        // 示範插件不連線，所以到第一次要等的時候才會返回，這時候該補的都送完了
        var run = new DemoPlugin(_time).RunAsync(context, stop.Token);
        for (var round = 0; round < liveRounds; round++)
        {
            await _time.WhenWaitingAsync();
            _time.Advance(TimeSpan.FromSeconds(20));
        }

        if (liveRounds > 0) await _time.WhenWaitingAsync();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
        return context;
    }
}
