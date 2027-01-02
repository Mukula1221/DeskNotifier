# 寫一個插件

Desk Notifier 每支援一個服務（信箱、團隊聊天、公告網站），就要有一個插件。插件是 .NET 10 的函式庫，只做一件事：連到服務，找出新內容。設定畫面、跳通知、合併、存密碼、斷線後重試，都由主程式做。

這份文件寫給第一次寫插件的人。照著做完，會有一個可以用的插件和它的測試。

> 寫好的插件打包成插件檔，在主程式的「插件」畫面按「從檔案安裝…」安裝。這個按鈕預設看不到，要先在「設定」最下面打開開發者選項「允許從檔案安裝沒有簽章的插件」。安裝前先用檢查工具確認有沒有遵守約定。
>
> `DeskNotifier.PluginSdk` 還沒有發布成套件，所以插件要先放在這個 repo 裡編譯。

## 先回答這些問題

寫程式之前，先去看服務的 API 文件，回答這些問題：

| 問題 | 寫在哪裡 |
|---|---|
| 使用者要填什麼才連得上？ | `Fields` |
| 密碼或 token 會送到哪幾台伺服器？ | 每一台都是 `Fields` 裡的 `Url` 欄位，或標了 `IsHost` 的 `Text` 欄位，看[欄位怎麼定義](#欄位怎麼定義) |
| 服務會主動通知你，還是只能定時去問？ | 決定用哪一種寫法，看[定時查詢和即時連線](#定時查詢和即時連線) |
| 怎麼問「上次之後有哪些新的」？ | `PollAsync` 或 `RunAsync` |
| 用什麼記住看到哪裡？例如最後一則的編號 | checkpoint |
| 每則內容有沒有不會變的編號？ | `NotificationItem.Id` |
| 使用者點了通知，要開哪個網址？ | `NotificationItem.OpenUri` |
| 密碼錯誤的時候，服務會回傳什麼？登入過期的時候呢？ | 看[出錯的時候](#出錯的時候) |
| 服務會不會告訴你，哪些已經在手機或網頁讀過？ | 看[在別的地方讀過的](#在別的地方讀過的) |
| 服務會不會告訴你，哪些在來源被刪掉了？ | 看[在來源刪掉的](#在來源刪掉的) |

checkpoint 是插件自己決定的一段文字，主程式幫你存起來，下次原樣還給你。電腦關機一個晚上，隔天就是靠 checkpoint 補上漏掉的。

## 最小的插件

公告網站只能定時去問，所以繼承 `PollingNotifierPlugin`。假設網站的 API 是這樣：

- `GET /api/announcements?after=41` 回傳第 41 則之後的公告，以及現在最新的是第幾則。
- 沒有 `after` 的話，只回傳現在是第幾則。

### 1. 建立專案

在 `samples` 底下建立 `Announcements` 資料夾，把 [`samples/DemoPlugin/DemoPlugin.csproj`](../samples/DemoPlugin/DemoPlugin.csproj) 複製進去，改名成 `Announcements.csproj`，並刪掉 `RootNamespace` 那一行。專案名稱就是 DLL 的名稱，主程式靠這個名稱找到要載入的主檔。

然後加進 solution：

```bash
dotnet sln DeskNotifier.slnx add samples/Announcements
```

### 2. 寫插件

`samples/Announcements/AnnouncementPlugin.cs`：

```csharp
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Announcements;

public sealed class AnnouncementPlugin : PollingNotifierPlugin
{
    private readonly HttpClient _http;

    // 主程式用這一個建立插件，一定要是公開的，而且沒有參數。
    // 不跟著轉址，token 才不會被送到別的伺服器。
    // 不留 cookie，不然兩個帳號會共用同一份登入狀態
    public AnnouncementPlugin() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, TimeProvider.System)
    {
    }

    // 測試用這一個，換成假的伺服器和假的時間。
    // 伺服器一直不回應，或回傳很大的內容，都不能拖垮主程式
    public AnnouncementPlugin(HttpMessageHandler server, TimeProvider time) : base(time) =>
        _http = new HttpClient(server) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1_000_000 };

    public override PluginInfo Info { get; } = new(
        "announcements", "公告", "公告網站有新公告時通知",
        Version: new(1, 0, 0), MinimumHostVersion: new(0, 1, 0), Icon: "M4 4h16v12H7l-3 4z", AccentColor: "#2E7D32");

    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "公告網站", FieldKind.Url) { IsRequired = true },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, Help = "在公告網站的「個人設定」產生" },
    ];

    protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        // checkpoint 是上次看到第幾則。第一次沒有，伺服器只會說現在是第幾則
        var server = request.Values.Url("server");
        var query = request.Checkpoint is null ? "" : $"?after={Uri.EscapeDataString(request.Checkpoint)}";
        var reply = await AskAsync(new Uri(server, $"/api/announcements{query}"), request.Values.Secret("token"), ct);

        return new PollResult($"{reply.Newest}",
        [
            .. reply.Items.Select(a => new NotificationItem(
                $"{a.Id}", a.Title, a.Text, a.Time, new Uri(server, $"/announcements/{a.Id}"), new NotificationKind("則", "公告"), IsCatchUp: false)),
        ]);
    }

    private async Task<Reply> AskAsync(Uri address, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new PluginSignInException("Token 不對或已經過期，請重新輸入");
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new PluginUnreachableException("這個網址找不到公告，請確認網址對不對");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<Reply>(ct) ?? throw new InvalidDataException("公告網站的回應是空的");
        }
        catch (HttpRequestException e) when (e.StatusCode is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
        {
            // 沒連上、太忙（429）或伺服器壞了（5xx）。其他的例如 400，是插件送錯東西，不要接
            throw new PluginUnreachableException("連不到公告網站", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            // 不是主程式要停止，是超過 20 秒
            throw new PluginUnreachableException("公告網站太久沒有回應", e);
        }
    }

    private sealed record Reply(long Newest, IReadOnlyList<Announcement> Items);

    private sealed record Announcement(long Id, string Title, string Text, DateTimeOffset Time);
}
```

這個插件沒有寫迴圈、沒有寫等待，也沒有寫重試。`PollingNotifierPlugin` 會照順序做這些事：

1. 問主程式上次看到哪裡，呼叫 `PollAsync`。
2. 查詢成功，回報已經連上。
3. 送出新內容，再存 checkpoint。
4. 第一輪結束時回報「漏掉的都補完了」，主程式才能合併成一則，例如「你不在時有 5 則公告」。
5. 等 `GetInterval` 的時間，再查一次。小於 10 秒會當成 10 秒，超過 1 天當成 1 天。

使用者剛設定好的時候沒有 checkpoint，這一輪只記住位置，不會送通知。不然以前沒讀的舊公告會一次全部跳出來。

`PollResult` 的每個部分都不能是 null。還沒有任何公告的時候，checkpoint 也要回傳一個位置，例如 `0`。

「測試連線」也不用寫，預設是呼叫一次 `PollAsync`。

### 3. 寫測試

測試放在另一個專案，`tests/Announcements.Tests/Announcements.Tests.csproj`。這裡用 xUnit，換成別的測試框架也可以。套件的版本寫在最上層的 `Directory.Packages.props`，這裡不用寫。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" />
    <PackageReference Include="xunit.runner.visualstudio" />
    <PackageReference Include="xunit.v3" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="../../samples/Announcements/Announcements.csproj" />
    <ProjectReference Include="../../src/DeskNotifier.PluginSdk.Testing/DeskNotifier.PluginSdk.Testing.csproj" />
  </ItemGroup>
</Project>
```

`tests/Announcements.Tests/AnnouncementPluginTests.cs`：

```csharp
using System.Net;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Announcements.Tests;

public class AnnouncementPluginTests
{
    private static readonly FieldValues Values = new(
        new Dictionary<string, string> { ["server"] = "https://news.example.com" }, readSecret: _ => "fake-token");

    [Fact]
    public async Task Plugin_KeepsTheContract()
    {
        var plugin = new AnnouncementPlugin(new FakeServer(), new FakeTimeProvider());

        PluginContractChecks.CheckDescription(plugin);
        await PluginContractChecks.CheckStopsQuicklyAsync(plugin, Values, limit: TimeSpan.FromSeconds(10));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, secrets: ["fake-token"]);
    }

    [Fact]
    public async Task SilentServer_DoesNotHoldUpStopping()
    {
        // 忘了把 CancellationToken 傳給連線的呼叫，只有這個測試找得到。
        // 伺服器一直不回應，等 1 秒就取消
        var plugin = new AnnouncementPlugin(new FakeServer { IsSilent = true }, new FakeTimeProvider());

        await PluginContractChecks.CheckStopsQuicklyAsync(
            plugin, Values, limit: TimeSpan.FromSeconds(10), patience: TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task MissedAnnouncement_IsSent()
    {
        var plugin = new AnnouncementPlugin(new FakeServer(), new FakeTimeProvider());

        // 上次看到第 41 則，所以第 42 則是漏掉的
        var context = new RecordingContext(Values, checkpoint: "41");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);
        await context.WaitForAsync(calls => calls.Contains("CatchUpFinished"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        PluginContractChecks.CheckCalls(context);
        Assert.Equal(["LoadCheckpoint", "ReportConnected", "Publish 42", "SaveCheckpoint 42", "CatchUpFinished"], context.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, typeof(PluginSignInException))]
    [InlineData(HttpStatusCode.NotFound, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(HttpRequestException))]
    public async Task Problems_AreExplained_WithoutTheToken(HttpStatusCode status, Type expected)
    {
        var plugin = new AnnouncementPlugin(new FakeServer { Status = status }, new FakeTimeProvider());

        var error = await Record.ExceptionAsync(() => plugin.TestConnectionAsync(Values, CancellationToken.None));

        Assert.IsType(expected, error);
        await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, secrets: ["fake-token"]);
    }

    // 每次問都多一則新的。第一次沒有說看到哪裡，就說現在是第 41 則
    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public bool IsSilent { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (IsSilent) await Task.Delay(Timeout.Infinite, ct);

            var query = request.RequestUri!.Query;
            var newest = query == "" ? 41 : int.Parse(query["?after=".Length..]) + 1;
            var items = query == ""
                ? "[]"
                : $$"""[{ "id": {{newest}}, "title": "停電通知", "text": "週五下午停電", "time": "2026-12-03T10:00:00+08:00" }]""";
            return new HttpResponseMessage(Status) { Content = new StringContent($$"""{ "newest": {{newest}}, "items": {{items}} }""") };
        }
    }
}
```

加進 solution，再執行：

```bash
dotnet sln DeskNotifier.slnx add tests/Announcements.Tests
dotnet test --project tests/Announcements.Tests
```

假的伺服器和假的時間，讓測試不用連線，也不用真的等一分鐘。**不要用真的帳號寫測試。**

## 檢查工具

`PluginContractChecks` 有四個檢查，每個插件都要通過。違反的時候會丟 `PluginContractException`，訊息寫出違反哪一條、怎麼改。

| 檢查 | 確認什麼 |
|---|---|
| `CheckDescription` | 主程式建立得了插件、`Id` 的格式、圖示和代表色讀得懂、欄位的 `Key` 不重複、`VisibleWhen` 的條件可能成立 |
| `CheckStopsQuicklyAsync` | 取消之後，在時間內結束，而且沒有把取消說成斷線 |
| `CheckNeverLogsSecretsAsync` | 密碼沒有出現在 log、通知、checkpoint、選項和例外訊息。選項沒有 null |
| `CheckCalls` | 回報過已連上和補漏完成、第一次連上有存位置、先送再存 checkpoint、通知的 `Id` 不是空的也沒有重複、網址是 `https` |

**有兩個檢查要用不同的假伺服器各呼叫兩次：**

- `CheckStopsQuicklyAsync`：一次用正常的，一次用一直不回應的。忘了把 `CancellationToken` 傳給連線的呼叫，只有第二次找得到。第二次永遠補不完漏，所以把 `patience` 設成 1 秒，不然每次要等 10 秒。
- `CheckNeverLogsSecretsAsync`：一次用正常的，一次用會說密碼錯誤的。錯誤訊息最容易不小心寫出密碼。

`CheckCalls` 要給一個 `RecordingContext`。`RecordingContext` 扮演主程式，把插件的呼叫依照順序記在 `Calls`，所以也可以像上面的 `MissedAnnouncement_IsSent` 那樣，直接比對順序。一個 `RecordingContext` 只給一次 `RunAsync` 用。要測重開程式之後的情況，就用第一次的 `Checkpoint` 再建立一個。

檢查工具看不出這些，要自己測：

- 「上次之後」算得對不對，有沒有漏掉或多送。
- 補漏完成之後才收到的內容，有沒有寫出密碼。
- 密碼換成 base64 之後有沒有寫出去。
- `RunAsync` 結束之後，有沒有留在背景繼續跑的迴圈。主程式不會理會它送的東西，但是它還是一直在用舊的帳號連伺服器。不要用 `Task.Run` 丟著不管，`RunAsync` 結束前要等它停下來。

## 定時查詢和即時連線

**定時查詢**：服務只能問了才回答，大部分服務都是這一種。繼承 `PollingNotifierPlugin`，像上面的例子。

**即時連線**：服務會主動把新內容送過來，例如 WebSocket。直接實作 `INotifierPlugin`，在 `RunAsync` 裡照這個順序做：

1. 連線和登入，成功後呼叫 `ReportConnected`。
2. `LoadCheckpoint` 是 null 的話，從現在開始算，不要送舊的。不是的話，查出之後漏掉的，用 `Publish` 送出去，`IsCatchUp` 填 true。
3. 呼叫 `SaveCheckpoint`。**第一次沒有送任何東西，也要存現在的位置。** 不存的話，早上 9 點設定好、中午關機，12 點半的訊息就永遠不會通知，因為重開之後又從那時候開始算。
4. 呼叫 `CatchUpFinished`。**沒有漏掉的也要呼叫**，不然主程式不知道漏掉的送完了沒有，通知會比較晚才跳。
5. 收到新內容就 `Publish`，`IsCatchUp` 填 false，再 `SaveCheckpoint`。
6. 斷線就丟 `PluginUnreachableException`。不要自己重試，主程式會再呼叫一次 `RunAsync`，你的插件就會從第 1 步重新開始並補漏。

容易漏掉的地方：第 2 步查完到第 5 步開始收之間，也可能有新內容。所以登入後就要開始收，收到的先放著，等漏掉的補完再送。兩邊都有的那幾則只送一次，`CheckCalls` 會檢查。

完整的程式可以看 [`samples/DemoPlugin/DemoPlugin.cs`](../samples/DemoPlugin/DemoPlugin.cs)。它不連線，只送假的通知，但是呼叫的順序和真的插件一樣。

兩種寫法都要注意：

- **每次執行的狀態放在區域變數，不要放在插件物件的欄位。** 同一個物件可能同時有好幾個方法在執行，例如使用者在插件執行時按「測試連線」。定時查詢要留到下一輪的東西，放在 `request.Session`。
- **先 `Publish` 再 `SaveCheckpoint`。** 反過來的話，程式剛好在中間當掉，那幾則就永遠不會通知。
- **把 `CancellationToken` 傳給每一個連線和等待的呼叫。** 主程式最多等 10 秒，之後就放棄那一次。
- **舊版插件存的 checkpoint 可能看不懂。** 看不懂就當成第一次，不要丟例外。

### 定時查詢時重複使用連線

信箱用的 IMAP 每次查詢都重新登入的話，一天要登入 1,440 次，有的伺服器會擋。把連線放在 `request.Session`，同一次執行的下一輪就拿得到：

```csharp
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Mail;

// 換成真正的 IMAP 函式庫
public interface IMailbox : IDisposable
{
    Task SignInAsync(string host, int port, string account, string? password, CancellationToken ct);

    Task<PollResult> FindNewMailAsync(string? checkpoint, CancellationToken ct);
}

public sealed class MailPlugin(Func<IMailbox> createMailbox, TimeProvider time) : PollingNotifierPlugin(time)
{
    public override PluginInfo Info { get; } = new(
        "mail", "信箱", "收到新信時通知",
        Version: new(1, 0, 0), MinimumHostVersion: new(0, 1, 0), Icon: "M3 5h18v14H3z", AccentColor: "#1565C0");

    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        // IMAP 不是網址，用 Url 欄位或標 IsHost 都可以，換了主機才不會把舊密碼送過去
        new("server", "信箱主機", FieldKind.Url) { IsRequired = true, Help = "例如 https://mail.example.com" },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
    ];

    protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        // 第一輪才連線和登入，同一次執行的下一輪會拿到同一個 Session
        if (request.Session is not IMailbox mailbox)
        {
            mailbox = createMailbox();
            request.Session = mailbox; // 先放進去再登入，登入失敗也會關掉

            var server = request.Values.Url("server");
            var port = server.IsDefaultPort ? 993 : server.Port;
            await mailbox.SignInAsync(server.Host, port, request.Values.Text("account"), request.Values.Secret("password"), ct);
        }

        return await mailbox.FindNewMailAsync(request.Checkpoint, ct);
    }
}
```

為了讓例子短一點，`MailPlugin` 少了主程式需要的、沒有參數的建構式。

- 每次執行和每次測試連線，`Session` 都從 null 開始。
- 不用自己關。執行結束時會呼叫 `Dispose`，不管是停止還是斷線。換成別的或設成 null，舊的會馬上 `Dispose`。
- 斷線就丟 `PluginUnreachableException`。那一次執行會結束，下一次執行的 `Session` 是 null，自然會重新登入。
- `Dispose` 要馬上返回，不要在裡面等伺服器說再見。

### 在別的地方讀過的

使用者在手機或網頁讀過的，通知應該在 Desk Notifier 裡標成已讀。做法看服務怎麼告訴你：

- **服務會主動說哪一則讀過了**（即時連線）：收到就呼叫 `MarkRead`。使用者可能正在網頁上看，所以把 `HoldFor` 設成幾秒，這段時間內呼叫 `MarkRead` 就不會跳。`HoldFor` 最長 1 分鐘，補漏的不會等。
- **只能問「這幾則讀過了沒有」**（定時查詢）：把送過、還沒讀的 `Id` 一起記在 checkpoint，例如 `{"newest":42,"unread":["40","42"]}`。每一輪除了問新的，也問 `unread` 裡的那幾則，變成已讀的放進 `ReadElsewhere`，並從 `unread` 拿掉。`unread` 要有上限，例如最新的 100 則，不然永遠不讀的會越積越多。
- **服務沒有這種資訊**：不用做。使用者可以在主程式標成已讀。

送過哪些 `Id` 不用記在物件裡，重開程式就不見了。checkpoint 才會留著。

### 使用者在工具標的已讀

使用者在 Desk Notifier 標成已讀或未讀，插件可以改到服務那邊。這會改使用者原本的信箱或聊天室，所以要加一個開關欄位，預設關閉，例如 Mail2000 插件的「已讀狀態同步到 Mail2000」。

- **定時查詢**：覆寫 `SyncReadAsync`。兩輪查詢之間有人標已讀或未讀，`PollingNotifierPlugin` 就呼叫它，等下一輪的時間不變。`changes` 是這段時間標的，每一則是 `ReadChange(ItemId, IsRead)`。`request.Session` 是查詢時用的連線，可以直接用。回傳新的 checkpoint，沒變就回傳 `request.Checkpoint`。丟例外的話，主程式寫 log，checkpoint 不變，下一輪照常查。
- **即時連線**：讀 `context.ReadChanges`。和服務推來的事件放進同一個佇列，照順序處理。

規則：

- 只會收到使用者自己在 Desk Notifier 標的。插件呼叫 `MarkRead` 或回報 `ReadElsewhere` 的，不會再送回來。
- 呼叫 `ReportConnected` 之後才開始送。連不上的期間標的先留著，連上再送。最多留 1000 則，超過丟掉最舊的。程式結束就不見了。
- 同一則可能在同一批出現好幾次，以最後一次為準。
- 標成未讀的，要放回 checkpoint 裡「送過、還沒讀」的清單。之後在別的地方讀過，才收得回來。
- 改失敗不用重試，寫 log 就好。

`ReadChanges` 和 `SyncReadAsync` 從主程式 0.16.0 才有，用到的插件要把 `MinimumHostVersion` 設成 0.16.0。

### 使用者在工具刪除的

使用者把通知移到回收桶，或移回收件夾，插件可以在服務那邊跟著刪掉或移回來。這會動到使用者原本的資料，比改已讀危險，所以一定要加開關欄位，預設關閉。服務那邊要救得回來才做，例如 Mail2000 插件是把信移到資源回收筒，不是永久刪除。

- **定時查詢**：覆寫 `SyncTrashAsync`，呼叫的時機和 `SyncReadAsync` 一樣。`changes` 的每一則是 `TrashChange(ItemId, IsTrashed)`，移到回收桶是 `true`，移回收件夾是 `false`。
- **即時連線**：讀 `context.TrashChanges`。

規則：

- 只會收到使用者自己做的。永久刪除、清空回收桶、滿 30 天自動清理都不會送。
- 同一則可能在同一批出現好幾次，以最後一次為準。
- **先記下來再動手。** 用 `request.SaveCheckpoint` 存「要刪哪幾則」，每做完一步再存一次。之後丟例外或程式被關掉，下一輪的 `PollAsync` 從最後存的接著做。
- 查詢失敗或要停止時，還沒處理的變動會用已經取消的 `ct` 再呼叫一次。所以順序一定是先 `SaveCheckpoint`，再看 `ct`。
- 刪掉的那一則要從 checkpoint 的「送過、還沒讀」清單拿掉。不然下一輪在服務那邊找不到，會放進 `DeletedElsewhere`，把回收桶裡的通知也永久刪除。移回來再放回清單。
- 要限制試幾次。某一則一直失敗的話，不能讓之後的新內容都收不到。

`TrashChanges`、`SyncTrashAsync` 和 `PollRequest.SaveCheckpoint` 從主程式 1.8.0 才有，用到的插件要把 `MinimumHostVersion` 設成 1.8.0。

### 使用者按了「重新整理」

通知清單的標題旁有「重新整理」，請插件現在就檢查有沒有新的。

- **定時查詢**：不用做任何事。`PollingNotifierPlugin` 收到後馬上查下一輪，之後重新算間隔。正在查的話，查完再查一次。
- **即時連線**：有新的本來就會馬上送來，也不用做。主程式看到插件沒有讀 `context.RefreshRequests`，就當成已經檢查完了。

自己寫查詢迴圈、沒有用 `PollingNotifierPlugin` 的插件才要處理：`RunAsync` 一開始就讀 `context.RefreshRequests`，收到要求時馬上查，新的都送出去之後呼叫 `context.RefreshFinished()`。最多等 1 分鐘，沒有呼叫的話畫面會說「沒有檢查：還沒有回應」。

`RefreshRequests` 和 `RefreshFinished` 從主程式 1.12.0 才有，用到的插件要把 `MinimumHostVersion` 設成 1.12.0。

### 在來源刪掉的

傳的人刪掉訊息、信被刪掉或搬走，這一則就不該留在 Desk Notifier。做法和上面一樣，只是換成：

- 即時連線：收到服務說「刪掉了」，就呼叫 `MarkDeleted`。
- 定時查詢：把刪掉的 `Id` 放進 `PollResult.DeletedElsewhere`。

主程式會把這一則從收件夾和回收桶永久拿掉。還沒跳的就不跳，跳過的收回。

分不出是讀過還是刪掉的，預設用 `MarkRead`，因為刪掉的找不回來。

寧可少留、不要留下可能已經刪掉的內容時，可以回報刪掉。例如 Mail2000 插件遇到資料夾被重建、原本的信件編號全部失效時，回報刪掉。

`MarkDeleted` 和 `DeletedElsewhere` 從主程式 0.2.0 才有，用到的插件要把 `MinimumHostVersion` 設成 0.2.0。

## 完整內文

使用者點一則通知，主程式會打開閱讀畫面。`Title` 和 `Body` 只是系統通知和清單上的一兩行，整篇的內容放在 `Content`：

```csharp
using DeskNotifier.PluginSdk;

namespace Chat;

public sealed record ChatFile(string Name, long? Size);

public sealed record ChatPost(string Id, string Sender, string Message, IReadOnlyList<ChatFile> Files);

public static class PostItems
{
    public static NotificationItem ToItem(ChatPost post, DateTimeOffset time, Uri openUri, bool isCatchUp) =>
        new(post.Id, post.Sender, post.Message.Split('\n', 2)[0], time, openUri, new NotificationKind("則", "訊息"), isCatchUp)
        {
            // 清單上只看得到 Body 這一行，整篇放在 Content
            Content = new MessageContent(post.Message, ContentFormat.Markdown)
            {
                Attachments = [.. post.Files.Select(f => new ContentAttachment(f.Name, f.Size))],
            },
        };
}
```

- **格式只有純文字和 Markdown。** 純文字裡 `https://` 和 `http://` 開頭的網址會變成連結。Markdown 畫得出標題、粗體斜體、清單、引言、程式碼、表格、分隔線和連結。圖片變成一個連結，放進 `Media` 的才會顯示，看[圖片、影片和附件](#圖片影片和附件)。HTML 標籤原樣當文字。
- **HTML 要自己先轉成文字。** 例如信件只有 HTML 的話，插件先拿掉標籤再放進 `Content`。主程式不會畫 HTML。
- **附件放名稱和大小。** 大小不知道就給 `null`。要能下載的話再給代號，看[圖片、影片和附件](#圖片影片和附件)。
- **主程式會整理內文。** 內文超過 20000 字只留前面，附件只留前 50 個，檔名最長 200 字。超過的部分閱讀畫面會說只顯示開頭，使用者可以按「打開網頁」看全部。
- **內文只在收到的時候存一次。** 原本的訊息之後被編輯，閱讀畫面還是收到時的版本。打開閱讀畫面時，只有圖片會再呼叫插件去下載。
- **內文和附件檔名不要寫進 log。** 和主旨一樣，`PluginContractChecks` 會檢查。
- **沒有 `Content` 也可以。** 閱讀畫面會顯示 `Body` 和「打開網頁」。

`Content` 從主程式 0.3.0 才有，用到的插件要把 `MinimumHostVersion` 設成 0.3.0。只在 `RunAsync`、`PollAsync` 這類方法裡設 `Content`，不要在建構式、`Info` 或 `Fields` 裡用到 `MessageContent`，原因在[約定以後怎麼變](#約定以後怎麼變)。

### 圖片、影片和附件

使用者上傳到服務的截圖和影片，可以直接顯示在閱讀畫面，附件可以下載。送通知時只給一個代號，使用者打開那一則時，主程式才拿代號呼叫 `LoadFileAsync` 下載：

```csharp
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Chat;

public abstract class ChatWithFiles : PollingNotifierPlugin
{
    // address 要和 Markdown 裡寫的一模一樣，圖片沒有顯示時，使用者可以點它
    public static MessageContent ToContent(string message, string address, string fileId, string fileName) =>
        new($"{message}\n\n![截圖]({address})", ContentFormat.Markdown)
        {
            Media = [new ContentMedia(address, fileId, fileName, ContentMediaKind.Image)],
        };

    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(values.Url("server"), $"/files/{Uri.EscapeDataString(reference)}"));
        request.Headers.Authorization = new("Bearer", values.Secret("token"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return false;

        await response.Content.CopyToAsync(destination, ct);
        return true;
    }
}
```

- **代號是插件自己定的文字。** 例如檔案的編號。主程式加密存著，原樣交回來，程式重開之後也會用以前的代號呼叫。不要放密碼和 token，也不要相信它沒有被改過。
- **內文裡的放 `Media`。** 內文照樣寫 `![替代文字](網址)`，影片也這樣寫，`Kind` 填 `ContentMediaKind.Video`。支援 PNG、JPEG、GIF、WebP，會動的只顯示第一格。影片能不能播看使用者的系統。
- **附件給 `Reference` 就可以下載。** 檔名是圖片或影片的，還可以直接看。服務有提供雜湊碼的話放 `Checksum`，沒有就不要放，也不要自己下載檔案來算。要是整個檔案的雜湊碼：主程式認得 MD5、SHA-1、SHA-256、SHA-384、SHA-512，下載完會比對，不一樣就提醒使用者。
- **`LoadFileAsync` 邊下載邊寫。** 不要整個放在記憶體，附件可能有好幾 GB。主程式來不及收的時候，寫入會等。檔案不見了或沒有權限回傳 `false`，連不到就丟 `PluginUnreachableException`。
- **可能同時呼叫好幾次。** 也可能和 `RunAsync` 同時執行，不要共用不能同時使用的連線。
- **沒有顯示的圖片，和沒放進 `Media` 的一樣是連結。**
- **只給上傳到那個服務的檔案。** 別的網站的圖片不要抓：去抓的話，對方會知道使用者的 IP 和時間。留言是別人寫的，不能裡面寫什麼網址就連過去。
- **登入資料只送給使用者填的伺服器。** 服務把檔案放在另外的主機時，不能帶登入資料，主機的名稱要寫死在程式裡。服務自己轉址過去的可以跟一次，只接受 `https`，也不帶登入資料，所以 `HttpClientHandler` 要設 `UseCookies = false`。服務給的路徑不要用 `new Uri(主機, 路徑)` 組：兩條斜線開頭的路徑會連到別的主機。
- **不用自己縮小或解開圖檔。** 插件執行程式在沙箱裡做，主程式只收到像素。
- 內文最多顯示 10 個，一張圖檔最大 20 MB，要在 30 秒內下載完。要播放的影片最大 200 MB。其他檔案沒有大小限制，30 秒沒有新的資料會取消。

這些從主程式 1.9.0 才有，用到的插件要把 `MinimumHostVersion` 設成 1.9.0。

## 欄位怎麼定義

`Fields` 的每一個 `SettingField` 會變成「插件」畫面的一列：

| `FieldKind` | 畫面 | 怎麼讀 |
|---|---|---|
| `Text` | 輸入框 | `values.Text("key")`，標了 `IsHost` 的用 `values.Host("key")` |
| `Url` | 輸入框，只接受 `https` | `values.Url("key")` |
| `Secret` | 密碼輸入框 | `values.Secret("key")` |
| `Choice` | 下拉選單 | `values.Text("key")` |
| `Toggle` | 開關 | `values.Toggle("key")` |
| `MultiChoice` | 兩欄開關。有 `LoadsChoices` 或上下層的是清單，一行一個開關 | `values.List("key")` |

欄位照順序分成兩張卡片：最後一個 `Url`、`Secret`、設了 `IsHost` 或 `IsIdentity` 的欄位，和在它前面的每一項放「連線」，後面的放「通知」。所以網址、主機、帳號、密碼要排在最前面。

**收到密碼或 token 的每一台伺服器，都要是 `Url` 欄位，或標了 `IsHost` 的 `Text` 欄位。** 主程式把密碼綁在網址、主機（都包含 port）和帳號上，其中一個變了，就不會拿出舊密碼。匯入設定前，也會列出每個網址和主機給使用者確認。用沒有標的 `Text` 填主機的話，主程式不知道那是伺服器。別人給你的設定檔把主機換成他的，你匯入之後，存過的密碼就會送到他那裡。

不是 HTTP 的服務也一樣，有兩種寫法。一種是標 `IsHost`，請使用者填 `imap.example.com` 或 `imap.example.com:1993`，用 `values.Host("key")` 讀出名稱和 port，沒有寫 port 是 `null`。要主程式 1.13.0 以上。另一種是用 `Url` 欄位，請使用者填 `https://mail.example.com` 或 `https://imap.example.com:993`，插件只用裡面的 `Host` 和 `Port`，上面的 `MailPlugin` 就是這樣。位址固定寫在程式裡的服務，不需要這種欄位。

可以加的設定：

- `IsRequired`：必填。沒有設的文字、網址和密碼，名稱後面會寫「（選填）」。`Choice` 沒有設的話，使用者可以選空的。
- `Default`：預設值。開關要寫 `"true"`。
- `Help`：名稱下面的說明，例如去哪裡產生 token。
- `Steps`：填之前要先做的事，例如要先到網站打開什麼，一項一步。最多 10 步，一步最多 200 字。
- `SignIn`：這個密碼要在瀏覽器登入才拿得到，寫法在[用瀏覽器登入](#用瀏覽器登入)。
- `VisibleWhen`：別的欄位等於某個值才顯示。例如登入方式選「個人 token」，才顯示 token 欄位。要寫選項的 `Value`，不是畫面上的名稱。開關是 `"true"` 或 `"false"`。不能指到密碼欄位，因為密碼不放在欄位的值裡。
- `IsIdentity`：帳號一定要設。換了帳號，主程式才會忘掉舊密碼。匯出設定時，使用者也才能選擇不包含帳號。
- `IsHost`：這個 `Text` 欄位填的是伺服器的主機。匯入設定時會列出來，換了主機會請使用者重新輸入密碼。
- `LoadsChoices`：選項要從服務取得，例如頻道。另外要寫 `LoadChoicesAsync`，使用者按「載入清單」時會呼叫。
- `FieldChoice.Website`：選了這個選項時，清單上方的「打開網頁」打開哪裡。沒有的話，用第一個看得到的 `Url` 欄位。

`Key` 會存進設定檔，發布之後就不要改名。

### 用瀏覽器登入

有些服務不收密碼，要使用者在它的網頁登入，同意之後發一個通行碼（OAuth 2.0）。插件在沙箱裡開不了瀏覽器，所以由主程式做，插件只要說明要登入哪裡：

- `Secret` 欄位加上 `SignIn`：登入網頁的網址、換通行碼的網址、要哪些權限、哪一個欄位填程式編號、哪一個欄位填帳號。電子郵件插件的 `OutlookService.cs` 是例子。
- 服務要能用公開的桌面程式登入（PKCE，不用密鑰），轉址的網址註冊 `http://localhost`，而且不比對 port。
- 權限通常要加上 `offline_access`，主程式才換得到新的通行碼，不然每小時都要重新登入。
- 程式編號和帳號的欄位要設 `IsIdentity`，換了之後主程式才會請使用者重新登入。已經有註冊好的編號，就放在那個欄位的 `Default`。
- `values.Secret("key")` 拿到的是通行碼，不是使用者的密碼。執行中快失效時，主程式會換成新的。**不要自己留一份**，每次要登入時再讀一次。
- 服務說通行碼不對時，照樣丟 `PluginSignInException`。

這些從主程式 1.11.0 才有，用到的插件要把 `MinimumHostVersion` 設成 1.11.0。

## 出錯的時候

主程式看例外的型別決定怎麼做：

| 發生什麼事 | 丟什麼 | 主程式怎麼做 |
|---|---|---|
| 連不到、逾時、斷線，伺服器太忙（429）或壞了（5xx） | `PluginUnreachableException` | 顯示原因，自動重試，越等越久，最長 5 分鐘 |
| 使用者填的網址不對，例如 404 | `PluginUnreachableException`，原因寫「請確認網址」 | 同上 |
| 登入之後過了一陣子，session 過期 | `PluginUnreachableException` | 同上。重試時會重新登入，通常就好了 |
| 用使用者填的帳號密碼或 token 登入，服務說不對 | `PluginSignInException` | 顯示原因，停下來請使用者重新輸入，**不會重試** |
| 其他，例如 400 或看不懂的回應 | 不用處理，讓例外丟出去 | 寫進 log，重試。連續 5 次就停止 |

- **登入過期不是登入失敗。** 用帳號密碼登入、換到一個 session 的服務，session 過期時會回傳 401，這時丟 `PluginUnreachableException` 結束這一次執行。下一次執行會從登入開始，那時候帳號密碼還是被拒絕，才丟 `PluginSignInException`。分不清楚的話，使用者每隔幾天就會被要求重新輸入沒有錯的密碼。上面的公告網站每次都直接用使用者填的 token，沒有 session，所以 401 就是 token 不對。
- 兩種例外的訊息是給使用者看的。用白話寫，不要直接放英文的錯誤訊息，原本的例外放在第二個參數。
- 不確定是不是密碼的問題，就用 `PluginUnreachableException`。
- 不要在同一次執行裡重試登入。很多公司的系統，密碼錯幾次就會鎖住帳號。
- `HttpClient` 逾時丟的是 `OperationCanceledException`，看起來很像主程式要停止。例子裡的 `when (!ct.IsCancellationRequested)` 就是在分辨這兩種。
- 反過來，主程式要停止時，不要把取消的例外換成 `PluginUnreachableException`。函式庫不收 `CancellationToken` 的話，在 `ct.Register` 裡關掉連線，正在等的呼叫通常會丟 `IOException`。接住之後先呼叫 `ct.ThrowIfCancellationRequested()`，沒有取消才是真的斷線，再丟 `PluginUnreachableException`。
- 不要用空的 `catch` 把例外吞掉。看不懂伺服器的回應就讓例外丟出去，使用者才知道插件有問題。

## 安全要注意什麼

插件拿得到使用者的密碼，也會收到陌生人寫的內容。

- **密碼和 token 只能用在連線。** 不要寫進 log、例外訊息、通知、checkpoint 或選項，這些都沒有加密。也不要放在網址的參數，網址會出現在很多地方的 log。
- **密碼只送到 `Url` 欄位或標了 `IsHost` 的欄位填的伺服器。** 原因在[欄位怎麼定義](#欄位怎麼定義)。
- **兩個帳號之間不能共用任何狀態，包含 `HttpClient` 裡的。** 同一個插件物件可能同時連兩個帳號，`HttpClient` 預設會記住 cookie，第二個帳號就會用到第一個帳號的登入狀態。設 `UseCookies = false`，也不要把 token 放進 `DefaultRequestHeaders`，每個要求自己帶。
- **信件主旨和訊息內容不要寫進 log。** 使用者可能會把 log 傳給別人。
- **只用加密的連線，不要關掉憑證檢查。** 沒有「忽略憑證錯誤」的選項，也不要自己做一個。
- **不要跟著轉址。** 轉到別的伺服器的話，密碼可能會一起送過去。`HttpClientHandler` 要設 `AllowAutoRedirect = false`。只有下載[圖片、影片和附件](#圖片影片和附件)可以自己跟一次。
- **每個要求都要有時間和大小的上限。** 例子裡的 `Timeout` 和 `MaxResponseContentBufferSize` 就是。
- **一則內容處理失敗，不能讓 `RunAsync` 跟著失敗。** 內容長什麼樣子由寫的人決定。丟例外的話，重新連線又會碰到同一則，試幾次後插件就停止，使用者從此收不到通知。轉換內文的那一段自己接住例外，那一則不帶內文照樣送出，log 只寫例外的型別。
- **太長的內容先截短再轉換。** 有些 regex 遇到特別設計的長文字會跑好幾分鐘，這段時間收不到別的通知。
- **`Uri.TryCreate` 也會丟例外。** `//` 後面接改變文字方向的字元時丟 `IndexOutOfRangeException`，讀 `IdnHost` 可能丟 `UriFormatException`。內容裡的網址要接住這兩種。
- **只連到使用者填的伺服器。** 不要照著信件或訊息裡的網址去抓東西，例如預覽圖。服務自己放圖片的主機例外，規則在[圖片、影片和附件](#圖片影片和附件)。
- **`OpenUri` 用使用者填的伺服器和編號組出來。** 不要直接用訊息裡的網址。主程式只打開 `https`，而且不能有帳號密碼。
- **只要讀，不要改。** 例如收信不能把信標成已讀。
- **套件越少越好。** 每個套件都能做插件能做的事，也就是讀得到使用者的密碼。
- 標題和內文不用自己處理，主程式會拿掉看不見的字元，並且限制長度（標題 200 字、內文 1000 字）。內文最多 2 行：系統通知和閱讀畫面的標頭分兩行顯示，清單上接成一行。例如 Mail2000 放「主旨＋換行＋信件內文的開頭」。空的行會拿掉，超過的行接在第二行後面。完整內文的限制在[完整內文](#完整內文)。
- **完整內文裡的連結只是顯示。** 不要照著內文的網址去抓東西。使用者點連結時，主程式會用瀏覽器打開，`http` 和文字寫的網址不一樣的連結會先問使用者。

主程式怎麼保護使用者，寫在 [SECURITY.md](../SECURITY.md)。

## 插件在沙箱裡執行

每個插件在自己的程式（`DeskNotifier.PluginHost`）裡跑，關在作業系統的沙箱裡：Windows 用 AppContainer，macOS 用內建的 `sandbox-exec`。插件的寫法不用改，主程式和插件之間怎麼傳話由主程式處理。

做得到的：

- 讀自己的插件資料夾，例如跟著插件一起裝的資源檔。
- 寫暫存檔。`Path.GetTempPath()` 指到沙箱自己的暫存資料夾，寫得進去，別的插件看不到。
- 連網路上的伺服器。公司內網的主機連不連得到，還要等公司的主機測過【未驗證】。

做不到的：

- 讀使用者的檔案，以及別的插件的資料夾、設定和密碼。
- 讀使用者電腦上的環境變數，因為裡面可能有密碼或 token。只拿得到作業系統和 .NET 執行需要的，以及 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY`、`NO_PROXY`。
- 讀認證管理員或鑰匙圈。插件要用的密碼由主程式交給插件，只有使用者在這個插件填的那幾個。
- 開別的程式、改登錄。
- 看使用者的畫面、別的視窗、剪貼簿和按鍵。插件開的視窗使用者看不到。
- 連這台電腦上的服務（`127.0.0.1`）。
- 在 macOS 上用 IPv6。.NET 會自動改用 IPv4，不要自己指定 `AddressFamily.InterNetworkV6`。

限制：

- 記憶體上限 512 MB。超過時要不到記憶體，.NET 丟 `OutOfMemoryException`，插件的程式通常跟著結束。主程式把那一次執行當成出錯，照[出錯的時候](#出錯的時候)的規則重試。
- 停止時有 10 秒可以收尾，超過就被結束。所以要把 `CancellationToken` 傳給每一個連線和等待的呼叫。
- 插件的程式開起來之後，10 秒內要載入好、讀完 `Info` 和 `Fields`，不然也會被結束。建構式、`Info`、`Fields` 不要連線，也不要做很久的事。

檢查工具和 `DeskNotifier.PluginSdk.Testing` 的測試在一般的程式裡跑，沒有沙箱。要確認插件在沙箱裡跑得起來，打包之後裝進 Desk Notifier 試。

## 打包

插件寫好之後，一行指令打包成插件檔，交給使用者：

```text
dotnet run --project src/DeskNotifier.Release -- samples/DemoPlugin/DemoPlugin.csproj --output artifacts/plugins
```

在其他 repo 打包時，`--project` 要指到 desk-notifier 裡的 `src/DeskNotifier.Release`。

指令會印出插件檔的完整路徑，例如 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`。檔名是「專案名稱-版本」，版本是插件的 `Info.Version`。

- 專案名稱要等於編譯出來的主檔名稱：`DemoPlugin.csproj` 要編出 `DemoPlugin.dll`。
- 打包時會載入插件，用主程式安裝時的同一套檢查看過。識別碼格式不對、需要比現在新的主程式、載入不了，都不會產生插件檔，指令印出原因，結束碼不是 0。
- 插件的識別碼、名稱、版本和 `MinimumHostVersion` 都從 `Info` 讀，不用另外寫說明檔。
- 指令會在插件檔裡產生說明檔 `desk-notifier-plugin.json`。裡面的 `folder` 是主檔名稱，例如 `DemoPlugin` 代表主檔是 `DemoPlugin.dll`。主程式安裝時另外取一個隨機的資料夾名稱，跟 `folder` 無關。
- 插件檔要公開的話，正式編譯不要產生 `.pdb`（除錯用的對照檔）。`.pdb` 會記下你電腦上的資料夾路徑，裡面有你的帳號名稱。在 `.csproj` 加 `<DebugType Condition="'$(Configuration)' == 'Release'">none</DebugType>`。

使用者在「設定」最下面打開開發者選項「允許從檔案安裝沒有簽章的插件」，再到「插件」畫面按「從檔案安裝…」，選這個檔就好。

### 版本號

版本寫在插件自己的 `.csproj`：

```xml
<Version>0.3.0</Version>
```

`Info` 的版本不要寫死，改成讀組件的版本。desk-notifier-plugins 的插件寫成 `OwnVersion.Of(typeof(MattermostPlugin))`，只取前三段。

- 組件版本是四段，例如 `0.3.0.0`。直接用的話，插件檔名和畫面都會多一段 `.0`，所以只取前三段。
- 讀版本的小函式 `OwnVersion` 放在 desk-notifier-plugins 的 `src/Shared`，不放進 `PluginSdk`。插件跑起來用的是主程式那一份 `PluginSdk`，舊版主程式沒有新加的方法，插件就載入不了。
- 忘了寫 `<Version>` 的話，.NET 給 `1.0.0`。desk-notifier-plugins 的每個插件都有一個測試擋這件事。
- 每個插件資料夾放一個 `CHANGELOG.md`，每一版一個 `## 0.3.0` 標題，下一行寫這一版改了什麼。發布指令把這一行放進插件索引，使用者在「插件」畫面看到的就是這一行。
- 每個插件資料夾放一個 `preview.json`，寫「查看可安裝插件」的小視窗要顯示的介紹，看下一節。

## 安裝之前的介紹

使用者安裝之前，在「查看可安裝插件」的小視窗看得到通知的樣子和要準備的東西。內容寫在插件資料夾的 `preview.json`，和 `.csproj` 放在一起：

```json
{
  "samples": [
    { "title": "王小明 私訊你", "body": "測試環境好了，可以看了" }
  ],
  "setup": [
    "Mattermost 的網址",
    "帳號和密碼"
  ]
}
```

- `samples` 是通知的範例，1 到 3 則。`title` 最長 100 字。`body` 最長 200 字，是一行，沒有內文就寫空字串。
- `setup` 是要準備的東西，最多 4 項，每項最長 100 字。不用準備就寫 `[]`。
- 只當純文字顯示，網址不會變成連結。不能有換行。
- 人名、專案和 email 用假的，email 用 `example.com`。
- 範例要和真的通知一樣。desk-notifier-plugins 的每個插件都有一個測試 `PreviewSamples_LookLikeRealNotifications`，用真正產生通知的程式比對。
- 不會放進插件檔。發布指令每次都讀插件 repo 現在的 `preview.json`，所以只改介紹時，不用改插件的版本，再發布一次就好。

## 發布到插件索引

官方插件放在 desk-notifier-plugins 的 GitHub Releases。主程式定時抓插件索引 `plugin-index.json`，驗過維護者的簽章，才會在「插件」畫面顯示「更新」，在「查看可安裝插件」的小視窗列出來。

### 金鑰

第一次發布前，產生簽章用的金鑰：

```text
dotnet run --project src/DeskNotifier.Release -- keygen --out D:\keys\desk-notifier-signing.pem
```

- 指令問兩次密碼，至少 12 個字。金鑰檔用這個密碼加密。
- 金鑰檔已經存在、或路徑在任何 git repo 裡，指令就不做。
- 指令印出公鑰的 Base64。把它貼進 `src/DeskNotifier.Core/Updates/SigningKeys.cs` 的清單，發一版主程式。清單裡沒有的金鑰，發布指令不會拿來簽。
- 金鑰檔和密碼要另外備份。弄丟就不能再簽，只能換鑰，換鑰的步驟在 `docs/superpowers/specs/2026-12-07-plugin-updates-design.md` 第 11 節。

### 發布

先把 desk-notifier-plugins 的 `main` 推上 GitHub，再雙擊旁邊 desk-notifier 根目錄的 `release.bat`，選「插件」。在終端機執行也可以，macOS 用這個方式：

```powershell
./release.ps1 plugins
```

先回答檢查通過後要不要設為正式版、失敗的步驟要不要自動重試一次，最後打金鑰的密碼，之後不用守著。接著打包 `src` 底下每個插件、跟目前發布的版本比對、產生新的插件索引並簽章，寫到 desk-notifier-plugins 的 `artifacts\releases\{標籤}`，上傳成 Release 草稿，再設為正式版。標籤是發布那天的日期，例如 `2026.12.11`，同一天第二次起加 `.2`。某一步失敗時會寫原因，問要不要再重試。停下來之後再執行一次，可以從那一步接著做。

- 第一次執行會問金鑰檔的路徑，之後不用再打。金鑰的密碼每次都要打。
- 第一次發布、GitHub 上還沒有任何 Release 時，加 `--first`。
- 版本沒變的插件，沿用目前已發布的插件檔。版本變大的插件，`CHANGELOG.md` 一定要有那一版的段落。版本變小會停下來。
- 每個插件都要有 `preview.json`。沒有、寫錯或太長會停下來。
- 簽章前會解開每個插件檔，找這台電腦的 Windows 帳號名稱、電腦名稱和家目錄路徑。找到就停下來，訊息會寫是哪個檔案。
- 目前發布的插件這次沒打包到，會停下來。真的要拿掉的話加 `--drop <識別碼>`。
- 設為正式版之後，會用主程式抓的網址重新下載一次，確認插件索引和插件檔都對。

### 和官方插件同一個識別碼

主程式用識別碼判斷是不是同一個插件。別人做了一個和官方插件同識別碼的插件，使用者從檔案裝了之後，「插件」畫面會提示「更新」成官方版。插件索引有簽章，換上去的一定是維護者發布的版本。自己做的插件不要用官方插件的識別碼。

手動放進 `plugins` 資料夾的開發用插件不會被提示更新。

## 約定以後怎麼變

約定是 `DeskNotifier.PluginSdk` 和 `DeskKit.Forms` 的公開型別。有插件之後只會增加，不會改掉舊的，所以舊插件不用重新編譯：

- 介面只會加上有預設實作的成員。
- `PluginInfo`、`NotificationItem`、`NotificationKind` 和 `PollResult` 只會加上有預設值的屬性。
- `PollRequest` 只會加上成員。

主程式 0.2.0 加了 `MarkDeleted` 和 `DeletedElsewhere`。0.3.0 加了 `NotificationItem.Content`。0.16.0 加了 `IPluginContext.ReadChanges` 和 `PollingNotifierPlugin.SyncReadAsync`。1.8.0 加了 `IPluginContext.TrashChanges`、`PollingNotifierPlugin.SyncTrashAsync` 和 `PollRequest.SaveCheckpoint`。1.9.0 加了 `MessageContent.Media`、`ContentAttachment.Reference`、`ContentAttachment.Checksum` 和 `LoadFileAsync`。1.11.0 加了 `SettingField.SignIn`、`SettingField.Steps` 和 `FieldChoice.Website`。1.12.0 加了 `IPluginContext.RefreshRequests` 和 `IPluginContext.RefreshFinished`。

用到新版才有的功能，就調高 `MinimumHostVersion`。使用者的主程式太舊時：

- 新的功能只用在 `RunAsync` 這類方法裡：主程式讀得到 `MinimumHostVersion`，會說「需要更新主程式」，不會執行插件。
- 建構式、`Info` 或 `Fields` 就用到新的型別或成員：舊的主程式連插件都載入不了，讀不到版本，只能說「可能要更新主程式」。
- 以後從插件清單安裝時，清單會另外寫需要的版本，載入之前就會檢查。這個現在還沒有。

每個成員會從哪個執行緒呼叫、可以丟什麼例外，都寫在 XML 註解裡，編輯器會顯示。
