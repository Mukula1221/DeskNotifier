# Mattermost 插件 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在新的本機 repo `desk-notifier-plugins` 做出 Mattermost 插件：私訊、@你、追蹤的討論串回覆、指定頻道的訊息 5 秒內跳通知，漏掉的照同一套規則補上，在網頁看過的自動收回。

**Architecture:**
- 判斷規則全部是純函式，不碰網路：
  - `MentionDetector` 判斷「有沒有提到你」。
  - `MessageClassifier` 判斷一則訊息歸成哪一種，或不跳。
  - `NotificationFactory` 組出 `NotificationItem`。
- 連線分兩塊，都有介面，測試時換成假的：
  - `IMattermostApi` 是 REST。
  - `IEventStream` 是 WebSocket 事件。
- `MattermostRunner` 照 `docs/writing-plugins.md` 的即時連線順序串起來：登入、連 WebSocket、補漏、送出、收回、存 checkpoint。`MattermostPlugin` 只負責 `INotifierPlugin` 的介面和沿用 token。

**Tech Stack:** C# / .NET 10、`System.Net.Http`、`System.Net.WebSockets.ClientWebSocket`、`System.Text.Json`、xunit.v3（Microsoft.Testing.Platform）、`DeskNotifier.PluginSdk`、`DeskNotifier.PluginSdk.Testing`、`Microsoft.Extensions.TimeProvider.Testing`。

**Spec:** `desk-notifier/docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md`（總設計是 `desk-notifier/docs/superpowers/specs/2026-12-03-desk-notifier-design.md`，寫插件的規則在 `desk-notifier/docs/writing-plugins.md`）

**開始前：** 設計文件第 3 節要求先確認「即時收到訊息」。使用者 2026-12-07 跑 `artifacts/probe-win/ConnectionProbe.exe` 已經通過（記在 `docs/stage1-results.md`）。「收到後仍是未讀」要別人傳訊息才測得出來，排在 Task 8 的驗收文件裡。

以下路徑以 `Tools\Deskkit\` 為根，例如 `desk-notifier-plugins/src/Mattermost/...`。

## Global Constraints

- 畫面和通知的文字一字不改，照設計文件和本計畫寫。
- 插件只參考 `DeskNotifier.PluginSdk`（會一起帶進 `DeskKit.Forms`）和 .NET 內建的東西。執行時不用任何 NuGet 套件。測試專案可以用 `Directory.Packages.props` 列的套件。
- repo 裡的網址一律用 `example.com`，不能出現公司的網址、帳號或真的訊息。
- 密碼、token、訊息內容不能出現在 checkpoint、log、例外訊息和測試的輸出裡。log 只寫識別碼和 HTTP 狀態碼。
- 只接受 `https`。`HttpClient` 不跟著轉址（`AllowAutoRedirect = false`），不然密碼會送到使用者沒填過的網址。
- 不提供忽略憑證錯誤的選項。
- 不改 `desk-notifier` 和 `deskkit` 的程式。覺得一定要改 PluginSdk 時，停下來回報，不要自己改。只有 Task 8 在 `desk-notifier/docs/` 加一份驗收文件。
- 不碰 `desk-notifier/artifacts/app-win`、正在跑的 Desk Notifier、`%LOCALAPPDATA%\DeskNotifier`、Windows 認證管理員，也不連真的 Mattermost。
- 程式碼註解和文件用繁體中文，照 CLAUDE.md 的註解規則寫：只寫「為什麼」、反直覺的處理、陷阱。
- git 一律用 `git -c safe.directory=*`。分支 `feature/mattermost-plugin`。commit 只 add 列出的檔案，不用 `git add -A`，訊息結尾加 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。作者沿用這台電腦的 git 設定，應該是 `Mukula1221`；不是的話停下來回報。
- 跑測試：在 `desk-notifier-plugins` 執行 `dotnet test DeskNotifier.Plugins.slnx`，全部要過。

## Review Focus

1. 使用者貼的是瀏覽器網址，後面帶著團隊名稱，例如 `https://chat.example.com/myteam/channels/town-square`：照樣找到 Mattermost（Task 3）。
2. 補漏查到的訊息，WebSocket 在補漏期間也收到了：只送一次（Task 7，`PluginContractChecks.CheckCalls`）。
3. checkpoint 是 40 天前的，或是看不懂的內容（舊版、手改、空字串）：前者只補最近 30 天，後者當成第一次，都不丟例外（Task 7）。
4. 寄件人沒有姓名也沒有暱稱（機器人），或已經被刪掉、查使用者回 404：標題改用帳號名稱，查不到就用 `posted` 事件的 `sender_name` 或「有人」，不讓整個插件出錯（Task 5、Task 7）。
5. 執行中 token 過期，重新登入又被拒：只重新登入一次，然後丟 `PluginSignInException`，不會一直試（Task 7）。

---

### Task 1: 新 repo 和插件骨架

**Files:**
- Create: `desk-notifier-plugins/.gitignore`（`bin/`、`obj/`、`TestResults/`、`artifacts/`、`.superpowers/`）
- Create: `desk-notifier-plugins/global.json`、`nuget.config`：內容和 `desk-notifier` 的一樣
- Create: `desk-notifier-plugins/Directory.Build.props`：照 `desk-notifier/Directory.Build.props`，拿掉 Avalonia 的那一行註解和 `DebugType`
- Create: `desk-notifier-plugins/Directory.Packages.props`：`Microsoft.Extensions.TimeProvider.Testing` 11.0.1、`Microsoft.NET.Test.Sdk` 18.12.0、`xunit.runner.visualstudio` 4.0.1、`xunit.v3` 4.0.3
- Create: `desk-notifier-plugins/Directory.Build.targets`：照 desk-notifier 的 `FindDeskKit`，在還原前檢查 `../desk-notifier/src/DeskNotifier.PluginSdk/DeskNotifier.PluginSdk.csproj` 和 `../deskkit/src/DeskKit.Forms/DeskKit.Forms.csproj` 在不在，不在就用中文報錯
- Create: `desk-notifier-plugins/DeskNotifier.Plugins.slnx`：自己的兩個專案，加上 `../desk-notifier/src/DeskNotifier.PluginSdk`、`../desk-notifier/src/DeskNotifier.PluginSdk.Testing`、`../deskkit/src/DeskKit.Forms`。原因照 desk-notifier 的 slnx 註解：不在 solution 裡的專案，編譯 Release 時還是會用 Debug
- Create: `desk-notifier-plugins/README.md`：這個 repo 放什麼、要和 `desk-notifier`、`deskkit` 放在同一層、怎麼測試、怎麼打包（Step 6 的指令）
- Create: `desk-notifier-plugins/LICENSE`：和 desk-notifier 的一樣
- Create: `desk-notifier-plugins/src/Mattermost/Mattermost.csproj`：`AssemblyName` 和 `RootNamespace` 都是 `DeskNotifier.Plugins.Mattermost`，`InternalsVisibleTo` 測試專案
- Create: `desk-notifier-plugins/src/Mattermost/MattermostPlugin.cs`
- Create: `desk-notifier-plugins/tests/Mattermost.Tests/Mattermost.Tests.csproj`：寫法照 `desk-notifier/tests/DeskNotifier.Core.Tests` 的 csproj，參考插件專案、PluginSdk、PluginSdk.Testing
- Test: `desk-notifier-plugins/tests/Mattermost.Tests/MattermostPluginTests.cs`

**Interfaces:**
- Produces: `public sealed class MattermostPlugin : INotifierPlugin`，有 public 的無參數建構子（主程式用它建立）。
- Produces: 欄位的 `Key`，後面的 task 都用這幾個：

| Key | Label | Kind | 其他 |
|---|---|---|---|
| `server` | 伺服器網址 | `Url` | `IsRequired` |
| `account` | 帳號 | `Text` | `IsRequired`、`IsIdentity`、`Help` = 「工具開著時，Mattermost 會顯示你在線上。手機推播設成只有離線時才推，就會收不到。」 |
| `password` | 密碼 | `Secret` | `IsRequired` |
| `threads` | 討論串有新回覆時通知 | `Toggle` | `Default = "true"` |
| `channels` | 這些頻道的每則訊息都通知 | `MultiChoice` | `LoadsChoices` |

- Produces: `Info` = `new("mattermost", "Mattermost", "Mattermost 有人私訊你、提到你，或回覆你追蹤的討論串時跳通知。", new Version(0, 1, 0), new Version(0, 1, 0), <圖示>, <代表色>)`。圖示和代表色由實作者選，圖示要是 24x24 的 SVG path。
- 這個 task 裡 `TestConnectionAsync`、`LoadChoicesAsync`、`RunAsync` 先丟 `NotImplementedException`，Task 3 和 Task 7 再補。

- [ ] **Step 1: 建 repo**

```bash
mkdir desk-notifier-plugins && cd desk-notifier-plugins
git init -b feature/mattermost-plugin
```

- [ ] **Step 2: 寫失敗的測試**

```csharp
[Fact] public void Description_PassesContractChecks() => PluginContractChecks.CheckDescription(new MattermostPlugin());

[Fact] public void Fields_AreTheAgreedKeysInOrder() =>
    Assert.Equal(["server", "account", "password", "threads", "channels"], new MattermostPlugin().Fields.Select(f => f.Key));

[Fact] public void Account_IsIdentityAndWarnsAboutOnlineStatus()
{
    var account = new MattermostPlugin().Fields.Single(f => f.Key == "account");
    Assert.True(account.IsIdentity);
    Assert.Equal("工具開著時，Mattermost 會顯示你在線上。手機推播設成只有離線時才推，就會收不到。", account.Help);
}

[Fact] public void Threads_IsOnByDefault() => Assert.Equal("true", new MattermostPlugin().Fields.Single(f => f.Key == "threads").Default);

// 設計文件第 10 節：插件只能參考 PluginSdk
[Fact] public void Plugin_ReferencesOnlyTheSdkAndDotNet()
{
    var names = typeof(MattermostPlugin).Assembly.GetReferencedAssemblies().Select(a => a.Name!);
    Assert.All(names, n => Assert.True(
        n is "DeskNotifier.PluginSdk" or "DeskKit.Forms" || n.StartsWith("System") || n is "netstandard" or "mscorlib", n));
}
```

- [ ] **Step 3: 跑測試確認失敗**

Run: `dotnet test DeskNotifier.Plugins.slnx`
Expected: 編譯失敗，找不到 `MattermostPlugin`。

- [ ] **Step 4: 寫 `MattermostPlugin` 的 `Info` 和 `Fields`**

- [ ] **Step 5: 跑測試確認通過**

Run: `dotnet test DeskNotifier.Plugins.slnx`
Expected: 5 個全過。

- [ ] **Step 6: 確認打包得出來**

Run（在 `desk-notifier-plugins`）：`dotnet run --project ../desk-notifier/src/DeskNotifier.PluginPack -- src/Mattermost/Mattermost.csproj --output artifacts`
Expected: 結束碼 0，`artifacts` 裡有一個 `.dnplugin` 檔。打包會載入插件做檢查，`Info` 不對的話這裡會失敗。

- [ ] **Step 7: Commit**

```bash
git add .gitignore global.json nuget.config Directory.Build.props Directory.Packages.props Directory.Build.targets DeskNotifier.Plugins.slnx README.md LICENSE src/Mattermost/Mattermost.csproj src/Mattermost/MattermostPlugin.cs tests/Mattermost.Tests/Mattermost.Tests.csproj tests/Mattermost.Tests/MattermostPluginTests.cs
git commit -m "feat: 插件 repo 和 Mattermost 插件的設定欄位"
```

---

### Task 2: 查證 Mattermost 11.9.1 的行為

設計文件標【未驗證】的地方，後面的 task 都要靠這份紀錄。這個 task 不寫程式。

**Files:**
- Create: `desk-notifier-plugins/docs/mattermost-server-notes.md`

**做法：**
- 讀 Mattermost 在 GitHub 上 `v11.9.1` 這個 tag 的原始碼。用網頁讀 `https://github.com/mattermost/mattermost/blob/v11.9.1/...` 或 `raw.githubusercontent.com` 的同一個路徑，不要 clone 整個 repo。
- 每一題寫：結論、根據（檔案路徑和行號，附 v11.9.1 的連結）、對插件的影響。找不到根據的寫「查不到」，照設計文件的預設做法，並標出來。

**要回答的題目：**

1. 判斷「提到你」的規則。逐條對設計文件第 7 節，包含：
   - `@帳號名稱`、`mention_keys`、`first_name`、`channel`、`ignore_channel_mentions` 各怎麼比對。
   - 要不要分大小寫、字的邊界怎麼算（例如 `@ming.` 和 `ming@example.com` 算不算）。
   - 程式碼區塊和行內程式碼怎麼排除。
   - `@here` 有沒有其他條件。
   - 寫成可以照著實作的規則，附原始碼裡的測試案例當例子。
2. 靜音：
   - 頻道靜音的欄位和值。
   - 靜音的私訊和群組私訊，網頁版和桌面版跳不跳通知。
   - 靜音頻道裡你追蹤的討論串有新回覆，跳不跳。
3. 收合回覆（討論串回覆不出現在頻道裡）：
   - 插件怎麼知道使用者現在是開還是關（伺服器設定加使用者偏好）。
   - 看過討論串時推送哪個 WebSocket 事件、資料長什麼樣。
   - 用哪支 REST API 查討論串的已讀時間和「是不是追蹤者」。
   - 伺服器把收合回覆設成停用時，還記不記追蹤者。
4. `posted` 事件：`data` 有哪些欄位，特別是 `mentions`、`followers`、`channel_type`、`channel_display_name`、`sender_name`、`team_id`。哪些是字串裡包 JSON。
5. 其他要處理的事件：`channel_viewed`、`post_deleted`，還有使用者通知設定、頻道成員通知設定、偏好改變時各推哪個事件。
6. REST API：
   - 列出使用者所有團隊的頻道，加上私訊和群組私訊（一支還是要分團隊查）。
   - 查自己在每個頻道的成員資料（`last_viewed_at`、`notify_props`）。
   - 查某頻道某時間之後的訊息、一頁最多幾則、怎麼分頁。
   - 依識別碼查使用者。
   - 登出。
   - 錯誤回應的格式，`Accept-Language: zh-TW` 時 `message` 是不是中文。
7. 訊息網址 `/{團隊名稱}/pl/{訊息識別碼}`：私訊和群組私訊的訊息，用任一個團隊的名稱，網頁版能不能打開。不能的話，私訊的網址要怎麼組。
8. 系統訊息：`type` 是不是都以 `system_` 開頭。有沒有不是 `system_` 開頭、但也不該跳的種類。

- [ ] **Step 1: 逐題查證，寫進 `docs/mattermost-server-notes.md`**
- [ ] **Step 2: 對照設計文件，把「和設計文件不一樣」的地方集中寫在檔案最前面的「和設計文件不同的地方」一節。沒有就寫「沒有」**
- [ ] **Step 3: Commit**

```bash
git add docs/mattermost-server-notes.md
git commit -m "docs: Mattermost 11.9.1 的通知相關行為"
```

---

### Task 3: REST 連線、測試連線、列出頻道

**Files:**
- Create: `src/Mattermost/Api/IMattermostApi.cs`、`src/Mattermost/Api/MattermostApi.cs`、`src/Mattermost/Api/Models.cs`
- Create: `src/Mattermost/Api/MattermostErrors.cs`（把例外翻成給使用者看的中文，從 `desk-notifier/probe/ConnectionProbe/ConnectionErrors.cs` 改寫，拿掉 MailKit 的部分）
- Modify: `src/Mattermost/MattermostPlugin.cs`（`TestConnectionAsync`、`LoadChoicesAsync`）
- Test: `tests/Mattermost.Tests/Api/MattermostApiTests.cs`、`tests/Mattermost.Tests/MattermostPluginTests.cs`、`tests/Mattermost.Tests/Fakes/FakeHttpHandler.cs`

**Interfaces:**
- Consumes: Task 1 的欄位 Key；Task 2 筆記第 6 題的 API 路徑和分頁方式。
- Produces（`internal`，命名空間 `DeskNotifier.Plugins.Mattermost.Api`）：

```csharp
internal sealed record Me(string Id, string Username, string FirstName, string LastName, string Nickname, MentionSettings Mentions);
internal sealed record User(string Id, string Username, string FirstName, string LastName, string Nickname);
internal sealed record Team(string Id, string Name);
internal sealed record Channel(string Id, string TeamId, string Type, string Name, string DisplayName, long LastPostAt); // Type: "O" "P" "D" "G"
internal sealed record ChannelMember(string ChannelId, long LastViewedAt, bool IsMuted, string IgnoreChannelMentions);
internal sealed record Post(string Id, string ChannelId, string RootId, string UserId, string Message, string Type, long CreateAt, bool HasFiles);
internal sealed record ThreadState(string RootId, bool IsFollowing, long LastViewedAt);
internal sealed record MentionSettings(IReadOnlyList<string> Keys, bool FirstNameCounts, bool ChannelWideCounts);

internal interface IMattermostApi
{
    Uri Server { get; }
    string? Token { get; set; }
    Task<Me> SignInAsync(string account, string password, CancellationToken ct);   // 成功時設定 Token
    Task<Me> GetMeAsync(CancellationToken ct);
    Task SignOutAsync(CancellationToken ct);
    Task<IReadOnlyList<Team>> GetTeamsAsync(CancellationToken ct);
    Task<IReadOnlyList<Channel>> GetMyChannelsAsync(CancellationToken ct);         // 所有團隊加私訊、群組私訊，不重複
    Task<IReadOnlyList<ChannelMember>> GetMyChannelMembersAsync(CancellationToken ct);
    Task<IReadOnlyList<Post>> GetPostsSinceAsync(string channelId, long sinceMs, CancellationToken ct); // 自己分頁，每頁最多 200 則，舊的在前
    Task<User> GetUserAsync(string userId, CancellationToken ct);
    Task<ThreadState?> GetThreadAsync(string rootId, CancellationToken ct);          // 主機沒有這個討論串的紀錄時回傳 null
    Task<bool> IsCollapsedThreadsOnAsync(CancellationToken ct);                      // 依 Task 2 第 3 題
}

internal static class MattermostApiFactory
{
    // 使用者常貼瀏覽器的網址，後面帶團隊名稱，照 probe 的 FindServerAsync 從最長的路徑往回試
    public static Task<IMattermostApi> ConnectAsync(Uri address, HttpMessageHandler handler, CancellationToken ct);
}

internal sealed class MattermostUnauthorizedException : Exception;  // 主機回 401，Task 7 用來判斷要不要重新登入
```

- `MattermostErrors.Describe(Exception) → string?`：不認得的例外回傳 null，呼叫端要往上拋。文字：
  - 憑證錯誤：「主機的憑證有問題」
  - 連不到、逾時、DNS 失敗、WebSocket 斷線：「連不到主機，請確認有沒有連上公司網路或 VPN」
  - 5xx：「主機暫時無法使用（HTTP {狀態碼}）」
- 對外的例外：
  - 登入時帳號或密碼錯誤：丟 `PluginSignInException("帳號或密碼錯誤")`。
  - 帳號被停用、被鎖住等其他登入被拒：丟 `PluginSignInException`，原因用主機回應的 `message`（送 `Accept-Language: zh-TW`）。
  - 找不到 Mattermost：丟 `PluginUnreachableException("這個網址不是 Mattermost")`。會轉址時改用「這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址」。
  - `Describe` 認得的：丟 `PluginUnreachableException(Describe(ex), ex)`。
  - 其他照原樣往上拋。
- `TestConnectionAsync`：只登入、讀一次 `GetMeAsync`、再登出，不連 WebSocket，不寫 token 快取（Task 7 的快取）。
- `LoadChoicesAsync("channels", …)`：
  - 登入，列出頻道，只留 `Type` 是 `O` 或 `P` 的，登出。
  - `FieldChoice(Value = 頻道識別碼, Label = 顯示名稱)`。照顯示名稱排序，比較方式用 `StringComparer.Create(CultureInfo.GetCultureInfo("zh-TW"), ignoreCase: true)`。
  - 加入好幾個團隊、而且顯示名稱重複時，Label 寫成「{顯示名稱}（{團隊名稱}）」。
  - 其他 `fieldKey` 丟 `ArgumentException`，和示範插件一樣。

- [ ] **Step 1: 寫失敗的測試**（`FakeHttpHandler` 照路徑回傳寫好的 JSON，並記下收到的要求）

```csharp
[Fact] public async Task Connect_AddressWithTeamPath_FindsServerRoot()      // https://chat.example.com/myteam/channels/town-square → Server == https://chat.example.com/
[Fact] public async Task Connect_Redirect_IsNotFollowed()                    // 回 302 → PluginUnreachableException，訊息是「這個網址會轉到別的地方…」，handler 沒收到轉址後的網址
[Fact] public async Task Connect_HtmlPage_IsNotMattermost()                  // 每條路徑都回 200 text/html → 「這個網址不是 Mattermost」
[Fact] public async Task Connect_HttpAddress_IsRejected()                    // http:// → PluginUnreachableException，handler 沒收到任何要求
[Fact] public async Task SignIn_WrongPassword_ThrowsSignInOnce()             // 401 → PluginSignInException("帳號或密碼錯誤")，login 只被呼叫 1 次
[Fact] public async Task SignIn_Deactivated_UsesServerMessage()              // 401，body 的 id 不是 invalid credentials，message 是「帳號已停用」 → 原因就是「帳號已停用」
[Fact] public async Task SignIn_SendsChineseAcceptLanguage()
[Fact] public async Task Calls_AfterSignIn_SendBearerToken()
[Fact] public async Task Call_Returns401_ThrowsUnauthorized()                // GetMeAsync 回 401 → MattermostUnauthorizedException
[Fact] public async Task Call_Returns503_IsUnreachableWithStatus()           // → PluginUnreachableException("主機暫時無法使用（HTTP 503）")
[Fact] public async Task PostsSince_MoreThanOnePage_ReturnsAllOldestFirst()  // 第一頁 200 則、第二頁 5 則 → 205 則，CreateAt 遞增
[Fact] public async Task MyChannels_SameDirectChannelInTwoTeams_ListedOnce()
[Fact] public async Task TestConnection_SignsInReadsMeAndSignsOut()          // 要求順序：ping、login、users/me、logout
[Fact] public async Task LoadChoices_OnlyPublicAndPrivateChannels_SortedByName()
[Fact] public async Task LoadChoices_DuplicateNameAcrossTeams_AddsTeamName()  // Label「測試環境（團隊甲）」
[Fact] public async Task LoadChoices_UnknownField_Throws()
[Fact] public async Task Errors_NeverContainPasswordOrToken()                // 每一種失敗的例外訊息都不含測試用的密碼和 token
```

- [ ] **Step 2: 跑測試確認失敗**（`dotnet test DeskNotifier.Plugins.slnx`，編譯失敗）
- [ ] **Step 3: 寫 `MattermostApi`、`MattermostApiFactory`、`MattermostErrors`，補 `TestConnectionAsync`、`LoadChoicesAsync`**
  - `HttpClient` 用 `new HttpClientHandler { AllowAutoRedirect = false }`，`Timeout` 30 秒，和 probe 一樣。
  - 讓測試換得掉 handler：`MattermostPlugin` 加一個 `internal` 建構子，收 `Func<HttpMessageHandler>`。
- [ ] **Step 4: 跑測試確認通過**
- [ ] **Step 5: Commit**

```bash
git add src/Mattermost/Api/IMattermostApi.cs src/Mattermost/Api/MattermostApi.cs src/Mattermost/Api/Models.cs src/Mattermost/Api/MattermostErrors.cs src/Mattermost/MattermostPlugin.cs tests/Mattermost.Tests/Api/MattermostApiTests.cs tests/Mattermost.Tests/MattermostPluginTests.cs tests/Mattermost.Tests/Fakes/FakeHttpHandler.cs
git commit -m "feat: Mattermost 插件可以測試連線和列出頻道"
```

---

### Task 4: 判斷「提到你」

**Files:**
- Create: `src/Mattermost/Rules/MentionDetector.cs`
- Test: `tests/Mattermost.Tests/Rules/MentionDetectorTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `Me`、`MentionSettings`；Task 2 筆記第 1 題。
- Produces: `internal static bool MentionDetector.MentionsMe(string message, Me me, bool channelWideAllowed)`。
  - `channelWideAllowed` 由呼叫端算好：`me.Mentions.ChannelWideCounts` 和頻道的 `IgnoreChannelMentions` 合起來的結果，算法照 Task 2 筆記。
  - 只判斷文字，不管私訊、靜音、討論串。

- [ ] **Step 1: 寫失敗的測試**。規則和例子以 Task 2 筆記為準。筆記和下面的例子對不上時照筆記，並在報告寫出改了哪幾個。

```csharp
[Theory]
[InlineData("@ming 幫我看一下", true)]
[InlineData("@MING 幫我看一下", true)]                 // 不分大小寫
[InlineData("@ming. 好了", true)]                      // 後面接標點
[InlineData("寄到 ming@example.com", false)]           // email 不算
[InlineData("@mingwang 你好", false)]                  // 別人的帳號開頭一樣
[InlineData("`@ming`", false)]                         // 行內程式碼
[InlineData("```\n@ming\n```", false)]                 // 程式碼區塊
public void Username(string message, bool expected) => Assert.Equal(expected, MentionDetector.MentionsMe(message, Ming(), channelWideAllowed: true));

[Fact] public void CustomKeyword_Counts()               // Keys = ["上線"]，「今晚上線」照筆記的字邊界規則決定
[Fact] public void FirstName_CountsOnlyWhenEnabled()    // FirstNameCounts false →「小明 你好」不算；true → 算
[Theory]
[InlineData("@channel 開會了")] [InlineData("@all 開會了")] [InlineData("@here 開會了")]
public void ChannelWide_FollowsSetting(string message)  // channelWideAllowed true → 算；false → 不算
[Fact] public void EmptyMessage_IsNotAMention()
```

- [ ] **Step 2: 跑測試確認失敗**
- [ ] **Step 3: 照 Task 2 筆記寫 `MentionsMe`**，註解寫出對應的 Mattermost 原始碼檔名，之後 Mattermost 改版時才找得到
- [ ] **Step 4: 跑測試確認通過**
- [ ] **Step 5: Commit**

```bash
git add src/Mattermost/Rules/MentionDetector.cs tests/Mattermost.Tests/Rules/MentionDetectorTests.cs
git commit -m "feat: 照 Mattermost 的規則判斷訊息有沒有提到你"
```

---

### Task 5: 訊息歸類和通知內容

**Files:**
- Create: `src/Mattermost/Rules/MessageClassifier.cs`、`src/Mattermost/Rules/NotificationFactory.cs`
- Test: `tests/Mattermost.Tests/Rules/MessageClassifierTests.cs`、`tests/Mattermost.Tests/Rules/NotificationFactoryTests.cs`

**Interfaces:**
- Consumes: Task 3 的 models；Task 4 的 `MentionDetector`；Task 2 筆記第 2、7、8 題。
- Produces:

```csharp
internal enum MessageCategory { Direct, Group, Mention, ThreadReply, WatchedChannel }

internal sealed record MessageFacts(
    Post Post, Channel Channel, ChannelMember Member, Me Me,
    bool IsFollowingThread,                 // 這則是回覆，而且使用者追蹤那個討論串
    bool ThreadRepliesEnabled,              // 欄位 threads
    IReadOnlySet<string> WatchedChannelIds); // 欄位 channels

internal static class MessageClassifier
{
    public static MessageCategory? Classify(MessageFacts facts);   // null = 不跳
}

internal static class NotificationFactory
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(3);
    public static NotificationItem Create(Post post, Channel channel, MessageCategory category,
        string senderName, Uri openUri, bool isCatchUp);
    public static string SenderName(User? user, string? fallback);   // 姓名 → 暱稱 → 帳號名稱 → fallback → 「有人」
    public static Uri OpenUri(Uri server, string teamName, string postId);   // {server}/{team}/pl/{postId}，依 Task 2 第 7 題調整私訊
}
```

- `Classify` 的規則（判斷順序就是這個）：
  1. 自己發的、`type` 是系統訊息（Task 2 第 8 題）的 → null。
  2. 靜音（`Member.IsMuted`）的：頻道在 `WatchedChannelIds` 裡，而且這則不是討論串回覆 → `WatchedChannel`。其他 → null。私訊和群組私訊、討論串回覆照 Task 2 第 2 題，和網頁版一樣。
  3. `Channel.Type == "D"` → `Direct`；`"G"` → `Group`。
  4. `MentionDetector.MentionsMe` 是 true → `Mention`。`channelWideAllowed` 在這裡用 `Me.Mentions.ChannelWideCounts` 和 `Member.IgnoreChannelMentions` 算，算法照 Task 2 第 1 題。
  5. 是回覆（`RootId` 不是空的）、`IsFollowingThread`、`ThreadRepliesEnabled` → `ThreadReply`。
  6. 不是回覆、頻道在 `WatchedChannelIds` 裡 → `WatchedChannel`。
  7. 其他 → null。
- `Create` 的標題、種類，一字不改：

| category | Title | Kind |
|---|---|---|
| Direct | 「{寄件人} 私訊你」 | `new("則", "私訊")` |
| Group | 「{寄件人} 在群組私訊」 | `new("則", "私訊")` |
| Mention | 「{寄件人} 在 {頻道顯示名稱} 提到你」 | `new("則", "提到你")` |
| ThreadReply | 「{寄件人} 在 {頻道顯示名稱} 回覆討論串」 | `new("則", "討論串回覆")` |
| WatchedChannel | 「{寄件人} 在 {頻道顯示名稱}」 | `new("則", "頻道訊息")` |

  - `Id` = 訊息識別碼。`Body` = `Message`。`Message` 只有空白而且 `HasFiles` 時，`Body` 是「傳了檔案」。
  - `Time` 用 `CreateAt` 換算。
  - `IsCatchUp` 是 false 時 `HoldFor = Hold`，true 時 0。
  - 主程式會在標題前面加「{插件名稱}：」（`desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.cs` 第 560 行），插件不要自己加。

- [ ] **Step 1: 寫失敗的測試**

```csharp
[Fact] public void OwnMessage_IsIgnored()
[Fact] public void SystemMessage_IsIgnored()                     // type "system_join_channel"
[Fact] public void DirectMessage_IsDirect()
[Fact] public void GroupMessage_IsGroup()
[Fact] public void DirectThatMentionsMe_IsStillDirect()          // 一則只歸一種，私訊優先
[Fact] public void MentionInThreadReply_IsMention()              // 提到你優先於討論串回覆
[Fact] public void FollowedThreadReply_IsThreadReply()
[Fact] public void FollowedThreadReply_SettingOff_IsIgnored()
[Fact] public void UnfollowedThreadReply_IsIgnored()
[Fact] public void WatchedChannelRootPost_IsWatchedChannel()
[Fact] public void WatchedChannelThreadReply_FollowsThreadRules() // 設計文件第 6 節第 7 條：沒追蹤 → null
[Fact] public void MutedChannelMention_IsIgnored()
[Fact] public void MutedButWatchedChannel_RootPost_IsWatchedChannel()
[Fact] public void MutedDirect_FollowsServerNotes()              // 預期值照 Task 2 第 2 題
[Fact] public void PlainChannelMessage_IsIgnored()

[Fact] public void Title_ForEachCategory_IsExactText()           // 五種各斷言一次，寄件人「小明」、頻道「測試環境」
[Fact] public void FilesOnly_BodySaysSentFiles()                 // Message "" + HasFiles → Body「傳了檔案」
[Fact] public void Live_HoldsThreeSeconds_CatchUp_DoesNot()
[Fact] public void SenderName_FallsBackInOrder()                 // 姓名 → 暱稱 → 帳號 → fallback → 「有人」
[Fact] public void OpenUri_IsPermalink()                         // https://chat.example.com/ + team-a + p1 → https://chat.example.com/team-a/pl/p1
```

- [ ] **Step 2: 跑測試確認失敗**
- [ ] **Step 3: 寫 `MessageClassifier`、`NotificationFactory`**
- [ ] **Step 4: 跑測試確認通過**
- [ ] **Step 5: Commit**

```bash
git add src/Mattermost/Rules/MessageClassifier.cs src/Mattermost/Rules/NotificationFactory.cs tests/Mattermost.Tests/Rules/MessageClassifierTests.cs tests/Mattermost.Tests/Rules/NotificationFactoryTests.cs
git commit -m "feat: 訊息歸類和通知的文字"
```

---

### Task 6: WebSocket 事件

**Files:**
- Create: `src/Mattermost/Events/ServerEvent.cs`、`src/Mattermost/Events/ServerEventParser.cs`、`src/Mattermost/Events/IEventStream.cs`、`src/Mattermost/Events/WebSocketEventStream.cs`
- Test: `tests/Mattermost.Tests/Events/ServerEventParserTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `Post`、`IMattermostApi.Server`、`Token`；Task 2 筆記第 3、4、5 題。
- Produces:

```csharp
internal abstract record ServerEvent;
internal sealed record Hello : ServerEvent;
internal sealed record Posted(Post Post, string ChannelType, IReadOnlyList<string> Mentions, IReadOnlyList<string> Followers, string SenderName) : ServerEvent;
internal sealed record ChannelViewed(string ChannelId) : ServerEvent;
internal sealed record ThreadViewed(string RootId) : ServerEvent;       // 事件名稱和欄位照 Task 2 第 3 題
internal sealed record PostDeleted(string PostId) : ServerEvent;
internal sealed record SettingsChanged : ServerEvent;                   // 使用者通知設定、頻道成員設定、偏好改變，照 Task 2 第 5 題
internal sealed record Unauthorized : ServerEvent;                      // 認證失敗的回應

internal static class ServerEventParser
{
    public static ServerEvent? Parse(string json);   // 不認得的事件回傳 null；JSON 壞掉丟 InvalidDataException
}

internal interface IEventStream
{
    // 連上、送 authentication_challenge，之後一則一則回傳。斷線時丟 WebSocketException，由 Task 7 翻成 PluginUnreachableException
    IAsyncEnumerable<ServerEvent> ListenAsync(Uri server, string token, CancellationToken ct);
}
```

- `WebSocketEventStream` 從 `desk-notifier/probe/ConnectionProbe/Mattermost/MattermostClient.cs` 的 `ListenAsync`、`CreateSocket` 和 `WebSocketText.cs` 改寫。`KeepAliveInterval` 30 秒、`KeepAliveTimeout` 20 秒，原因寫在 probe 的註解。
- `WebSocketEventStream` 不寫單元測試。驗收時用真的主機測。
- `post`、`mentions`、`followers` 的值是字串，裡面才是 JSON，要再解一次（probe 的 `PostedMessageParser` 有註解）。

- [ ] **Step 1: 寫失敗的測試**（JSON 照 Task 2 筆記第 4、5 題手寫，識別碼用假的）

```csharp
[Fact] public void Posted_ReadsPostMentionsAndFollowers()
[Fact] public void Posted_WithoutMentionsOrFollowers_GivesEmptyLists()
[Fact] public void Posted_FileOnly_HasFiles()
[Fact] public void ChannelViewed_ReadsChannelId()
[Fact] public void ThreadViewed_ReadsRootId()
[Fact] public void PostDeleted_ReadsPostId()
[Fact] public void SettingsEvents_AreSettingsChanged()          // Task 2 第 5 題列出的每一種
[Fact] public void Hello_IsHello()
[Fact] public void UnknownEvent_IsNull()                        // typing、status_change、post_edited、reaction_added：編輯和表情符號不跳
[Fact] public void AuthenticationFailedResponse_IsUnauthorized()
[Fact] public void BrokenJson_Throws()
```

- [ ] **Step 2: 跑測試確認失敗**
- [ ] **Step 3: 寫 `ServerEventParser`、`WebSocketEventStream`**
- [ ] **Step 4: 跑測試確認通過**
- [ ] **Step 5: Commit**

```bash
git add src/Mattermost/Events/ServerEvent.cs src/Mattermost/Events/ServerEventParser.cs src/Mattermost/Events/IEventStream.cs src/Mattermost/Events/WebSocketEventStream.cs tests/Mattermost.Tests/Events/ServerEventParserTests.cs
git commit -m "feat: 讀 Mattermost 的即時事件"
```

---

### Task 7: 執行：登入、補漏、即時、收回

「即時收到訊息」已經用 probe 驗證通過（見最前面「開始前」）。

**Files:**
- Create: `src/Mattermost/Checkpoint.cs`、`src/Mattermost/TokenCache.cs`、`src/Mattermost/MattermostRunner.cs`
- Modify: `src/Mattermost/MattermostPlugin.cs`（`RunAsync`）
- Test: `tests/Mattermost.Tests/CheckpointTests.cs`、`tests/Mattermost.Tests/MattermostRunnerTests.cs`、`tests/Mattermost.Tests/Fakes/FakeMattermostApi.cs`、`tests/Mattermost.Tests/Fakes/FakeEventStream.cs`、`tests/Mattermost.Tests/MattermostPluginTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `IMattermostApi`、`MattermostApiFactory`、`MattermostUnauthorizedException`、`MattermostErrors`；Task 4、5 的規則；Task 6 的 `IEventStream`、事件。
- Produces:

```csharp
internal sealed record UnreadEntry(string PostId, string ChannelId, string RootId, long CreateAt);
internal sealed record Checkpoint(long LastPostAt, IReadOnlyList<UnreadEntry> Unread)
{
    public const int MaxUnread = 100;
    public static Checkpoint? TryParse(string? text);   // null、空字串、看不懂、版本不對 → null，不丟例外
    public string Serialize();                          // {"v":1,"last":…,"unread":[{"post":…,"channel":…,"root":…,"at":…}]}
    public Checkpoint WithUnread(UnreadEntry entry);    // 加在最後，超過 100 則丟掉最舊的
    public Checkpoint WithoutUnread(string postId);
}

internal sealed class TokenCache   // 執行緒安全；key 是 (伺服器網址, 帳號)，帳號比對區分大小寫
{
    public string? Get(Uri server, string account);
    public void Set(Uri server, string account, string token);
    public void Remove(Uri server, string account);
}

internal sealed class MattermostRunner(IMattermostApi api, IEventStream events, TokenCache tokens, TimeProvider time)
{
    public Task RunAsync(IPluginContext context, CancellationToken ct);
}
```

- `MattermostPlugin.RunAsync`：`MattermostApiFactory.ConnectAsync` 找到主機，`TokenCache` 放在 `MattermostPlugin` 的欄位，同一個插件物件跨執行沿用，然後交給 `MattermostRunner`。
- `MattermostRunner.RunAsync` 的順序（設計文件第 8 節）：
  1. **登入：** `TokenCache` 有 token 就先設定 token，再呼叫 `GetMeAsync` 確認還能用。回 401 就從快取拿掉，改用密碼 `SignInAsync`。登入成功後存進 `TokenCache`。
  2. **連線：** 開始 `ListenAsync`，收到 `Hello` 後呼叫 `ReportConnected`。之後收到的事件先放進佇列，等補漏完再處理。
  3. **收回上次的通知：** checkpoint 是 null 時，`LastPostAt` = 現在（`time.GetUtcNow()`）。不是 null 時，對 `Unread` 每一則檢查有沒有看過，看過的呼叫 `MarkRead` 並從清單拿掉。
     - 不是回覆，或收合回覆關著：看那個頻道成員的 `LastViewedAt >= CreateAt`。
     - 是回覆而且收合回覆開著：看 `GetThreadAsync(RootId).LastViewedAt >= CreateAt`。
  4. **補漏：**
     - 起點 `since` = `max(LastPostAt, 現在 - 30 天)`。
     - 只查 `Channel.LastPostAt > since` 的頻道，用 `GetPostsSinceAsync(channel, since)`。
     - 每則跳過「已經看過的」（判斷同第 3 步），再用 `Classify` 歸類。
     - 要跳的照 `CreateAt` 由舊到新 `Publish`，`IsCatchUp = true`。送出的加進 `Unread`。
  5. **補漏完：** 先 `SaveCheckpoint`（`LastPostAt` = 處理過的最新一則的 `CreateAt`，沒有就是第 3 步的值），再 `CatchUpFinished`。
  6. **即時：** 處理佇列裡的事件，再處理之後收到的。補漏送過的識別碼記在這次執行的 `HashSet` 裡，同一則不再送。
     - `Posted`：用 `Classify` 歸類，`IsCatchUp = false`。送出後加進 `Unread`、更新 `LastPostAt`、`SaveCheckpoint`。不跳的也要更新 `LastPostAt` 並存起來。
       - 拿 `Posted.Mentions` 是否含自己和 `MentionDetector` 的結果比對，不一樣就寫 log：「提到你的判斷和主機不同：{訊息識別碼}」。
     - `ChannelViewed`：`Unread` 裡同頻道的每一則都 `MarkRead`，並拿掉。收合回覆開著時，只處理不是回覆的那幾則。然後 `SaveCheckpoint`。
     - `ThreadViewed`：`Unread` 裡同討論串的每一則都 `MarkRead`，並拿掉，然後 `SaveCheckpoint`。
     - `PostDeleted`：`MarkRead(PostId)`，從 `Unread` 拿掉，然後 `SaveCheckpoint`。
     - `SettingsChanged`：重新讀 `GetMeAsync`、`GetMyChannelMembersAsync`、`IsCollapsedThreadsOnAsync`。
  7. **快取：** 寄件人名稱和團隊名稱在這次執行內快取，不跨執行。
  8. **追蹤討論串：** `MessageFacts.IsFollowingThread` 只對回覆算。即時收到時，`Posted.Followers` 有自己就是 true，沒有這份名單時改查 `GetThreadAsync`。補漏時查 `GetThreadAsync`，回傳 null 當成沒追蹤。主機不記追蹤者時的退路照 Task 2 第 3 題。
- **401 和斷線：**
  - 任何呼叫丟 `MattermostUnauthorizedException`，或收到 `Unauthorized`：從快取拿掉 token，用密碼重新登入一次。
    - 重新登入被拒：丟 `PluginSignInException("帳號或密碼錯誤")`。
    - 成功：重做剛才那個呼叫一次，再 401 也丟 `PluginSignInException`。
  - WebSocket 斷線、`Describe` 認得的錯誤：丟 `PluginUnreachableException(Describe(ex), ex)`。token 留在快取，下次執行沿用。
- **停止：** `ct` 被取消時，用另外一個 3 秒的 `CancellationTokenSource` 呼叫 `SignOutAsync`，從快取拿掉 token，再結束。
  - 登出失敗只寫 log：「登出沒有成功：{例外型別}」，不往上拋。
  - 主程式沒有辦法讓插件分辨「暫時停」和「不會再執行」（`INotifierPlugin.RunAsync` 的說明：停止、睡眠都是取消 `ct`），所以照設計文件第 8 節的退路：每次被取消都登出。

- [ ] **Step 1: 寫失敗的測試**（`FakeMattermostApi` 用記憶體裡的頻道、成員、訊息，記下每次呼叫；`FakeEventStream` 讓測試推事件；`RecordingContext` 收結果；時間用 `FakeTimeProvider`）

```csharp
// Checkpoint
[Theory] [InlineData(null)] [InlineData("")] [InlineData("42")] [InlineData("{\"v\":9}")] [InlineData("{壞掉")]
public void TryParse_Unreadable_IsNull(string? text)
[Fact] public void RoundTrip_KeepsEverything()
[Fact] public void WithUnread_Over100_DropsOldest()
[Fact] public void Serialize_HasNoMessageText()                    // 訊息內容不會出現在 checkpoint

// 第一次和補漏
[Fact] public async Task FirstRun_SendsNothingOld_SavesNow_ThenCatchUpFinished()   // Calls：ReportConnected、SaveCheckpoint、CatchUpFinished
[Fact] public async Task CatchUp_MissedDirect_PublishedAsCatchUp()
[Fact] public async Task CatchUp_AlreadyViewedInBrowser_Skipped()   // CreateAt <= Member.LastViewedAt
[Fact] public async Task CatchUp_ThreadReply_UsesThreadReadState()  // 收合回覆開著，頻道看過但討論串沒看過 → 照樣補
[Fact] public async Task CatchUp_CheckpointFortyDaysOld_OnlyLast30Days()
[Fact] public async Task CatchUp_UnreadableCheckpoint_TreatedAsFirstRun()
[Fact] public async Task CatchUp_OnlyQueriesChannelsWithNewPosts()

// 即時和重複
[Fact] public async Task Live_Direct_PublishedWithHold()
[Fact] public async Task Live_PostAlsoFoundByCatchUp_PublishedOnce()   // 再跑 PluginContractChecks.CheckCalls(context)
[Fact] public async Task Live_IgnoredMessage_StillAdvancesCheckpoint()
[Fact] public async Task Live_MentionDisagreesWithServer_Logs()        // log 只有識別碼
[Fact] public async Task Live_MissingSender_UsesSenderNameFromEvent()  // GetUserAsync 丟 404 → 標題用 Posted.SenderName

// 收回
[Fact] public async Task ChannelViewed_MarksThatChannelsItemsRead()
[Fact] public async Task ChannelViewed_CollapsedThreads_KeepsThreadReplies()
[Fact] public async Task ThreadViewed_MarksThatThreadsItemsRead()
[Fact] public async Task PostDeleted_MarksRead()
[Fact] public async Task Restart_PreviouslySentAndViewed_MarkedRead()  // checkpoint 帶 Unread，成員 LastViewedAt 已經晚於 CreateAt

// 登入、token、停止
[Fact] public async Task CachedToken_StillValid_DoesNotSignInAgain()   // login 0 次
[Fact] public async Task CachedToken_Expired_SignsInOnce()
[Fact] public async Task Unauthorized_MidRun_ReSignsInOnce_ThenContinues()
[Fact] public async Task Unauthorized_ReSignInRejected_ThrowsSignIn()  // login 只多 1 次
[Fact] public async Task Disconnect_ThrowsUnreachable_KeepsToken()
[Fact] public async Task Cancel_SignsOutAndForgetsToken()
[Fact] public async Task Cancel_SignOutFails_StillStopsAndLogs()
[Fact] public async Task SettingsChanged_ReloadsMentionSettings()      // 改了關鍵字之後，新關鍵字的訊息算提到你

// 合約檢查（MattermostPluginTests，用假的 handler 和事件）
[Fact] public async Task Plugin_StopsWithinTenSeconds()     // PluginContractChecks.CheckStopsQuicklyAsync(plugin, values, TimeSpan.FromSeconds(10))
[Fact] public async Task Plugin_NeverLogsSecrets()          // PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, values, [密碼, token, 一則訊息的內容])
```

- [ ] **Step 2: 跑測試確認失敗**
- [ ] **Step 3: 寫 `Checkpoint`、`TokenCache`、`MattermostRunner`，補 `MattermostPlugin.RunAsync`**。`MattermostPlugin` 的 `internal` 建構子再加收 `IEventStream` 和 `TimeProvider`，public 建構子用 `WebSocketEventStream` 和 `TimeProvider.System`
- [ ] **Step 4: 跑測試確認通過**
- [ ] **Step 5: Commit**

```bash
git add src/Mattermost/Checkpoint.cs src/Mattermost/TokenCache.cs src/Mattermost/MattermostRunner.cs src/Mattermost/MattermostPlugin.cs tests/Mattermost.Tests/CheckpointTests.cs tests/Mattermost.Tests/MattermostRunnerTests.cs tests/Mattermost.Tests/Fakes/FakeMattermostApi.cs tests/Mattermost.Tests/Fakes/FakeEventStream.cs tests/Mattermost.Tests/MattermostPluginTests.cs
git commit -m "feat: Mattermost 插件即時通知、補漏和在網頁看過就收回"
```

---

### Task 8: 驗收文件和打包

**Files:**
- Create: `desk-notifier/docs/stage3-mattermost-acceptance.md`（在 desk-notifier repo 另外 commit，分支 `feature/stage2-main-app`）
- Modify: `desk-notifier-plugins/README.md`（補上驗收文件的位置）

**驗收文件的內容：**
- 格式照 `desk-notifier/docs/stage2-acceptance.md`：
  - 最前面是「打包和啟動」：打包主程式、打包插件（Task 1 Step 6 的指令）、啟動。
  - 再來是編號的驗收項目，每項寫「做」「預期」「結果」。
  - 最後是「驗收完要清掉的東西」。
- 要有的項目（設計文件第 11 節）：
  1. 從「插件」畫面安裝 Mattermost 插件，填網址、帳號、密碼，按「測試連線」成功。網址貼瀏覽器網址（帶團隊名稱）也可以。
  2. 密碼打錯按「測試連線」，顯示「帳號或密碼錯誤」。
  3. 「這些頻道的每則訊息都通知」列得出頻道。
  4. 沒開網頁時，同事私訊你，5 秒內跳通知。標題是「Mattermost：{同事} 私訊你」，點下去打開那則訊息。網頁上那則仍是未讀。
  5. 同事在一般頻道 @你、@channel、在你追蹤的討論串回覆、在你指定的頻道發言，各跳一次，標題照設計文件第 5 節。
  6. 一般頻道沒有 @你 的訊息不跳。靜音頻道裡 @你 不跳。
  7. 開著網頁正在看同事的私訊對話時，同事再傳一則，不跳。
  8. 跳過的通知，在網頁打開那個對話後，「通知」清單裡那一則不見。
  9. 電腦睡眠期間同事傳 2 則私訊，喚醒後補進清單，網頁上仍是未讀。
  10. 拔掉網路，2 分鐘內圖示變樣子。接回後自動恢復，並補上漏掉的。
  11. 在網頁改掉密碼後重新啟動工具，只試一次登入就停下來，請使用者重新輸入。
  12. 在 Mattermost 網頁的「設定 > 安全性 > 登入中的裝置」看，工具重新啟動幾次後，不會一直多出新的裝置。
- 總設計第 15 節第 12 條（插件連續出錯 5 次）不列進來，由第二階段驗收第 8 項涵蓋（設計文件第 11 節）。
- 每一項要別人幫忙的，寫清楚要請同事做什麼。

- [ ] **Step 1: 在 `desk-notifier-plugins` 跑 `dotnet test DeskNotifier.Plugins.slnx`，全部通過**
- [ ] **Step 2: 打包（Task 1 Step 6 的指令），`artifacts` 裡有 Mattermost 的 `.dnplugin`**
- [ ] **Step 3: 寫驗收文件，補 README**
- [ ] **Step 4: Commit（兩個 repo 各一個）**

```bash
# desk-notifier
git add docs/stage3-mattermost-acceptance.md
git commit -m "docs: 第三階段 Mattermost 插件的驗收步驟"
# desk-notifier-plugins
git add README.md
git commit -m "docs: README 補上驗收文件的位置"
```
