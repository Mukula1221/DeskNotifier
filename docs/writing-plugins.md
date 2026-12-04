# 寫一個插件

Desk Notifier 每支援一個服務（信箱、團隊聊天、公告網站），就要有一個插件。插件是 .NET 10 的函式庫，只做一件事：連到服務，找出新內容。設定畫面、跳通知、合併、存密碼、斷線後重試，都由主程式做。

這份文件寫給第一次寫插件的人。照著做完，會有一個可以用的插件和它的測試。

> 主程式還在開發，現在還不能載入插件。可以先寫好插件，用檢查工具確認有沒有遵守約定。
>
> `DeskNotifier.PluginSdk` 也還沒有發布成套件，所以插件要先放在這個 repo 裡編譯。

## 先回答這些問題

寫程式之前，先去看服務的 API 文件，回答這些問題：

| 問題 | 寫在哪裡 |
|---|---|
| 使用者要填什麼才連得上？ | `Fields` |
| 服務會主動通知你，還是只能定時去問？ | 決定用哪一種寫法，看[定時查詢和即時連線](#定時查詢和即時連線) |
| 怎麼問「上次之後有哪些新的」？ | `PollAsync` 或 `RunAsync` |
| 用什麼記住看到哪裡？例如最後一則的編號 | checkpoint |
| 每則內容有沒有不會變的編號？ | `NotificationItem.Id` |
| 使用者點了通知，要開哪個網址？ | `NotificationItem.OpenUri` |
| 密碼錯誤的時候，服務會回傳什麼？ | 丟 `PluginSignInException` |
| 服務會不會告訴你，哪些已經在手機或網頁讀過？ | `PollResult.ReadElsewhere` 或 `MarkRead` |

checkpoint 是插件自己決定的一段文字，主程式幫你存起來，下次原樣還給你。電腦關機一個晚上，隔天就是靠 checkpoint 補上漏掉的。

## 最小的插件

公告網站只能定時去問，所以繼承 `PollingNotifierPlugin`。假設網站的 API 是這樣：

- `GET /api/announcements?after=41` 回傳第 41 則之後的公告，以及現在最新的是第幾則。
- 沒有 `after` 的話，只回傳現在是第幾則。

### 1. 建立專案

在 `samples` 底下建立 `Announcements` 資料夾，把 [`samples/DemoPlugin/DemoPlugin.csproj`](../samples/DemoPlugin/DemoPlugin.csproj) 複製進去，改名成 `Announcements.csproj`，並刪掉 `RootNamespace` 那一行。專案名稱就是 DLL 的名稱，之後安裝時，資料夾也要用一樣的名稱。

然後加進 solution：

```bash
dotnet sln DeskNotifier.slnx add samples/Announcements
```

### 2. 寫插件

`AnnouncementPlugin.cs`：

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
    // 不跟著轉址，token 才不會被送到別的伺服器
    public AnnouncementPlugin() : this(new HttpClientHandler { AllowAutoRedirect = false }, TimeProvider.System)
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

    protected override async Task<PollResult> PollAsync(FieldValues values, string? checkpoint, CancellationToken ct)
    {
        // checkpoint 是上次看到第幾則。第一次沒有，伺服器只會說現在是第幾則
        var server = values.Url("server");
        var query = checkpoint is null ? "" : $"?after={Uri.EscapeDataString(checkpoint)}";
        var reply = await AskAsync(new Uri(server, $"/api/announcements{query}"), values.Secret("token"), ct);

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
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<Reply>(ct) ?? throw new InvalidDataException("公告網站的回應是空的");
        }
        catch (HttpRequestException e)
        {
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
5. 等 `GetInterval` 的時間，再查一次。小於 10 秒會當成 10 秒。

使用者剛設定好的時候沒有 checkpoint，這一輪只記住位置，不會送通知。不然以前沒讀的舊公告會一次全部跳出來。

「測試連線」也不用寫，預設是呼叫一次 `PollAsync`。

### 3. 寫測試

測試專案要參考插件和 `src/DeskNotifier.PluginSdk.Testing`，寫法看 [`DeskNotifier.Core.Tests.csproj`](../tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj)。這裡用 xUnit，換成別的測試框架也可以。

`AnnouncementPluginTests.cs`：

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
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(PluginUnreachableException))]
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var query = request.RequestUri!.Query;
            var newest = query == "" ? 41 : int.Parse(query["?after=".Length..]) + 1;
            var items = query == ""
                ? "[]"
                : $$"""[{ "id": {{newest}}, "title": "停電通知", "text": "週五下午停電", "time": "2026-12-03T10:00:00+08:00" }]""";
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent($$"""{ "newest": {{newest}}, "items": {{items}} }""") });
        }
    }
}
```

假的伺服器和假的時間，讓測試不用連線，也不用真的等一分鐘。**不要用真的帳號寫測試。**

## 檢查工具

`PluginContractChecks` 有四個檢查，每個插件都要通過。違反的時候會丟 `PluginContractException`，訊息寫出違反哪一條、怎麼改。

| 檢查 | 確認什麼 |
|---|---|
| `CheckDescription` | `Id` 的格式、圖示和代表色讀得懂、欄位的 `Key` 不重複、`VisibleWhen` 指到存在的欄位 |
| `CheckStopsQuicklyAsync` | 取消之後，在時間內結束 |
| `CheckNeverLogsSecretsAsync` | 密碼沒有出現在 log、通知、checkpoint、選項和例外訊息 |
| `CheckCalls` | 回報過已連上和補漏完成、先送再存 checkpoint、通知的 `Id` 不是空的也沒有重複、網址是 `https` |

`CheckNeverLogsSecretsAsync` 要呼叫兩次：一次用正常的假伺服器，一次用會說密碼錯誤的。錯誤訊息最容易不小心寫出密碼。

`CheckCalls` 要給一個 `RecordingContext`。`RecordingContext` 扮演主程式，把插件的呼叫依照順序記在 `Calls`，所以也可以像上面的 `MissedAnnouncement_IsSent` 那樣，直接比對順序。

檢查工具看不出這些，要自己測：

- 「上次之後」算得對不對，有沒有漏掉或多送。
- 補漏完成之後才收到的內容，有沒有寫出密碼。
- 密碼換成 base64 之後有沒有寫出去。

## 定時查詢和即時連線

**定時查詢**：服務只能問了才回答，大部分服務都是這一種。繼承 `PollingNotifierPlugin`，像上面的例子。

**即時連線**：服務會主動把新內容送過來，例如 WebSocket。直接實作 `INotifierPlugin`，在 `RunAsync` 裡照這個順序做：

1. 連線和登入，成功後呼叫 `ReportConnected`。
2. `LoadCheckpoint` 是 null 的話，從現在開始算。不是的話，查出之後漏掉的，用 `Publish` 送出去，`IsCatchUp` 填 true。
3. 呼叫 `SaveCheckpoint`。
4. 呼叫 `CatchUpFinished`。**沒有漏掉的也要呼叫**，不然主程式不知道漏掉的送完了沒有，通知會比較晚才跳。
5. 收到新內容就 `Publish`，`IsCatchUp` 填 false，再 `SaveCheckpoint`。
6. 斷線就丟 `PluginUnreachableException`。不要自己重試，主程式會再呼叫一次 `RunAsync`，你的插件就會從第 1 步重新開始並補漏。

容易漏掉的地方：第 2 步查完到第 5 步開始收之間，也可能有新內容。所以登入後就要開始收，收到的先放著，等漏掉的補完再送。兩邊都有的那幾則只送一次，`CheckCalls` 會檢查。

完整的程式可以看 [`samples/DemoPlugin/DemoPlugin.cs`](../samples/DemoPlugin/DemoPlugin.cs)。它不連線，只送假的通知，但是呼叫的順序和真的插件一樣。

兩種寫法都要注意：

- **每次執行的狀態放在區域變數，不要放在插件物件的欄位。** 同一個物件可能同時有好幾個方法在執行，例如使用者在插件執行時按「測試連線」。
- **先 `Publish` 再 `SaveCheckpoint`。** 反過來的話，程式剛好在中間當掉，那幾則就永遠不會通知。
- **把 `CancellationToken` 傳給每一個連線和等待的呼叫。** 主程式最多等 10 秒，之後就放棄那一次。
- **舊版插件存的 checkpoint 可能看不懂。** 看不懂就當成第一次，不要丟例外。
- **使用者可能正在網頁上看。** 服務會告訴你哪些已讀的話，把 `HoldFor` 設成幾秒，這段時間內呼叫 `MarkRead` 就不會跳。

## 欄位怎麼定義

`Fields` 的每一個 `SettingField` 會變成設定畫面的一列：

| `FieldKind` | 畫面 | 怎麼讀 |
|---|---|---|
| `Text` | 輸入框 | `values.Text("key")` |
| `Url` | 輸入框，只接受 `https` | `values.Url("key")` |
| `Secret` | 密碼輸入框 | `values.Secret("key")` |
| `Choice` | 下拉選單 | `values.Text("key")` |
| `Toggle` | 勾選框 | `values.Toggle("key")` |
| `MultiChoice` | 勾選清單 | `values.List("key")` |

可以加的設定：

- `IsRequired`：必填。`Choice` 沒有設的話，使用者可以選空的。
- `Default`：預設值。勾選框要寫 `"true"`。
- `Help`：欄位下面的說明，例如去哪裡產生 token。
- `VisibleWhen`：別的欄位等於某個值才顯示。例如登入方式選「個人 token」，才顯示 token 欄位。
- `IsIdentity`：帳號一定要設。換了帳號，主程式才會忘掉舊密碼。匯出設定時，使用者也才能選擇不包含帳號。
- `LoadsChoices`：選項要從服務取得，例如頻道。另外要寫 `LoadChoicesAsync`。

`Key` 會存進設定檔，發布之後就不要改名。

## 出錯的時候

主程式看例外的型別決定怎麼做：

| 發生什麼事 | 丟什麼 | 主程式怎麼做 |
|---|---|---|
| 連不到、逾時、斷線、伺服器回傳 5xx | `PluginUnreachableException` | 顯示原因，自動重試，越等越久，最長 5 分鐘 |
| 服務明確說帳號、密碼或 token 不對 | `PluginSignInException` | 顯示原因，停下來請使用者重新輸入，**不會重試** |
| 其他 | 不用處理，讓例外丟出去 | 寫進 log，重試。連續 5 次就停止 |

- 兩種例外的訊息是給使用者看的。用白話寫，不要直接放英文的錯誤訊息，原本的例外放在第二個參數。
- 不確定是不是密碼的問題，就用 `PluginUnreachableException`。
- 不要在插件裡重試登入。很多公司的系統，密碼錯幾次就會鎖住帳號。
- `HttpClient` 逾時丟的是 `OperationCanceledException`，看起來很像主程式要停止。例子裡的 `when (!ct.IsCancellationRequested)` 就是在分辨這兩種。
- 不要用空的 `catch` 把例外吞掉。看不懂伺服器的回應就讓例外丟出去，使用者才知道插件有問題。

## 安全要注意什麼

插件拿得到使用者的密碼，也會收到陌生人寫的內容。

- **密碼和 token 只能用在連線。** 不要寫進 log、例外訊息、通知、checkpoint 或選項，這些都沒有加密。也不要放在網址的參數，網址會出現在很多地方的 log。
- **信件主旨和訊息內容不要寫進 log。** 使用者可能會把 log 傳給別人。
- **只用加密的連線，不要關掉憑證檢查。** 沒有「忽略憑證錯誤」的選項，也不要自己做一個。
- **不要跟著轉址。** 轉到別的伺服器的話，密碼可能會一起送過去。`HttpClientHandler` 要設 `AllowAutoRedirect = false`。
- **每個要求都要有時間和大小的上限。** 例子裡的 `Timeout` 和 `MaxResponseContentBufferSize` 就是。
- **只連到使用者填的伺服器。** 不要照著信件或訊息裡的網址去抓東西，例如預覽圖。
- **`OpenUri` 用使用者填的伺服器和編號組出來。** 不要直接用訊息裡的網址。主程式只打開 `https`，而且不能有帳號密碼。
- **只要讀，不要改。** 例如收信不能把信標成已讀。
- **套件越少越好。** 每個套件都能做插件能做的事，也就是讀得到使用者的密碼。
- 標題和內文不用自己處理，主程式會拿掉看不見的字元，並且限制長度（標題 200 字、內文 1000 字）。

主程式怎麼保護使用者，寫在 [SECURITY.md](../SECURITY.md)。

## 約定以後怎麼變

約定是 `DeskNotifier.PluginSdk` 和 `DeskKit.Forms` 的公開型別。有插件之後只會增加，不會改掉舊的，所以舊插件不用重新編譯：

- 介面只會加上有預設實作的成員。
- `PluginInfo`、`NotificationItem`、`NotificationKind` 和 `PollResult` 只會加上有預設值的屬性。

用到新版才有的功能，就調高 `MinimumHostVersion`。使用者的主程式太舊時，會看到「需要更新主程式」。

每個成員會從哪個執行緒呼叫、可以丟什麼例外，都寫在 XML 註解裡，編輯器會顯示。
