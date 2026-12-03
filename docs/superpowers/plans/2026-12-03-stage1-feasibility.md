# 第一階段：前提驗證 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在寫主程式之前，用兩支小程式確認五件事：帳號能不能串信箱和 Mattermost、電腦會不會擋沒有簽章的程式和插件檔、系統通知在 Windows 和 macOS 能不能用、選的技術可不可行、介面好不好看。

**Architecture:** `ConnectionProbe` 是終端機程式，由使用者自己輸入帳密，測完印出一份不含個資的報告。`ShellTrial` 是有常駐圖示的小程式，用來測系統通知，也放了可以切換外觀的介面樣張。兩支都放在 `probe/`，只用來驗證，不會變成主程式的一部分。

**Tech Stack:** C#、.NET 10、MailKit 5.0.0、Avalonia 12.2.1、Avalonia.Labs.Notifications 12.2.0、xunit.v3 4.0.3

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 4 節、第 6 節的「外觀」、第 14 節第 1 步）

## 整體分四階段

每個階段各寫一份計畫，前一階段驗收後才寫下一份，因為前面的結果會改變後面的做法。

| 階段 | 做完會有什麼 |
|---|---|
| 1. 前提驗證（這一份） | 知道哪些能做，哪些要先找 IT 或換做法 |
| 2. 主程式 | 常駐圖示、通知、通知清單、插件頁面、匯出匯入，用一個假插件示範 |
| 3. 兩個插件 | 真的收到 Mail2000 和 Mattermost 的通知，自己可以開始用 |
| 4. 發布 | 同事可以下載安裝，在程式裡裝插件和更新 |

## Global Constraints

- repo 會公開。程式、測試、文件、commit 訊息都不能出現公司名稱、公司網址、主機位址、真實帳號。範例用 `example.com`。
- 密碼只能由使用者在終端機輸入。不接受命令列參數、環境變數、設定檔，不存檔，不寫 log。agent 不輸入真實帳密，也不對公司主機嘗試登入。
- 含密碼的 record 要覆寫 `ToString()`，不能印出密碼。C# 的 record 預設會印出所有欄位。
- 登入失敗只試一次，不重試。
- 連線一律加密並驗證憑證，不提供忽略憑證錯誤的選項。
- 只讀不改。信箱用唯讀模式開啟，不把信或訊息變成已讀。
- 不吞例外。認得的連線錯誤轉成白話，不認得的往上拋。
- NuGet 只用 nuget.org。
- `TargetFramework` 是 `net10.0`，開啟 `Nullable` 和 `TreatWarningsAsErrors`。
- 介面文字和註解用繁體中文。註解只寫「為什麼」。
- commit 只能在 `feature/stage1-feasibility` 分支，一律列出檔名，不用 `git add -A`。不 push。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。

## Review Focus

1. 使用者貼上的 Mattermost 網址帶著團隊名稱，例如 `https://chat.example.com/team-a`。伺服器對錯的 API 路徑也會回 200 和一個 HTML 頁面，不能當成找到了。（Task 3）
2. 信箱沒有新信時，IMAP 查「編號 N 以後的信」仍然會回傳最後一封舊信，不能當成新信。（Task 2）
3. Mattermost 的長訊息會分成好幾段送來，中文字可能剛好被切成兩半，要接完整再解讀。（Task 3）
4. 等待期間收到自己發的訊息，或一般頻道的訊息，不能當成測試通過。（Task 3）
5. 測到一半斷線或出錯，Mattermost 的登入還是要登出，不能留在伺服器上。（Task 3）

## 檔案結構

```
desk-notifier/
  .gitignore、nuget.config、global.json、Directory.Build.props
  DeskNotifier.slnx
  probe/
    README.md                     給測試者看的操作步驟
    ConnectionProbe/              終端機測試程式
      Program.cs                  問要測什麼，依序執行，印出報告
      ProbeReport.cs              收集結果，遮掉機敏內容
      Prompt.cs                   問答和隱藏密碼輸入
      ConnectionErrors.cs         把連線錯誤轉成白話
      Mail/                       MailProbe.cs、IMailbox.cs、MailKitMailbox.cs
      Mattermost/                 MattermostProbe.cs、IMattermostClient.cs、
                                  MattermostClient.cs、PostedMessageParser.cs、
                                  WebSocketText.cs
      PluginLoadProbe.cs          測電腦會不會擋插件檔
    SamplePlugin/                 沒有簽章的假插件檔
    ConnectionProbe.Tests/
    ShellTrial/                   常駐圖示、系統通知、介面樣張的測試程式
    ShellTrial.Tests/
    make-mac-app.sh               在 Mac 上把 ShellTrial 包成 .app
  docs/stage1-results.md          實測結果
```

---

### Task 1: 建立 repo 和測試報告

**Files:**
- Create: `.gitignore`、`nuget.config`、`global.json`、`Directory.Build.props`、`DeskNotifier.slnx`
- Create: `probe/ConnectionProbe/ConnectionProbe.csproj`、`Program.cs`、`ProbeReport.cs`、`Prompt.cs`
- Test: `probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj`、`ProbeReportTests.cs`

**Interfaces:**
- Produces:

```csharp
public enum CheckOutcome { Passed, Failed, Info }
public sealed record CheckResult(string Name, CheckOutcome Outcome, string Detail);

public sealed class ProbeReport
{
    public void Hide(string sensitiveValue);
    public void Add(string name, CheckOutcome outcome, string detail);
    public IReadOnlyList<CheckResult> Results { get; }
    public bool AllPassed { get; }
    public string Render();
}

public interface IPrompt
{
    string Ask(string label);
    string AskSecret(string label);
    void Say(string message);
}
```

- [ ] **Step 1: 建立 repo，套用個人 Git 身分**

在 `desk-notifier` 資料夾執行：

```bash
git init -b main
git config --local include.path ../../.gitconfig
git switch -c feature/stage1-feasibility
git var GIT_AUTHOR_IDENT
```

Expected: 最後一行開頭是 `Mukula1221 <75602282+Mukula1221@users.noreply.github.com>`。不是的話就停下來，因為這台電腦預設用公司信箱，會被公開。

- [ ] **Step 2: 建立專案設定檔**

- `nuget.config`：`packageSources` 先 `<clear />`，再加 `https://api.nuget.org/v3/index.json`。
- `global.json`：內容是 `{ "test": { "runner": "Microsoft.Testing.Platform" } }`。少了這個設定，xunit.v3 4 在 .NET 10 SDK 上執行 `dotnet test` 會直接報錯。
- `Directory.Build.props`：`TargetFramework`、`Nullable`、`ImplicitUsings`、`TreatWarningsAsErrors`，值依 Global Constraints。
- `.gitignore`：`bin/`、`obj/`、`artifacts/`、`.vs/`、`*.user`、`.env`、`*.key`、`*.pem`。
- 測試專案：`OutputType` 是 `Exe`，套件是 `xunit.v3` 4.0.3、`xunit.runner.visualstudio` 4.0.1、`Microsoft.NET.Test.Sdk` 18.12.0。

- [ ] **Step 3: 寫會失敗的測試** `ProbeReportTests.cs`

```csharp
[Fact]
public void Render_HidesSensitiveValues_IgnoringCase()
{
    var report = new ProbeReport();
    report.Hide("mail.example.com");
    report.Add("信箱登入", CheckOutcome.Failed, "No such host: MAIL.example.com:993");

    Assert.Equal("[失敗] 信箱登入：No such host: <已遮蔽>:993", report.Render().Trim());
}

[Fact]
public void Render_HidesLongerValueFirst()
{
    var report = new ProbeReport();
    report.Hide("amy");
    report.Hide("amy@example.com");
    report.Add("x", CheckOutcome.Info, "amy@example.com");

    Assert.Equal("[資訊] x：<已遮蔽>", report.Render().Trim());
}

[Fact]
public void Hide_IgnoresEmptyValue()
{
    var report = new ProbeReport();
    report.Hide("");
    report.Add("x", CheckOutcome.Passed, "ok");

    Assert.Equal("[通過] x：ok", report.Render().Trim());
}

[Fact]
public void AllPassed_IsFalse_OnlyWhenSomethingFailed()
{
    var report = new ProbeReport();
    report.Add("a", CheckOutcome.Passed, "");
    report.Add("b", CheckOutcome.Info, "");
    Assert.True(report.AllPassed);

    report.Add("c", CheckOutcome.Failed, "");
    Assert.False(report.AllPassed);
}
```

- [ ] **Step 4: 執行測試，確認失敗**

Run: `dotnet test --project probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj`
Expected: 編譯失敗，找不到 `ProbeReport`。

- [ ] **Step 5: 實作 `ProbeReport` 和 `ConsolePrompt : IPrompt`**

`AskSecret` 逐字讀鍵盤，畫面不顯示內容，支援 Backspace。輸入被導向（不是真的終端機）時，拋出 `InvalidOperationException`，訊息是「請在終端機視窗執行」。

- [ ] **Step 6: 執行測試，確認通過**

Run: 同 Step 4
Expected: 4 個測試通過。

- [ ] **Step 7: Commit**，包含設定檔、這個 task 的程式，以及 `docs/` 底下的設計文件、計畫和 `docs/design/` 的圖。

訊息：`chore: 建立 repo 與前提驗證的報告格式`

---

### Task 2: 測信箱

**Files:**
- Create: `probe/ConnectionProbe/ConnectionErrors.cs`、`Mail/IMailbox.cs`、`Mail/MailProbe.cs`、`Mail/MailKitMailbox.cs`
- Test: `probe/ConnectionProbe.Tests/MailProbeTests.cs`、`ConnectionErrorsTests.cs`

**Interfaces:**
- Consumes: `ProbeReport`、`IPrompt`
- Produces:

```csharp
public sealed record MailSettings(string Host, int Port, string Account, string Password);
public sealed record InboxSnapshot(uint NextUid, int UnreadCount, bool SupportsIdle);
public sealed record WaitOptions(TimeSpan PollInterval, TimeSpan Timeout);

public interface IMailbox : IAsyncDisposable
{
    Task SignInAsync(MailSettings settings, CancellationToken ct);
    Task<InboxSnapshot> ReadInboxAsync(CancellationToken ct);
    Task<int> ReadNewMessagesAsync(uint fromUid, CancellationToken ct);
}

public sealed class MailProbe(IMailbox mailbox, IPrompt prompt, ProbeReport report, WaitOptions wait)
{
    public Task RunAsync(MailSettings settings, CancellationToken ct);
}

public static class ConnectionErrors
{
    // 不認得的例外回傳 null，呼叫端要往上拋
    public static string? Describe(Exception ex);
}
```

- [ ] **Step 1: 寫會失敗的測試**

`FakeMailbox` 依序回傳指定的 `InboxSnapshot`，用完後重複最後一個，並記錄 `SignInCalls` 和 `ReadInboxCalls`。`WaitOptions` 用 1 毫秒和 50 毫秒。`Outcome("名稱")` 從 `report.Results` 取出結果。

```csharp
[Fact]
public async Task WrongPassword_TriesOnce_AndStops()
{
    var mailbox = new FakeMailbox { SignInError = new MailKit.Security.AuthenticationException() };
    await Run(mailbox);

    Assert.Equal(1, mailbox.SignInCalls);
    Assert.Equal(0, mailbox.ReadInboxCalls);
    Assert.Equal(CheckOutcome.Failed, Outcome("信箱登入"));
}

[Fact]
public async Task NewMail_IsFound_AndStaysUnread()
{
    await Run(new FakeMailbox(new(100, 3, false), new(101, 4, false), new(101, 4, false)));

    Assert.Equal(CheckOutcome.Passed, Outcome("信箱登入"));
    Assert.Equal(CheckOutcome.Info, Outcome("信箱即時通知（IDLE）"));
    Assert.Equal(CheckOutcome.Passed, Outcome("收到新信"));
    Assert.Equal(CheckOutcome.Passed, Outcome("讀取後仍是未讀"));
}

[Fact]
public async Task ReadingThatMarksMailAsRead_Fails()
{
    await Run(new FakeMailbox(new(100, 3, false), new(101, 4, false), new(101, 3, false)));
    Assert.Equal(CheckOutcome.Failed, Outcome("讀取後仍是未讀"));
}

[Fact]
public async Task NoNewMail_FailsAfterTimeout()
{
    await Run(new FakeMailbox(new InboxSnapshot(100, 3, false)));
    Assert.Equal(CheckOutcome.Failed, Outcome("收到新信"));
}

[Fact]
public void OnlyNew_DropsTheOldLastMessage() =>
    Assert.Equal(new uint[] { 101, 102 }, MailKitMailbox.OnlyNew([99, 101, 102], fromUid: 100));

[Fact]
public void MailSettings_ToString_DoesNotShowPassword() =>
    Assert.DoesNotContain("s3cret", new MailSettings("mail.example.com", 993, "amy", "s3cret").ToString());
```

`ConnectionErrorsTests` 用 `[Theory]` 檢查這張表，文字要完全一致：

| 例外 | 說明 |
|---|---|
| `MailKit.Security.AuthenticationException` | `登入被拒絕：帳號或密碼錯誤，或管理員沒有開放` |
| `MailKit.Security.SslHandshakeException`、`System.Security.Authentication.AuthenticationException`、內層是後者的 `HttpRequestException` | `主機的憑證有問題` |
| `SocketException`、`IOException`、`TimeoutException`、其他 `HttpRequestException`、`WebSocketException` | `連不到主機，請確認有沒有連上公司網路或 VPN` |
| `InvalidOperationException` | `null` |

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj`
Expected: 編譯失敗，找不到 `MailProbe`。

- [ ] **Step 3: 實作**

- `MailProbe`：登入 → 讀一次收件匣 → 請使用者「從別的信箱寄一封信給自己，先不要打開信箱網頁」→ 定時查，直到 `NextUid` 變大 → 讀新信 → 再讀一次收件匣，未讀數量沒有變少才算通過。
- `MailKitMailbox`：用 `SecureSocketOptions.SslOnConnect` 連線，`FolderAccess.ReadOnly` 開啟 `Inbox`。每次 `ReadInboxAsync` 都重新開啟收件匣，`NextUid` 才會更新。伺服器沒有提供 `UidNext` 就拋出 `NotSupportedException`。
- MailKit 5 的寫法是 `client.Capabilities.Contains(ImapCapability.Idle)`，網路上的 `HasFlag` 範例是舊版。
- 讀新信只取 `UniqueId`、`Envelope`、`PreviewText`，結果只回傳封數，不印主旨和寄件人。

- [ ] **Step 4: 執行測試，確認通過**

Run: 同 Step 2
Expected: 全部通過，沒有警告。

- [ ] **Step 5: Commit**，訊息：`feat: 驗證信箱能否登入並讀到新信`

---

### Task 3: 測 Mattermost

**Files:**
- Create: `probe/ConnectionProbe/Mattermost/` 底下 5 個檔案（見檔案結構）
- Test: `MattermostClientTests.cs`、`PostedMessageParserTests.cs`、`WebSocketTextTests.cs`、`MattermostProbeTests.cs`

**Interfaces:**
- Consumes: `ProbeReport`、`IPrompt`、`WaitOptions`、`ConnectionErrors`
- Produces:

```csharp
public sealed record MattermostSettings(Uri Address, string Account, string Password);
public sealed record MattermostUser(string Id, string Roles);
public sealed record PostedMessage(string ChannelId, string ChannelType, string SenderId, bool MentionsMe);
public sealed class MattermostSignInException(string message) : Exception(message);

public interface IMattermostClient : IAsyncDisposable
{
    Task<Uri> FindServerAsync(Uri address, CancellationToken ct);
    Task<MattermostUser> SignInAsync(string account, string password, CancellationToken ct);
    Task<bool> CanCreateAccessTokenAsync(MattermostUser user, CancellationToken ct);
    Task<string> GetStatusAsync(CancellationToken ct);
    Task<int> GetUnreadCountAsync(string channelId, CancellationToken ct);
    IAsyncEnumerable<string> ListenAsync(CancellationToken ct);
    Task SignOutAsync(CancellationToken ct);
}

public static class PostedMessageParser { public static PostedMessage? Parse(string eventJson, string myUserId); }
public static class WebSocketText { public static IAsyncEnumerable<string> ReadAsync(WebSocket socket, CancellationToken ct); }
```

用到的 API（前面都加上伺服器網址）：

| 用途 | 呼叫 |
|---|---|
| 確認是 Mattermost | `GET api/v4/system/ping`，要是 JSON 而且 `status` 是 `OK` |
| 登入 | `POST api/v4/users/login`，內容 `{"login_id","password"}`。token 在回應 header `Token`，`id` 和 `roles` 在內容 |
| 能不能建立 token | `GET api/v4/config/client?format=old` 的 `EnableUserAccessTokens` 是 `"true"`，而且 `roles` 有 `system_user_access_token` 或 `system_admin` |
| 上線狀態 | `GET api/v4/users/me/status` 的 `status` |
| 未讀數量 | `GET api/v4/users/me/channels/{id}/unread` 的 `msg_count` |
| 即時訊息 | WebSocket `api/v4/websocket`，連上後送 `{"seq":1,"action":"authentication_challenge","data":{"token":"..."}}` |
| 登出 | `POST api/v4/users/logout` |

- [ ] **Step 1: 寫會失敗的測試**

`MattermostClientTests` 用假的 `HttpMessageHandler`，測試名稱和斷言：

```csharp
[Fact] // /team-a/api/v4/system/ping 回 200 text/html，根目錄回 {"status":"OK"}
public async Task FindServer_AddressWithTeamName_UsesRoot() =>
    Assert.Equal(new Uri("https://chat.example.com/"),
        await client.FindServerAsync(new Uri("https://chat.example.com/team-a"), default));

[Fact] // /mattermost/api/v4/system/ping 回 {"status":"OK"}
public async Task FindServer_ServerInSubfolder_KeepsSubfolder() =>
    Assert.Equal(new Uri("https://example.com/mattermost/"),
        await client.FindServerAsync(new Uri("https://example.com/mattermost/team-a"), default));

[Fact]
public async Task FindServer_RejectsHttp() =>
    await Assert.ThrowsAsync<ArgumentException>(() => client.FindServerAsync(new Uri("http://chat.example.com"), default));

[Fact] // 登入回 401
public async Task SignIn_Refused_TriesOnce()
{
    await Assert.ThrowsAsync<MattermostSignInException>(() => client.SignInAsync("amy", "bad", default));
    Assert.Equal(1, handler.CountOf("/api/v4/users/login"));
}

[Fact] // 登入回應的 header 是 Token: t0ken
public async Task AfterSignIn_RequestsCarryToken()
{
    await client.SignInAsync("amy", "ok", default);
    await client.GetStatusAsync(default);
    Assert.Equal("Bearer t0ken", handler.LastRequest.Headers.Authorization!.ToString());
}

[Theory]
[InlineData("true", "system_user system_user_access_token", true)]
[InlineData("true", "system_user system_admin", true)]
[InlineData("true", "system_user", false)]
[InlineData("false", "system_user system_user_access_token", false)]
public async Task CanCreateAccessToken(string serverSetting, string roles, bool expected);
```

`PostedMessageParserTests`：事件裡的 `data.post` 和 `data.mentions` 是「字串裡再包一層 JSON」。

```csharp
const string Direct = """
{"event":"posted","data":{"channel_type":"D","post":"{\"user_id\":\"bob\",\"channel_id\":\"c1\"}"}}
""";
const string Mention = """
{"event":"posted","data":{"channel_type":"O","mentions":"[\"me\"]","post":"{\"user_id\":\"bob\",\"channel_id\":\"c2\"}"}}
""";

[Fact] public void DirectMessage() => Assert.Equal(new PostedMessage("c1", "D", "bob", false), PostedMessageParser.Parse(Direct, "me"));
[Fact] public void MentionInChannel() => Assert.Equal(new PostedMessage("c2", "O", "bob", true), PostedMessageParser.Parse(Mention, "me"));
[Fact] public void OtherEvent_IsNull() => Assert.Null(PostedMessageParser.Parse("""{"event":"hello","data":{}}""", "me"));
[Fact] public void ReplyToOurRequest_IsNull() => Assert.Null(PostedMessageParser.Parse("""{"status":"OK","seq_reply":1}""", "me"));
```

`WebSocketTextTests`：假的 `WebSocket` 把「測試」的 UTF-8 bytes 切成 2 ＋ 4 兩段送出，只有第二段的 `EndOfMessage` 是 `true`。

```csharp
[Fact]
public async Task SplitChineseText_IsJoinedBeforeDecoding() =>
    Assert.Equal(["測試"], await WebSocketText.ReadAsync(socket, default).ToListAsync());
```

`MattermostProbeTests` 用假的 `IMattermostClient`：

```csharp
[Fact] // 事件順序：hello、自己發的私訊、一般頻道訊息、同事的私訊
public async Task OnlyMessagesForMe_Count()
{
    await Run(client);
    Assert.Equal(CheckOutcome.Passed, Outcome("收到即時訊息"));
    Assert.Equal("c-direct", client.UnreadAskedFor);
    Assert.Equal(CheckOutcome.Passed, Outcome("訊息仍是未讀"));
}

[Fact] // 事件只有 hello 和自己發的私訊，之後沒有新事件
public async Task NoMessageForMe_FailsAfterTimeout() { await Run(client); Assert.Equal(CheckOutcome.Failed, Outcome("收到即時訊息")); Assert.Equal(1, client.SignOutCalls); }

[Fact] // ListenAsync 拋出 WebSocketException
public async Task LostConnection_StillSignsOut() { await Run(client); Assert.Equal(CheckOutcome.Failed, Outcome("收到即時訊息")); Assert.Equal(1, client.SignOutCalls); }

[Fact] // SignInAsync 拋出 MattermostSignInException
public async Task RefusedSignIn_DoesNotSignOut() { await Run(client); Assert.Equal(CheckOutcome.Failed, Outcome("Mattermost 登入")); Assert.Equal(0, client.SignOutCalls); }

[Fact]
public void MattermostSettings_ToString_DoesNotShowPassword();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj`
Expected: 編譯失敗，找不到 `MattermostClient`。

- [ ] **Step 3: 實作**

- `FindServerAsync`：從使用者給的路徑開始試，失敗就去掉最後一段再試，直到根目錄。回傳值結尾一定有 `/`。都不是就拋出 `InvalidDataException`，訊息「這個網址找不到 Mattermost」。網址不是 `https` 時，`ArgumentException` 的訊息是「只接受 https 網址」。`MattermostProbe` 把這兩種都記成「Mattermost 登入」失敗，並附上訊息。
- `MattermostProbe`：找伺服器 → 登入 → 記錄能不能建立 token（Info，名稱「可以建立個人 token」）→ 記錄連線前的狀態 → 開始聽 → 收到 `hello` 後記錄連線後的狀態（Info，名稱「上線狀態的變化」）→ 請使用者「關掉 Mattermost 網頁，再請同事私訊你」→ 等到別人發的私訊（`D`）、群組私訊（`G`）或 @自己 → 查那個頻道的未讀數量，大於 0 才算通過。
- 登入成功後的步驟都放在 `try`，`finally` 登出。登出不能用已經取消的 `CancellationToken`。

- [ ] **Step 4: 執行測試，確認通過**

Run: 同 Step 2
Expected: 全部通過，沒有警告。

- [ ] **Step 5: Commit**，訊息：`feat: 驗證 Mattermost 能否登入並收到即時訊息`

---

### Task 4: 測插件檔，並打包成可以直接執行的檔案

**Files:**
- Create: `probe/SamplePlugin/SamplePlugin.csproj`、`SamplePlugin.cs`
- Create: `probe/ConnectionProbe/PluginLoadProbe.cs`、`probe/README.md`
- Modify: `probe/ConnectionProbe/Program.cs`、`ConnectionProbe.csproj`
- Test: `probe/ConnectionProbe.Tests/PluginLoadProbeTests.cs`

**Interfaces:**
- Consumes: Task 1 到 3 的類別
- Produces: `public static class PluginLoadProbe { public static void Run(ProbeReport report, string baseFolder); }`

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact]
public void LoadsUnsignedPlugin_AndCleansUp()
{
    var folder = Directory.CreateTempSubdirectory().FullName;
    var report = new ProbeReport();

    PluginLoadProbe.Run(report, folder);

    Assert.Equal(CheckOutcome.Passed, Assert.Single(report.Results).Outcome);
    Assert.Empty(Directory.GetFileSystemEntries(folder));
}
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginLoadProbe`。

- [ ] **Step 3: 實作 `PluginLoadProbe`**

- `SamplePlugin.Ping()` 回傳 `"pong"`。在 `ConnectionProbe.csproj` 用 `ProjectReference` 加上 `ReferenceOutputAssembly="false" OutputItemType="EmbeddedResource" LogicalName="SamplePlugin.dll"`，把它包進執行檔。
- 執行時寫到 `baseFolder` 底下的新資料夾，用可以卸載的 `AssemblyLoadContext` 載入並呼叫 `Ping()`。結果名稱是「載入沒有簽章的插件檔」。
- 載入要放在獨立且標上 `NoInlining` 的方法，卸載後重複執行 GC，檔案才刪得掉。
- `FileLoadException`、`UnauthorizedAccessException` 記成失敗，說明是「電腦擋下了插件檔」。

- [ ] **Step 4: 實作 `Program.cs`**

- 一律先跑插件檔測試，位置是使用者的 `LocalApplicationData/DeskNotifierProbe`。有 `--machine-only` 參數時只跑這一項。
- 再分別問「要測信箱嗎？(y/n)」「要測 Mattermost 嗎？(y/n)」。信箱固定用 port 993，每 15 秒查一次，最多等 5 分鐘。Mattermost 也最多等 5 分鐘。
- 使用者輸入的主機、網址、帳號、密碼都要先 `report.Hide(...)`。
- 最後印出報告，等使用者按 Enter 才關閉視窗。全部通過時 exit code 是 0，否則是 1。
- 不認得的例外記成失敗，只印例外類別名稱和 stack trace，不印訊息，因為訊息可能有主機位址。

- [ ] **Step 5: 執行測試，確認通過**

Run: 同 Step 2
Expected: 全部通過。

- [ ] **Step 6: 打包並試跑**

```bash
dotnet publish probe/ConnectionProbe -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o artifacts/probe-win
dotnet publish probe/ConnectionProbe -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -o artifacts/probe-mac
./artifacts/probe-win/ConnectionProbe.exe --machine-only
```

Expected: 兩個資料夾都有執行檔。Windows 版印出 `[通過] 載入沒有簽章的插件檔`。

- [ ] **Step 7: 寫 `probe/README.md`**

寫給不懂程式的人：怎麼執行、會問什麼、密碼不會存檔、報告可以直接貼出來。註明要用瀏覽器下載的方式把檔案給同事，用隨身碟複製不會觸發 Windows 的下載檔案檢查，測不出真實情況。

- [ ] **Step 8: Commit**，訊息：`feat: 驗證電腦是否允許未簽章的程式與插件檔`

---

### Task 5: 測常駐圖示和系統通知

**Files:**
- Create: `probe/ShellTrial/ShellTrial.csproj`、`Program.cs`、`TrialApp.cs`、`Info.plist`
- Create: `probe/make-mac-app.sh`
- Modify: `probe/README.md`

**Interfaces:**
- Consumes: 無
- Produces: 無。第二階段只參考實測結果，不沿用這支程式。

這一項只能用眼睛確認，所以沒有自動測試。

- [ ] **Step 1: 實作 ShellTrial**

- 套件：`Avalonia.Desktop` 12.2.1、`Avalonia.Themes.Fluent` 12.2.1、`Avalonia.Labs.Notifications` 12.2.0。
- 啟動時呼叫 `WithAppNotifications(...)`，關閉模式用 `ShutdownMode.OnExplicitShutdown`。
- `NativeNotificationManager.Current` 是 `null` 時，開一個視窗寫「系統通知沒有啟動」。macOS 沒有包成 `.app` 時就會這樣，而且套件不會報錯。
- 常駐圖示的選單：「跳一則通知」「更新同一則通知」「收回通知」「切換成異常圖示」「結束」。
- 點通知時，用預設瀏覽器打開 `https://example.com`，並把圖示的提示文字改成「點到了：」加上通知的 `Tag`。
- 兩種圖示用程式畫，不放圖檔。

- [ ] **Step 2: 編譯兩個系統的版本**

```bash
dotnet publish probe/ShellTrial -c Release -r win-x64 --self-contained -o artifacts/shell-win
dotnet publish probe/ShellTrial -c Release -r osx-arm64 --self-contained -o artifacts/shell-mac
```

Expected: 都成功，沒有警告。

- [ ] **Step 3: 寫 `make-mac-app.sh`**

在 Mac 上執行，參數是 `shell-mac` 資料夾。建立 `Desk Notifier Trial.app`，放入 `Info.plist`，執行檔加上執行權限，再用 `codesign --force --deep --sign -` 簽章。`Info.plist` 的 `CFBundleIdentifier` 是 `io.github.mukula1221.desknotifier.trial`，`LSUIElement` 是 `true`，程式才不會出現在 Dock。

- [ ] **Step 4: 在 Windows 逐項確認**

1. 右下角有圖示，按右鍵出現選單。
2. 「跳一則通知」會跳出通知，也會留在通知中心。
3. 「更新同一則通知」改掉原本那則，不會多一則。
4. 「收回通知」後，通知中心裡也不見了。
5. 點通知會打開瀏覽器，提示文字會改變。
6. 「切換成異常圖示」看得出差別。

- [ ] **Step 5: Commit**，訊息：`feat: 驗證常駐圖示與系統通知`

---

### Task 6: 介面樣張

**Files:**
- Create: `probe/ShellTrial/Look/Palette.cs`、`LookOptions.cs`、`LookWindow.axaml`、`LookWindow.axaml.cs`
- Modify: `probe/ShellTrial/TrialApp.cs`（選單加上「打開介面樣張」）
- Test: `probe/ShellTrial.Tests/PaletteTests.cs`、`LookImagesTests.cs`

**Interfaces:**
- Consumes: Task 5 的 `TrialApp`
- Produces:

```csharp
public enum LookStyle { Cards, Lines, Compact }
public enum AccentColor { Teal, Blue, Coral }
public enum ColorMode { System, Light, Dark }
public sealed record LookOptions(LookStyle Style, ColorMode Mode, AccentColor Accent, bool GroupBySource);

public sealed record PaletteColors(Color Background, Color Panel, Color Card, Color Text, Color Subtle,
    Color Line, Color Accent, Color AccentBackground);

public static class Palette
{
    public static PaletteColors Get(bool dark, AccentColor accent);
    public static double Contrast(Color a, Color b);
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact]
public void Contrast_BlackOnWhite_Is21() => Assert.Equal(21, Palette.Contrast(Colors.Black, Colors.White), 1);

[Theory, CombinatorialColors] // 2 種明暗 x 3 種主題色，共 6 組
public void EveryCombination_IsReadable(bool dark, AccentColor accent)
{
    var p = Palette.Get(dark, accent);
    foreach (var background in new[] { p.Background, p.Panel, p.Card })
    {
        Assert.True(Palette.Contrast(p.Text, background) >= 4.5);
        Assert.True(Palette.Contrast(p.Subtle, background) >= 4.5);
    }
    Assert.True(Palette.Contrast(p.Accent, p.AccentBackground) >= 4.5);
}
```

`CombinatorialColors` 是測試專案裡自己寫的 `DataAttribute`，列出 6 組，不另外裝套件。

`LookImagesTests` 用 `Avalonia.Headless` 12.2.1 畫出 3 種風格 x 2 種明暗，存成 `artifacts/looks/{style}-{mode}.png`，並檢查 6 個檔案都存在，而且淺色和深色的檔案內容不同。headless 要設定 `UseHeadlessDrawing = false` 並呼叫 `UseSkia()`，不然畫出來是空白的。

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project probe/ShellTrial.Tests/ShellTrial.Tests.csproj`
Expected: 編譯失敗，找不到 `Palette`。

- [ ] **Step 3: 實作**

- 顏色值照設計文件第 6 節的配色表。
- 視窗左邊是選單和插件狀態，右邊是假的通知清單，上方有四組切換：風格、明暗、主題色、排列。內容照設計文件的圖，不用真實人名。
- 顏色和間距都從同一份資源取得，切換時只換資源，不重建畫面。
- 字型是 `Microsoft JhengHei UI, PingFang TC`。文字用灰階平滑，因為預設的彩色平滑會讓小字帶一點橘色或藍色。
- 每個按鈕都能用 Tab 移動、用 Enter 或空白鍵按下，焦點要看得到外框。

- [ ] **Step 4: 執行測試，確認通過**

Run: 同 Step 2
Expected: 全部通過，`artifacts/looks` 有 6 張圖。打開圖確認文字沒有被切掉、沒有疊在一起。

- [ ] **Step 5: Commit**，訊息：`feat: 加入可切換外觀的介面樣張`

---

### Task 7: 實測並記錄結果

**Files:**
- Create: `docs/stage1-results.md`

**Interfaces:**
- Consumes: `artifacts/` 裡的執行檔、`probe/README.md`
- Produces: 第二階段計畫的依據

- [ ] **Step 1: 請使用者在自己的電腦執行 `ConnectionProbe.exe`**，自己輸入帳密，測信箱和 Mattermost，把報告貼回來。
- [ ] **Step 2: 請使用者把 `ConnectionProbe.exe` 給一位同事下載**，執行 `--machine-only`，記下有沒有跳警告、能不能繼續。
- [ ] **Step 3: 請使用者在 Mac 上執行 `make-mac-app.sh`**，照 Task 5 Step 4 的項目確認一次。圖示在上方選單列，按一下就出現選單。另外記下系統怎麼擋、怎麼放行。再執行 `probe-mac` 的 `ConnectionProbe --machine-only`，確認 macOS 也能載入插件檔。執行前要先 `chmod +x`，這個步驟寫在 `probe/README.md`。
- [ ] **Step 4: 請使用者打開介面樣張**，切換各種外觀，告訴我們預設要用哪一種、哪裡要調整。
- [ ] **Step 5: 把結果寫進 `docs/stage1-results.md`**，每一項寫通過、失敗或還沒測，不寫公司網址和帳號。
- [ ] **Step 6: 對照下表，和使用者決定下一步。** 結果和設計文件不符時，先問使用者要改哪一邊，不要自己改設計文件。

| 結果 | 下一步 |
|---|---|
| 信箱登入被拒絕 | 請使用者問信箱管理員能不能開放 IMAP。開放前不做 Mail2000 插件，其他照常 |
| 信箱讀取後變成已讀 | 停下來討論，這違反「只讀不改」 |
| Mattermost 登入失敗 | 停下來討論，Mattermost 插件做不了 |
| 不能建立個人 token | 照常進行，使用者用帳號密碼登入 |
| 同事的電腦擋下程式或插件檔 | 先找 IT 放行或購買憑證，再決定要不要進第二階段 |
| 某個系統的通知不能用 | 第二階段開始前，先換通知套件並重測 Task 5 |
| 介面樣張不滿意 | 先調整樣張，使用者滿意後才寫第二階段計畫 |
| 沒有 Mac 可以測 | 由使用者決定：先做 Windows 並承擔 macOS 可能要重做的風險，或先找到 Mac |

- [ ] **Step 7: Commit**，訊息：`docs: 記錄前提驗證的結果`
