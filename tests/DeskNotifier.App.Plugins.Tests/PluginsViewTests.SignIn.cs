using System.Net;
using DeskKit.Core.SignIn;
using DeskKit.Forms;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

// 「用瀏覽器登入」的欄位
public sealed partial class PluginsViewTests
{
    private static readonly SettingField[] SignInFields =
    [
        new("client", "程式編號", FieldKind.Text) { IsRequired = true, IsIdentity = true, Steps = ["到 example.com 註冊。", "把編號貼到這裡。"] },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("signIn", "範例帳號", FieldKind.Secret)
        {
            IsRequired = true, SignIn = new(new Uri("https://login.example.com/authorize"), new Uri("https://login.example.com/token"), ["mail.read"], "client") { AccountKey = "account" },
        },
    ];

    [Fact]
    public Task SignIn_OpensTheBrowser_AndCanBeCancelled() => HeadlessApp.RunAsync(async () =>
    {
        var opened = new System.Collections.Concurrent.ConcurrentQueue<Uri>();
        _openBrowser = opened.Enqueue;
        var folder = new PluginFolder();
        folder.Add("Fake", () => new FakePlugin { Fields = SignInFields });
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Contains("到 example.com 註冊。", Texts(page));

        // 沒有程式編號就不能登入，不要打開瀏覽器
        Click(window, ButtonWith(page, "用瀏覽器登入"));
        await HeadlessApp.Until(() => Texts(page).Contains("請先填「程式編號」"), "沒有說要先填程式編號");
        Assert.Empty(opened);

        Type(window, Input<Avalonia.Controls.TextBox>(page, "程式編號（必填）"), "client-1");
        Type(window, Input<Avalonia.Controls.TextBox>(page, "帳號（必填）"), "ming@example.com");
        Click(window, ButtonWith(page, "用瀏覽器登入"));
        await HeadlessApp.Until(() => Texts(page).Contains("等你在瀏覽器登入…"), "沒有說在等登入");
        HeadlessApp.SaveLook(window, "plugins-sign-in.png");
        Assert.StartsWith("https://login.example.com/authorize?response_type=code&client_id=client-1", Assert.Single(opened).AbsoluteUri);

        Click(window, ButtonWith(page, "取消"));
        await HeadlessApp.Until(() => HasButton(page, "用瀏覽器登入"), "取消之後沒有回到原本的樣子");

        // 在網頁按了不同意。回到主程式等著的 port，不會連到外面
        Click(window, ButtonWith(page, "用瀏覽器登入"));
        await HeadlessApp.Until(() => opened.Count == 2, "沒有再打開一次");
        var query = System.Web.HttpUtility.ParseQueryString(opened.Last().Query);
        using var browser = new HttpClient();
        await browser.GetAsync($"{query["redirect_uri"]}?error=access_denied&state={query["state"]}", TestContext.Current.CancellationToken);
        await HeadlessApp.Until(() => Texts(page).Contains("沒有同意登入"), "沒有說是不同意");

        Click(window, ButtonWith(page, "測試連線"));
        await HeadlessApp.Until(() => Texts(page).Contains("範例帳號：還沒登入"), "沒有說還沒登入");
    });

    [Fact]
    public Task SignIn_ThenSaving_RunsThePlugin_UntilAccessIsRevoked() => HeadlessApp.RunAsync(async () =>
    {
        var site = new TokenSite();
        _signIn = service => new BrowserSignIn(service, "Desk Notifier", _time, site);

        // 使用者在網頁上按了同意，瀏覽器回到主程式等著的 port
        _openBrowser = address => _ = Task.Run(async () =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(address.Query);
            using var browser = new HttpClient();
            await browser.GetAsync($"{query["redirect_uri"]}?code=code-1&state={query["state"]}");
        });
        var plugin = new FakePlugin { Fields = SignInFields };
        var folder = new PluginFolder();
        folder.Add("Fake", () => plugin);
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<Avalonia.Controls.TextBox>(page, "程式編號（必填）"), "client-1");
        Type(window, Input<Avalonia.Controls.TextBox>(page, "帳號（必填）"), "ming@example.com");

        Click(window, ButtonWith(page, "用瀏覽器登入"));
        await HeadlessApp.Until(() => Texts(page).Contains("已登入"), "登入完沒有說已登入");
        Click(window, ButtonWith(page, "儲存並啟用"));
        await HeadlessApp.Until(() => plugin.Runs == 1, "插件沒有執行");

        var run = await plugin.NextRunAsync();
        Assert.Equal("access-1", run.Context.Values.Secret("signIn"));
        Assert.Contains("refresh-1", _secrets.Names.Select(_secrets.Read));
        await HeadlessApp.Until(() => HasButton(page, "重新登入") && Texts(page).Contains("已登入"), "存好之後沒有說已登入");

        // 使用者在那個服務收回權限。上面說要重新登入，下面不能還寫著已登入
        site.IsRevoked = true;
        await HeadlessApp.Until(() =>
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            return Texts(page) is var texts && texts.Contains("需要重新登入") && texts.Contains("登入失效了");
        }, "收回權限之後沒有說要重新登入");
        await HeadlessApp.Until(() => HasButton(page, "用瀏覽器登入") && !Texts(page).Contains("已登入"), "登入失效了還說已登入");
    });

    private sealed class TokenSite : HttpMessageHandler
    {
        public bool IsRevoked { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(IsRevoked
            ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"invalid_grant"}""") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"token_type":"Bearer","access_token":"access-1","refresh_token":"refresh-1","expires_in":3600}""") });

        // 每次登入的物件都會 Dispose 它，這裡要重複用
        protected override void Dispose(bool disposing)
        {
        }
    }
}
