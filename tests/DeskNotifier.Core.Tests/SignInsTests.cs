using System.Net;
using DeskKit.Core.Secrets;
using DeskKit.Core.SignIn;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

/// <summary>插件的密碼是在瀏覽器登入拿到的：主程式保管長期的登入資料，插件只拿得到短期的通行碼。</summary>
public sealed class SignInsTests : IAsyncDisposable
{
    private const string Key = "signIn";

    private static readonly SettingField[] Fields =
    [
        new("client", "程式編號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new(Key, "範例帳號", FieldKind.Secret)
        {
            IsRequired = true,
            SignIn = new(new Uri("https://login.example.com/authorize"), new Uri("https://login.example.com/token"), ["mail.read", "offline_access"], "client") { AccountKey = "account" },
        },
        new("folders", "資料夾", FieldKind.MultiChoice) { LoadsChoices = true },
    ];

    private static readonly Dictionary<string, string> Values = new() { ["client"] = " client-1 ", ["account"] = " ming@example.com " };

    private static readonly Dictionary<string, string> Nothing = [];

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero));
    private readonly TestSecretStore _secrets = new();
    private readonly FakePlugin _plugin = new() { Fields = Fields };
    private readonly FakeSite _site = new();
    private readonly RequestTime _requests;
    private readonly NotificationCenter _center;
    private readonly PluginManager _manager;

    public SignInsTests()
    {
        _requests = new RequestTime(_time);
        var store = new NotificationStore(Path.Combine(_data.FullName, "notifications.dat"), new MemorySecretStore(), _time, NotificationStoreTests.RunNow);
        _center = new NotificationCenter(store, new FakeToastService(), _time);
        var settings = new JsonStore<AppSettings>(Path.Combine(_data.FullName, "settings.json"), AppSettings.Default);
        _manager = new PluginManager(
            settings, _secrets, _center, new FileLog(Path.Combine(_data.FullName, "logs"), _time), _data.FullName, _time, new InProcessPluginLauncher(),
            service => new BrowserSignIn(service, "Desk Notifier", _requests, _site));
        var folder = new PluginFolder();
        folder.Add("Fake", () => _plugin);
        _manager.LoadAll(PluginFolder.Candidates(folder.Path));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PluginEntry Entry => _manager.Plugins.Single();

    private string? Stored => _secrets.Names.SingleOrDefault(n => n.Contains(Key, StringComparison.Ordinal)) is { } name ? _secrets.Read(name) : null;

    public async ValueTask DisposeAsync()
    {
        await _manager.DisposeAsync();
        _center.Dispose();
        FileRetry.WhenNobodyHoldsTheFile(() => _data.Delete(recursive: true));
    }

    [Fact]
    public async Task SigningIn_ThenSaving_GivesThePluginOnlyTheAccessToken()
    {
        Uri? opened = null;
        var login = await _manager.SignInAsync("fake", Key, Values, address => _site.LogIn(opened = address), Ct);

        Assert.Equal("refresh-1", login);
        Assert.Contains("client_id=client-1&", opened!.Query);
        Assert.Contains("login_hint=ming%40example.com", opened.Query);
        Assert.Null(Stored);

        // 還沒存就可以測試，剛拿到的通行碼還能用，不用再問一次
        string? seen = null;
        _plugin.Test = (values, _) =>
        {
            seen = values.Secret(Key);
            return Task.CompletedTask;
        };
        Assert.Null(await _manager.TestAsync("fake", Values, new Dictionary<string, string> { [Key] = login }, Ct));
        Assert.Equal("access-1", seen);
        Assert.Equal(1, _site.Asked);

        await SaveAndStartAsync(login);
        var run = await _plugin.NextRunAsync();
        Assert.Equal("access-1", run.Context.Values.Secret(Key));
        Assert.Equal("refresh-1", Stored);
        AssertNothingLeaks();
    }

    [Fact]
    public async Task AfterRestarting_UsesTheSavedLogin()
    {
        await SaveAndStartAsync("refresh-0");

        var run = await _plugin.NextRunAsync();

        Assert.Equal("access-1", run.Context.Values.Secret(Key));
        Assert.Equal("refresh-1", Stored);
        Assert.Equal("refresh-0", _site.LastLogin);
    }

    // 插件之後重新登入主機時，讀到的要是新的，而且不能因為換新就斷線重連
    [Fact]
    public async Task WhileRunning_TheAccessTokenIsReplacedBeforeItExpires()
    {
        await SaveAndStartAsync("refresh-0");
        var run = await _plugin.NextRunAsync();
        run.Context.ReportConnected();

        await AdvanceAsync(TimeSpan.FromMinutes(50));
        Assert.Equal("access-1", run.Context.Values.Secret(Key));

        await AdvanceUntilAsync(() => run.Context.Values.Secret(Key) == "access-2");
        Assert.True(_time.GetUtcNow() < _site.FirstExpiresAt);
        await Eventually.Until(() => Stored == "refresh-2");

        await AdvanceUntilAsync(() => run.Context.Values.Secret(Key) == "access-3");
        Assert.Equal(1, _plugin.Runs);
        Assert.Equal(PluginCondition.Ok, Entry.State.Condition);
        AssertNothingLeaks();
    }

    // 有的服務換過一次之後，舊的登入資料就不能用了。開著一整天，每次都要用最新的那一份去換，也要存起來
    [Fact]
    public async Task RunningAllDay_AlwaysUsesTheNewestLogin()
    {
        await SaveAndStartAsync("refresh-0");
        var run = await _plugin.NextRunAsync();
        run.Context.ReportConnected();

        for (var number = 2; number <= 10; number++)
        {
            await AdvanceUntilAsync(() => run.Context.Values.Secret(Key) == $"access-{number}");
            Assert.Equal($"refresh-{number - 1}", _site.LastLogin);
            await Eventually.Until(() => Stored == $"refresh-{number}");
        }

        Assert.Equal(1, _plugin.Runs);
    }

    // 通行碼過期之後插件登入會失敗，主機說的是「帳密不對」。這時候是網路的問題，不能叫使用者重新登入
    [Fact]
    public async Task OfflineWhenItShouldBeReplaced_KeepsTrying_ThenCountsAsUnreachable()
    {
        await SaveAndStartAsync("refresh-0");
        var run = await _plugin.NextRunAsync();
        run.Context.ReportConnected();
        _site.Reply = () => throw new HttpRequestException("沒有網路");

        await AdvanceUntilAsync(() => _site.Asked >= 3);
        Assert.False(run.Token.IsCancellationRequested);
        Assert.Equal(PluginCondition.Ok, Entry.State.Condition);

        await AdvanceUntilAsync(() => Entry.State.Condition == PluginCondition.Unreachable);
        Assert.True(run.Token.IsCancellationRequested);
        Assert.Contains("連不到登入的網站", Entry.State.Reason);

        _site.Reply = null;
        await AdvanceUntilAsync(() => _plugin.Runs == 2);
        Assert.StartsWith("access-", (await _plugin.NextRunAsync()).Context.Values.Secret(Key));
    }

    [Fact]
    public async Task OfflineAtTheStart_IsUnreachable_ThenRecovers()
    {
        _site.Reply = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await SaveAndStartAsync("refresh-0");

        await Eventually.Until(() => Entry.State.Condition == PluginCondition.Unreachable);
        Assert.Equal(0, _plugin.Runs);

        _site.Reply = null;
        await AdvanceUntilAsync(() => _plugin.Runs == 1);
        Assert.Equal("refresh-0", _site.LastLogin);
    }

    [Fact]
    public async Task RevokedLogin_NeedsSigningInAgain()
    {
        await SaveAndStartAsync("refresh-0");
        var run = await _plugin.NextRunAsync();
        run.Context.ReportConnected();
        _site.Reply = () => FakeSite.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"for ming@example.com"}""");

        await AdvanceUntilAsync(() => Entry.State.Condition == PluginCondition.SignInNeeded);

        Assert.Equal("登入失效了", Entry.State.Reason);
        Assert.Equal("登入失效了", await _manager.TestAsync("fake", Values, Nothing, Ct));

        // 設定畫面靠這個決定寫不寫「已登入」。登入資料留著，不是真的失效時重新啟動就好了
        Assert.False(_manager.HasSecret("fake", Key, Values));
        Assert.NotNull(Stored);
        AssertNothingLeaks();

        // 重新登入、存好之後就好了
        _site.Reply = null;
        var login = await _manager.SignInAsync("fake", Key, Values, _site.LogIn, Ct);
        await SaveAndStartAsync(login);
        Assert.StartsWith("access-", (await _plugin.NextRunAsync()).Context.Values.Secret(Key));
        Assert.True(_manager.HasSecret("fake", Key, Values));
    }

    // 電腦睡醒時，插件可能比主程式早一步，拿過期的通行碼去登入
    [Fact]
    public async Task OldTokenRefused_GetsANewOne_BeforeAskingTheUser()
    {
        await SaveAndStartAsync("refresh-0");
        var run = await _plugin.NextRunAsync();
        run.Context.ReportConnected();
        await AdvanceAsync(TimeSpan.FromMinutes(10));

        run.Fail(new PluginSignInException("主機不收"));
        await Eventually.Until(() => Entry.State.Condition == PluginCondition.Unreachable);

        // 一次走一分鐘的話，慢的電腦會多走一步，剛換的就被當成舊的
        await AdvanceUntilAsync(() => _plugin.Runs == 2, TimeSpan.FromSeconds(1));

        var second = await _plugin.NextRunAsync();
        Assert.Equal("access-2", second.Context.Values.Secret(Key));

        // 剛換的也不收，才是真的要使用者處理
        second.Fail(new PluginSignInException("主機不收"));
        await Eventually.Until(() => Entry.State.Condition == PluginCondition.SignInNeeded);
        Assert.Equal("主機不收", Entry.State.Reason);
    }

    // 例如使用者在服務那邊刪掉了註冊的程式
    [Fact]
    public async Task RefusedRenewal_DoesNotCountAsSignedIn()
    {
        _site.Reply = () => FakeSite.Json(HttpStatusCode.BadRequest, """{"error":"unauthorized_client"}""");
        await SaveAndStartAsync("refresh-0");

        await Eventually.Until(() => Entry.State.Condition == PluginCondition.SignInNeeded);

        Assert.False(_manager.HasSecret("fake", Key, Values));
    }

    [Fact]
    public async Task ChoicesAndFiles_GetTheAccessTokenToo()
    {
        await SaveAndStartAsync("refresh-0");
        await _plugin.NextRunAsync();
        var seen = new List<string?>();
        _plugin.Choices = (_, values, _) =>
        {
            seen.Add(values.Secret(Key));
            return Task.FromResult<IReadOnlyList<FieldChoice>>([]);
        };
        _plugin.File = (_, values, _, _) =>
        {
            seen.Add(values.Secret(Key));
            return Task.FromResult(true);
        };

        await _manager.LoadChoicesAsync("fake", "folders", Values, Nothing, Ct);
        Assert.Null(await _manager.LoadFileAsync("fake", "x", Stream.Null, Ct));

        Assert.Equal(["access-1", "access-1"], seen);
        Assert.Equal(1, _site.Asked);
    }

    [Fact]
    public async Task NotSignedIn_SaysSo()
    {
        Assert.Equal("範例帳號：還沒登入", await _manager.TestAsync("fake", Values, Nothing, Ct));
        Assert.Contains(await _manager.SaveAsync("fake", Values, Nothing), p => p is { FieldKey: Key, Message: "還沒登入" });
        Assert.Equal(0, _site.Asked);
    }

    [Theory]
    [InlineData("error=access_denied", "沒有同意登入")]
    [InlineData("error=invalid_scope&error_description=Unknown+scope", "登入的網站不接受：Unknown scope")]
    [InlineData("error=server_said_no", "登入的網站不接受：server_said_no")]
    public async Task SigningIn_Fails_WithAReason(string reply, string reason)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _manager.SignInAsync("fake", Key, Values, address => _site.Return(address, reply), Ct));
        Assert.Equal(reason, error.Message);
    }

    [Fact]
    public async Task SigningIn_Offline_TimesOut_OrWithoutTheClientId()
    {
        _site.Reply = () => throw new HttpRequestException("沒有網路");
        Assert.Equal("連不到登入的網站，請確認網路", (await Fails(_site.LogIn, Values)).Message);

        var waiting = Fails(_ => { }, Values);
        await AdvanceUntilAsync(() => waiting.IsCompleted);
        Assert.Equal("沒有完成登入，請再按一次", (await waiting).Message);

        Assert.Equal("請先填「程式編號」", (await Fails(_ => Assert.Fail("不該打開瀏覽器"), new() { ["account"] = "ming@example.com" })).Message);

        _site.Reply = () => FakeSite.Json(HttpStatusCode.OK, """{"token_type":"Bearer","access_token":"access-x"}""");
        Assert.Equal("登入的網站沒有給可以長期使用的登入資料", (await Fails(_site.LogIn, Values)).Message);

        Task<InvalidOperationException> Fails(Action<Uri> open, Dictionary<string, string> values) =>
            Assert.ThrowsAsync<InvalidOperationException>(() => _manager.SignInAsync("fake", Key, values, open, Ct));
    }

    // 換新時存的是現在這個帳號的。測試別的帳號時換到的，不能蓋掉
    [Fact]
    public async Task TestingAnotherLogin_DoesNotReplaceTheSavedOne()
    {
        await SaveAndStartAsync("refresh-0");
        await _plugin.NextRunAsync();
        await Eventually.Until(() => Stored == "refresh-1");

        Assert.Null(await _manager.TestAsync("fake", Values, new Dictionary<string, string> { [Key] = "typed" }, Ct));

        Assert.Equal("typed", _site.LastLogin);
        Assert.Equal("refresh-1", Stored);
    }

    private async Task SaveAndStartAsync(string login)
    {
        Assert.Empty(await _manager.SaveAsync("fake", Values, new Dictionary<string, string> { [Key] = login }));
        await _manager.SetEnabledAsync("fake", true);
    }

    private void AssertNothingLeaks()
    {
        foreach (var file in _data.EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Extension is ".json" or ".log" or ".txt"))
        {
            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var text = reader.ReadToEnd();
            Assert.DoesNotContain("refresh-", text);
            Assert.DoesNotContain("access-", text);
            if (file.Extension == ".log") Assert.DoesNotContain("ming@example.com", text);
        }
    }

    private async Task AdvanceAsync(TimeSpan time)
    {
        for (var at = TimeSpan.Zero; at < time; at += TimeSpan.FromMinutes(1))
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(1, Ct);
        }
    }

    // 時間一小步一小步走，計時器在背景重新設定時才跟得上。請求還沒回來就往前走的話，會先碰到 30 秒的逾時，看起來像沒有網路
    private Task AdvanceUntilAsync(Func<bool> condition, TimeSpan? step = null) => Eventually.Until(
        () =>
        {
            if (condition()) return true;
            if (!_requests.IsWaiting) _time.Advance(step ?? TimeSpan.FromMinutes(1));
            return false;
        },
        "時間過了很久還沒有發生");

    /// <summary>登入的元件用的時間，和 <paramref name="time"/> 一樣，另外知道有沒有請求還沒回來。</summary>
    private sealed class RequestTime(FakeTimeProvider time) : TimeProvider
    {
        private int _waiting;

        public bool IsWaiting => Volatile.Read(ref _waiting) > 0;

        public override DateTimeOffset GetUtcNow() => time.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = time.CreateTimer(callback, state, dueTime, period);

            // 等使用者在瀏覽器登入的是 5 分鐘，那個要讓它逾時
            return dueTime < TimeSpan.FromMinutes(1) ? new Request(timer, this) : timer;
        }

        private sealed class Request : ITimer
        {
            private readonly ITimer _timer;
            private RequestTime? _owner;

            public Request(ITimer timer, RequestTime owner)
            {
                (_timer, _owner) = (timer, owner);
                Interlocked.Increment(ref owner._waiting);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => _timer.Change(dueTime, period);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _owner, null) is { } owner) Interlocked.Decrement(ref owner._waiting);
                _timer.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>假的登入網站。第 n 次給 access-n 和 refresh-n，通行碼一小時失效。</summary>
    private sealed class FakeSite : HttpMessageHandler
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public string? LastLogin { get; private set; }

        public DateTimeOffset FirstExpiresAt { get; } = new(2027, 1, 1, 11, 0, 0, TimeSpan.Zero);

        /// <summary>null 是正常回應。</summary>
        public Func<HttpResponseMessage>? Reply { get; set; }

        public static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

        public void LogIn(Uri page) => Return(page, "code=code-1");

        /// <summary>扮演瀏覽器：登入完回到主程式等著的 port。</summary>
        public void Return(Uri page, string reply)
        {
            var query = Parse(page.Query);
            _ = Task.Run(async () =>
            {
                using var browser = new HttpClient();
                await browser.GetAsync($"{query["redirect_uri"]}?{reply}&state={query["state"]}");
            });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("client-1", form["client_id"]);
            LastLogin = form.GetValueOrDefault("refresh_token");
            var number = Interlocked.Increment(ref _asked);
            return Reply?.Invoke() ?? Json(HttpStatusCode.OK, $$"""{"token_type":"Bearer","access_token":"access-{{number}}","refresh_token":"refresh-{{number}}","expires_in":3600}""");
        }

        // 每次登入的物件都會 Dispose 它，測試要重複用
        protected override void Dispose(bool disposing)
        {
        }

        private static Dictionary<string, string> Parse(string query) => query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
    }
}
