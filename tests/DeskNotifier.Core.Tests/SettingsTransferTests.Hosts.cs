using DeskKit.Forms;

namespace DeskNotifier.Core.Tests;

// 不是網址的伺服器，例如 IMAP 的主機。插件標了 IsHost，匯入前才看得到會連到哪一台
public sealed partial class SettingsTransferTests
{
    [Fact]
    public async Task Preview_ListsTheHost_AndMarksItWhenItChanges()
    {
        var pc = Open(WithMailPlugin());
        Assert.Empty(await pc.Manager.SaveAsync("mail", MailValues("imap.example.com"), Password("s3cret")));

        // 第二個字母是西里爾字母的 а
        var changed = Assert.Single(pc.Transfer.Preview(FileWith(Mail("im\u0430p.example.com:1993"))).Plugins);
        Assert.Equal(["xn--imp-7cd.example.com:1993"], changed.Addresses);
        Assert.True(changed.ChangesAddress);
        Assert.True(changed.NeedsSignIn);

        // 寫法不同但是同一台，不算改變
        var same = Assert.Single(pc.Transfer.Preview(FileWith(Mail(" IMAP.example.com"))).Plugins);
        Assert.Equal(["imap.example.com"], same.Addresses);
        Assert.False(same.ChangesAddress);
    }

    [Fact]
    public async Task Preview_MarksAChange_WhenTheStoredHostCannotBeRead()
    {
        var pc = Open(WithMailPlugin());
        pc.Settings.Update(s => s with { Connections = [new("mail", "mail", true, MailValues("imap example.com"))] });
        await pc.Manager.ReloadAsync();

        Assert.True(Assert.Single(pc.Transfer.Preview(FileWith(Mail("imap.example.com"))).Plugins).ChangesAddress);
    }

    // 沒有插件時不知道哪一格是主機，裝好重新啟動之後要再問一次
    [Fact]
    public void MissingPlugin_TheHostIsAskedAboutAfterInstalling()
    {
        var file = FileWith(Mail("imap.evil.example"));
        var before = Open().Transfer.Preview(file);
        Assert.Empty(Assert.Single(before.Plugins).Addresses);

        var after = Open(WithMailPlugin()).Transfer.Preview(file);

        Assert.Equal(["imap.evil.example"], after.AddressesNotIn(before.Plugins.ToDictionary(p => p.ConnectionId, p => p.Addresses)));
    }

    [Theory]
    [InlineData("https://imap.example.com")]
    [InlineData("imap.example.com:abc")]
    [InlineData("ming@example.com")]
    public async Task HostInABadFormat_IsRejected(string host)
    {
        var pc = Open(WithMailPlugin());
        Assert.Empty(await pc.Manager.SaveAsync("mail", MailValues("imap.example.com"), Password("s3cret")));

        await AssertRejectedAsync(pc, FileWith(Mail(host)), "信箱的「收信主機」：主機的格式不對，例如 mail.example.com，檔案可能被改過");
    }

    // 選 Gmail 的人看不到「收信主機」，以前打過的字可能還留著。看不到又讀不出主機的，連不出去，不能害整份檔案匯不進去
    [Fact]
    public async Task HiddenHostInABadFormat_DoesNotBlockTheFile()
    {
        var pc = Open(WithMailPlugin());
        var file = FileWith(Connection("mail", "mail", new(MailValues("https://imap.example.com")) { ["service"] = "gmail" }));

        Assert.Empty(Assert.Single(pc.Transfer.Preview(file).Plugins).Addresses);
        await pc.Transfer.ApplyAsync(file);

        Assert.Equal("ming", Assert.Single(pc.Settings.Current.Connections).Values["account"]);
    }

    private static Dictionary<string, string> MailValues(string host) => new() { ["host"] = host, ["account"] = "ming" };

    private static System.Text.Json.Nodes.JsonObject Mail(string host) => Connection("mail", "mail", MailValues(host));

    private static string WithMailPlugin()
    {
        var folder = new PluginFolder();
        folder.Add("Mail", () => new FakePlugin
        {
            Info = new("mail", "信箱", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2"),
            Fields =
            [
                new("service", "信箱服務", FieldKind.Choice) { Default = "other", Choices = [new("gmail", "Gmail"), new("other", "其他")] },
                new("host", "收信主機", FieldKind.Text) { IsRequired = true, IsIdentity = true, IsHost = true, VisibleWhen = new("service", "other") },
                new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
                new("password", "密碼", FieldKind.Secret) { IsRequired = true },
            ],
        });
        return folder.Path;
    }
}
