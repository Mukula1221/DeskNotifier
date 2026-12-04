# 第二階段：主程式 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 做出可以每天開著的主程式：常駐圖示、系統通知、通知清單、插件設定、外觀設定、匯出匯入。先用一個「示範插件」產生假通知，確認整套流程能用。

**Architecture:** 主程式分三層。`PluginSdk` 是主程式和插件之間的約定。`Core` 是不含畫面的規則：要不要跳、怎麼合併、怎麼補漏、怎麼匯入。`App` 是畫面和啟動。存檔、重試、存密碼、外觀、表單這些通用功能，都用獨立 repo 的 `DeskKit` 函式庫。

**Tech Stack:** C#、.NET 10、DeskKit 0.1.0（`../deskkit`）、Avalonia 12.2.1、CommunityToolkit.Mvvm 8.4.2、xunit.v3 4.0.3、Avalonia.Headless 12.2.1、Microsoft.Extensions.TimeProvider.Testing 11.0.1

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 6 到 10 節、第 14 節第 2 步）

**前提：** `../deskkit` 的第一版已經做完，說明在 `../deskkit/README.md` 和四個套件各自的 `src/*/README.md`。用之前先讀，範例都編譯過。

**2026-12-04 調整：** DeskKit 完成後，介面和檢查結果和寫這份計畫時不同，所以改了這些：密碼綁著伺服器和帳號、電腦醒來時重新連線、太長的通知識別碼、選過的選項名稱、存檔失敗和通知跳不出來的處理、DeskKit 只從旁邊的資料夾使用。

## 這一階段不做

- 真的 Mail2000 和 Mattermost 插件（第三階段）。
- 從 GitHub 安裝、更新、移除插件，驗證簽章，安裝檔（第四階段）。匯入時遇到還沒安裝的插件，這一階段先略過並告訴使用者。這一階段的插件從本機資料夾載入，所以做出來的程式只給開發和驗收用，不發給別人。
- macOS 的系統功能。程式要能編譯出 macOS 版，但在 macOS 執行時只顯示「macOS 版還沒開放」就結束。

## Global Constraints

- repo 會公開。程式、測試、文件、commit 訊息都不能出現公司名稱、公司網址、主機位址、真實帳號。範例用 `example.com`。
- 密碼和 token 只存在 `ISecretStore`。不寫進設定檔、匯出檔、log、例外訊息、`ToString()`。
- log 不記錄通知的標題和內文。
- 只接受 `https` 網址。
- 登入失敗不自動重試。
- 不吞例外。認得的轉成白話，不認得的記到 log，並讓使用者看得到異常。
- 時間一律透過 `TimeProvider`，規則才能測試。
- 通用的功能放 `DeskKit`，只有 Desk Notifier 才有的放 `src/`。做到一半發現 `DeskKit` 少了東西，就到 `../deskkit` 開分支修改並補測試，不要在 `src/` 重做一份。兩邊的 `Architecture.Tests` 要一直通過。
- 存資料的單位是「連線」。設定、密碼、通知、checkpoint 都用 `connectionId`。這一階段一個插件只有一組連線，`connectionId` 等於插件的 `Id`，但程式不能假設兩者永遠相同。
- 插件的 `Id` 和 `connectionId` 只能是 `^[a-z0-9][a-z0-9-]{0,63}$`，不符合就不載入、不匯入。這兩個值會變成檔名。
- 密碼綁著伺服器和帳號。網址欄位的主機和 port、身分欄位的值，有一個變了就找不到舊密碼，要重新輸入。測試連線和載入清單也一樣，不能把舊密碼送到還沒存的新網址。
- 插件和伺服器給的文字（標題、內文、名稱、選項、例外訊息）都當成陌生人寫的。存起來或顯示之前先經過 `DisplayText.Clean`。
- 會存進檔案的 record 以後要加欄位時，一定要有預設值，並且用舊檔測試。清單裡的項目，`JsonStore` 不會補預設值。
- `DeskKit` 只用 `../deskkit` 的原始碼。資料夾不在時，編譯要失敗並說明要先下載 deskkit。nuget.org 上還沒有 DeskKit，用套件的話可能裝到別人搶先註冊的。DeskKit 發布後再加上套件的做法。
- `global.json` 固定 .NET 10 的 SDK。編譯時不送 Avalonia 的匿名統計。Avalonia 的 log 不能開到 `Verbose`，那個等級會記下輸入的密碼。做法都照 `../deskkit`。
- 外面來的文字（通知的標題和內文、插件的錯誤原因、匯入檔的名稱）顯示前都要經過 `DisplayText.Clean`。
- 設計文件第 9 節「誰可能怎麼攻擊」那張表，和這一階段有關的每一列都要有測試。
- `TargetFramework` 是 `net10.0`，`Nullable` 和 `TreatWarningsAsErrors` 已經在 `Directory.Build.props` 開啟。
- 畫面上的文字要短，寫給一般使用者看。不加多餘的說明、標籤和提示圖示，真的需要細節才放 tooltip。同一個東西在每個畫面用同一個名稱。
- 介面文字和註解用繁體中文。註解只寫「為什麼」，`PluginSdk` 的公開介面另外要有 XML 註解。
- commit 只能在 `feature/stage2-main-app` 分支，從 `feature/stage1-feasibility` 開出來。一律列出檔名，不用 `git add -A`。不 push。
- commit 前確認 `git var GIT_AUTHOR_IDENT` 是 `Mukula1221`。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。

## Review Focus

1. 一則通知使用者已經看過，程式重開後插件又送同一則。不能再跳一次。（Task 2）
2. 通知中心還留著上次執行時的通知，使用者現在才點。程式要打開清單，不能當掉。（Task 3）
3. 插件在停止之後還送通知進來。不能出現在清單裡。（Task 4）
4. 匯入檔被人改過，網址換成假的主機。預覽要看得到新網址，舊密碼不能送過去。（Task 6）
5. 插件卡住時按「結束」。程式要在 10 秒左右關掉，不能一直掛著。（Task 7）
6. 電腦睡了一晚，連線其實已經斷了，插件自己不知道。醒來後要重新連線並補漏，不能一直顯示「正常」。（Task 4、Task 7）

## 檔案結構

```
src/
  DeskNotifier.PluginSdk/       插件作者會用到的約定和基底類別
  DeskNotifier.PluginSdk.Testing/  檢查插件有沒有遵守約定的工具
  DeskNotifier.Core/
    AppSettings.cs              設定的內容
    Notifications/              還沒看的清單、跳通知和合併的規則
    Plugins/                    執行和管理插件
    Transfer/                   匯出和匯入
  DeskNotifier.App/
    Program.cs、App.axaml       啟動
    AppServices.cs              把所有零件組起來
    Tray.cs                     常駐圖示
    ViewModels/、Views/         通知、插件、設定三個畫面
samples/DemoPlugin/             示範插件
tests/
  Architecture.Tests/
  DeskNotifier.Core.Tests/
  DeskNotifier.App.Tests/
```

---

### Task 1: 插件的約定

**Files:**
- Create: `README.md`、`SECURITY.md`、`LICENSE`（MIT）、`Directory.Build.targets`、`Directory.Packages.props`、`probe/Directory.Packages.props`
- Modify: `global.json`、`nuget.config`、`Directory.Build.props`
- Create: `src/DeskNotifier.PluginSdk/DeskNotifier.PluginSdk.csproj`、`INotifierPlugin.cs`、`PluginInfo.cs`、`NotificationItem.cs`、`IPluginContext.cs`、`PluginExceptions.cs`、`PollingNotifierPlugin.cs`
- Create: `src/DeskNotifier.PluginSdk.Testing/DeskNotifier.PluginSdk.Testing.csproj`、`RecordingContext.cs`、`PluginContractChecks.cs`
- Create: `docs/writing-plugins.md`
- Create: `tests/Architecture.Tests/Architecture.Tests.csproj`、`DependencyTests.cs`、`BuildSettingsTests.cs`
- Create: `samples/DemoPlugin/DemoPlugin.csproj`、`DemoPlugin.cs`
- Create: `tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
- Modify: `DeskNotifier.slnx`
- Test: `tests/DeskNotifier.Core.Tests/DemoPluginTests.cs`、`PollingNotifierPluginTests.cs`、`PluginContractChecksTests.cs`

**Interfaces:**
- Consumes: `DeskKit.Forms` 的 `SettingField`、`FieldValues`、`FieldChoice`
- Produces:

```csharp
namespace DeskNotifier.PluginSdk;

public interface INotifierPlugin
{
    PluginInfo Info { get; }
    IReadOnlyList<SettingField> Fields { get; }

    // 連不到或登入失敗時丟下面兩種例外，正常結束代表成功
    Task TestConnectionAsync(FieldValues values, CancellationToken ct);

    Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct);

    // 一直執行到 ct 取消。斷線就丟 PluginUnreachableException，主程式會負責重試
    Task RunAsync(IPluginContext context, CancellationToken ct);
}

// Icon 是 24x24 的 SVG path，AccentColor 是 #RRGGBB
public sealed record PluginInfo(
    string Id, string Name, string Description, Version Version, Version MinimumHostVersion, string Icon, string AccentColor);

// 例如 new("封", "新信")，合併時會變成「5 封新信」
public sealed record NotificationKind(string Unit, string Name);

public sealed record NotificationItem(
    string Id, string Title, string Body, DateTimeOffset Time, Uri OpenUri, NotificationKind Kind, bool IsCatchUp)
{
    // 先等一段時間再跳，這段時間內呼叫 MarkRead 就不跳
    public TimeSpan HoldFor { get; init; }
}

public interface IPluginContext
{
    FieldValues Values { get; }
    string? LoadCheckpoint();
    void SaveCheckpoint(string value);        // 要在 Publish 之後呼叫，中途當掉才不會漏
    void ReportConnected();
    void Publish(NotificationItem item);
    void MarkRead(string itemId);
    void CatchUpFinished();                   // 每次連上都要呼叫，沒有漏掉的也要
    void Log(string message);
}

public sealed class PluginUnreachableException(string reason, Exception? inner = null) : Exception(reason, inner);
public sealed class PluginSignInException(string reason, Exception? inner = null) : Exception(reason, inner);

// 大部分系統只能定時查詢。繼承這個類別，只要寫「從上次到現在有哪些新的」
public abstract class PollingNotifierPlugin : INotifierPlugin
{
    protected abstract TimeSpan GetInterval(FieldValues values);

    // request.Checkpoint 是上次存的，第一次是 null。第一次只要回傳現在的位置，不要回傳舊的內容
    protected abstract Task<PollResult> PollAsync(PollRequest request, CancellationToken ct);
}

// 由基底類別建立。以後要給插件更多東西，只要在這裡加成員，不用改 PollAsync
public sealed class PollRequest
{
    public FieldValues Values { get; }
    public string? Checkpoint { get; }
    public IDisposable? Session { get; set; }     // 同一次執行共用的連線或登入狀態。執行結束時由基底類別 Dispose，每次執行和每次測試連線都從 null 開始
    public void Log(string message);
}

// Items 的 IsCatchUp 由基底類別決定，這裡填什麼都會被蓋掉
public sealed record PollResult(string Checkpoint, IReadOnlyList<NotificationItem> Items)
{
    public IReadOnlyList<string> ReadElsewhere { get; init; }    // 已經在別的地方讀過的 Id
}

namespace DeskNotifier.PluginSdk.Testing;

// 測試用的 IPluginContext，把收到的呼叫依序記下來
public sealed class RecordingContext : IPluginContext { public IReadOnlyList<string> Calls { get; } }

// 每個插件的測試都呼叫一次。違反約定就丟 PluginContractException，訊息寫出違反哪一條
public static class PluginContractChecks
{
    // Id 格式、欄位 Key 不重複、VisibleWhen 指到存在的欄位、代表色和圖示讀得懂
    public static void CheckDescription(INotifierPlugin plugin);
    public static Task CheckStopsQuicklyAsync(INotifierPlugin plugin, FieldValues values, TimeSpan limit);
    public static Task CheckNeverLogsSecretsAsync(INotifierPlugin plugin, FieldValues values, IReadOnlyList<string> secrets);

    // Publish 在 SaveCheckpoint 之前、每次連上都有 CatchUpFinished、Id 不是空的也沒有重複、OpenUri 是 https 而且沒有帳號密碼
    public static void CheckCalls(RecordingContext context);
}
```

示範插件的 Id 是 `demo`，名稱是「示範插件」，不連任何主機。欄位涵蓋全部六種型別和有條件顯示的欄位：

| Key | 標題 | 型別 | 說明 |
|---|---|---|---|
| `server` | Server 網址 | Url | 必填，預設 `https://demo.example.com` |
| `login` | 登入方式 | Choice | `password` 帳號密碼（預設）、`token` 個人 token |
| `account` | 帳號 | Text | 必填，身分，`login` 是 `password` 時顯示 |
| `password` | 密碼 | Secret | 必填，`login` 是 `password` 時顯示 |
| `token` | Token | Secret | 必填，`login` 是 `token` 時顯示 |
| `direct` | 私訊 | Toggle | 預設勾選 |
| `channels` | 指定頻道 | MultiChoice | 由 `LoadChoicesAsync` 提供三個假頻道 |
| `scenario` | 模擬狀況 | Choice | 見下表 |

| `scenario` | 行為 |
|---|---|
| `normal`（預設） | 連上後每 20 秒送一則 |
| `burst` | 連上後一次送 5 則 |
| `catch-up` | 每次連上先補 5 則「新信」和 2 則「私訊」，之後和 `normal` 一樣 |
| `unreachable` | 丟 `PluginUnreachableException("連不到主機，請確認有沒有連上公司網路或 VPN")` |
| `sign-in` | 丟 `PluginSignInException("帳號或密碼錯誤")` |
| `crash` | 丟 `InvalidOperationException` |

- [ ] **Step 1: 寫會失敗的測試**

`Architecture.Tests` 的做法照 `../deskkit/tests/Architecture.Tests`，允許的依賴是：

| 專案 | 可以用的專案 | 可以裝的套件 |
|---|---|---|
| `DeskNotifier.PluginSdk` | `DeskKit.Forms` | 無 |
| `DeskNotifier.PluginSdk.Testing` | `DeskNotifier.PluginSdk` | 無 |
| `DeskNotifier.Core` | `DeskNotifier.PluginSdk`、`DeskKit.Core` | 無 |
| `DeskNotifier.App` | 全部，`PluginSdk.Testing` 除外 | `Avalonia.Desktop`、`CommunityToolkit.Mvvm` |

```csharp
[Fact] public async Task Polling_FirstTime_OnlyRemembersThePosition();   // 沒有通知，有 SaveCheckpoint 和 CatchUpFinished
[Fact] public async Task Polling_FirstRoundAfterStart_IsCatchUp();       // 第一輪的 IsCatchUp 是 true，之後是 false
[Fact] public async Task Polling_SavesTheCheckpoint_AfterPublishing();
[Fact] public async Task Polling_PassesOnWhatWasReadElsewhere();
[Fact] public async Task Polling_WaitsTheInterval_AndStopsAtOnce();
[Fact] public async Task Polling_LetsExceptionsThrough();                // PluginUnreachableException 直接往外丟，由主程式重試

[Fact] public void ContractChecks_PassForTheDemoPlugin();
[Theory] public void ContractChecks_FindEachViolation(string violation); // 每一條規則都有一個故意違反的假插件
[Fact] public void Fields_CoverEveryKind();                       // 六種 FieldKind 都有
[Fact] public void DefaultValues_PassTheRules_ExceptAccountAndPassword();
[Fact] public async Task CatchUp_PublishesBeforeFinishing();      // 7 則 IsCatchUp 在 CatchUpFinished 之前
[Fact] public async Task CatchUpFinished_IsCalled_EvenWithNothingMissed();
[Fact] public async Task Checkpoint_IsSavedAfterPublishing();
[Theory] public async Task FailingScenarios_ThrowTheRightException(string scenario, Type exception);
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `DemoPlugin`。

- [ ] **Step 3: 實作**，再執行 `dotnet test --solution DeskNotifier.slnx`，Expected: 全部通過，包含 `Architecture.Tests`。

- `DeskKit.*` 用 `ProjectReference` 指到 `../deskkit/src`。`../deskkit/DeskKit.slnx` 不存在時，編譯失敗，訊息說明要把 deskkit 下載到 desk-notifier 旁邊。
- 套件版本、漏洞檢查、套件來源對應、SDK 版本、關掉 Avalonia 匿名統計，都照 `../deskkit`，並有測試守住（`BuildSettingsTests`，以及 `../deskkit` 的 `BuildStatisticsTests` 那種檢查）。
- `probe` 是第一階段的試驗程式，套件版本寫在各自的 csproj。加一個 `probe/Directory.Packages.props` 關掉集中管理，其他不動，原本的測試要照樣通過。
- `DeskKit.Forms` 和 `PluginSdk` 一起構成插件的約定。`PluginInfo` 和 `NotificationItem` 以後只能用有預設值的屬性增加，XML 註解要寫。
- `docs/writing-plugins.md` 寫給第一次寫插件的人：一個插件要回答哪些問題、定時查詢和即時連線各怎麼做、欄位怎麼定義、怎麼用檢查工具、安全要注意什麼。附一個可以編譯的最小範例。
- `SECURITY.md` 的內容照設計文件第 9 節，並說明怎麼私下回報漏洞。

- [ ] **Step 4: Commit**，訊息：`feat: 定義插件的約定並加入示範插件`

---

### Task 2: 設定內容和還沒看的通知清單

**Files:**
- Create: `src/DeskNotifier.Core/DeskNotifier.Core.csproj`、`AppSettings.cs`、`Notifications/NotificationStore.cs`
- Test: `tests/DeskNotifier.Core.Tests/AppSettingsTests.cs`、`NotificationStoreTests.cs`

**Interfaces:**
- Consumes: `JsonStore<T>`、`EncryptedFile`、`SecretKey`、`ISecretStore`、`Appearance`、`NotificationItem`
- Produces:

```csharp
public sealed record ConnectionSettings(
    string ConnectionId, string PluginId, bool IsEnabled, IReadOnlyDictionary<string, string> Values)
{
    // 欄位 key -> 選過的選項。只存選到的，重開設定畫面時才看得到頻道名稱，不會只看到代號
    public IReadOnlyDictionary<string, IReadOnlyList<FieldChoice>> KnownChoices { get; init; }   // 預設是空的
}

public sealed record AppSettings(
    Appearance Appearance, bool GroupBySource, bool StartWithSystem, bool AlertWhenDisconnected, bool HideToastContent, bool HasSeenWelcome,
    IReadOnlyList<ConnectionSettings> Connections)
{
    public static AppSettings Default { get; }  // 開機啟動和斷線通知是 true，其他的 bool 都是 false
}

public static class SecretNames
{
    // "connection/{connectionId}/{fieldKey}@{綁定}"。綁定是看得到的網址欄位（主機和 port）和身分欄位的值，依欄位的 key 排序後算 SHA-256，取前 32 個十六進位字。插件只調換欄位順序時，密碼還在。
    // 看得到的網址欄位有一個不是合法的 https 網址時回傳 null，代表沒有密碼可以用
    public static string? ForConnection(
        string connectionId, string fieldKey, IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values);
}

public sealed record UnseenItem(string ConnectionId, NotificationItem Item, DateTimeOffset VisibleAt);

public sealed class NotificationStore(string path, ISecretStore secrets, TimeProvider time)
{
    public bool WasBroken { get; }
    public event Action<Exception>? SaveFailed;                 // 寫檔失敗。清單在記憶體裡照樣更新，下次寫成功時一起存
    public IReadOnlyList<UnseenItem> Items { get; }             // 新的在前，最多 1000 則
    public bool Add(string connectionId, NotificationItem item);    // 以前收過同一個 Id 就回傳 false
    public bool Remove(string connectionId, string itemId);
    public void Remove(IReadOnlyCollection<UnseenItem> items);          // 一次拿掉很多則，只寫一次檔。只拿掉傳進來的，剛到的和還在等的要留著
    public void ForgetConnection(string connectionId);                  // 換帳號或換主機時用。要先停掉那個連線的插件
    public void SavePending();                                          // 上次寫檔失敗才會再寫一次。主程式定時呼叫，結束前也呼叫
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Settings_SurviveARestart();                   // 用 JsonStore<AppSettings>，外觀和插件設定都還在

[Fact] public void Items_AreKept_AfterRestart();
[Fact] public void SameItem_IsAddedOnce();                       // 第二次 Add 回傳 false，清單只有一則
[Fact] public void SeenItem_IsNotAddedAgain_AfterRestart();      // Add、Remove、重開、Add 同一個 Id，回傳 false
[Fact] public void SameIdFromAnotherConnection_IsDifferent();
[Fact] public void ForgetConnection_AllowsItsItemsAgain();
[Fact] public void Items_OlderThan30Days_AreDropped();           // 用 FakeTimeProvider，第 30 天還在，第 31 天不在
[Fact] public void VisibleAt_IncludesHoldFor();                  // HoldFor 3 秒，VisibleAt 是收到的時間加 3 秒。負的當作 0，超過 1 分鐘當作 1 分鐘，補漏的不等
[Fact] public void LostKey_StartsOver_AndKeepsTheOldFile();      // 換一個空的 MemorySecretStore，WasBroken 是 true，舊檔在 notifications.broken.dat
[Fact] public async Task ManyThreads_CanAddAtOnce();
[Fact] public void MoreThan1000Items_DropTheOldest();
[Fact] public void SaveThatFails_KeepsTheItem_AndReportsIt();    // 檔案被鎖住時 Add 不丟例外，SaveFailed 有通知，解鎖後下一次 Add 兩則都存進去

[Fact] public void SettingsFromAnOlderVersion_StillLoadAndSave(); // 檔案裡的連線沒有 KnownChoices，讀得進來，Update 也不會丟例外
[Fact] public void SecretName_ChangesWithServerPortAndAccount();  // 大小寫、預設 port、結尾的斜線不算改變
[Fact] public void SecretName_IgnoresHiddenAndOtherFields();
[Theory] public void SecretName_IsNull_WithoutAValidAddress(string address);
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `AppSettings`。

- [ ] **Step 3: 實作**

- 金鑰的名稱是 `store-key`，`EncryptedFile` 的 `purpose` 是 `notifications`。`Add` 回傳前就要試著寫進磁碟。
- 寫檔失敗不能丟給插件，不然會被當成插件壞掉，插件會被停掉。上次失敗的話，下一次真的有改變時，或 `SavePending` 時再寫。沒有改變的呼叫不要寫，檔案一直被鎖住時每次都要等 0.2 秒。
- 加進清單之前，先單獨把那一則寫成 JSON 再讀回來。讀不回來，或寫出來超過 20 KB，丟 `ArgumentException`，清單不變。一個寫壞的插件不能弄壞別人的清單。
- 每個連線記住最近 2000 個收過的 Id，存在同一個檔案。
- `SecretKey.GetOrCreate` 丟例外代表金鑰存不進去，往外丟，由 Task 7 告訴使用者。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 設定內容與還沒看的通知清單`

---

### Task 3: 什麼時候跳通知、怎麼合併

**Files:**
- Create: `src/DeskNotifier.Core/Notifications/NotificationCenter.cs`、`RelativeTime.cs`
- Test: `tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs`、`RelativeTimeTests.cs`、`FakeToastService.cs`

**Interfaces:**
- Consumes: `IToastService`、`Toast`、`NotificationStore`、`PluginInfo`、`NotificationItem`
- Produces:

```csharp
public sealed class NotificationCenter(NotificationStore store, IToastService toasts, TimeProvider time) : IDisposable
{
    public event Action? Changed;
    public event Action<Uri>? OpenRequested;
    public event Action? ListRequested;
    public bool HideContent { get; set; }                     // 通知不顯示內容。改成 true 時，把已經跳出來、有內容的通知收回
    public IReadOnlyList<UnseenItem> Unseen { get; }          // 不含還在等待（HoldFor）的
    public void Publish(string connectionId, PluginInfo plugin, NotificationItem item);
    public void MarkRead(string connectionId, string itemId);     // 在別的地方讀過
    public void MarkSeen(string connectionId, string itemId);     // 在這裡按「看過了」
    public void MarkAllSeen(IReadOnlyCollection<UnseenItem> shown);   // 只標畫面上看得到的。按下去的瞬間剛到的，以及還在等的，不能跟著不見
    public void Open(string connectionId, string itemId);         // 發出 OpenRequested，並標成看過
    public void CatchUpStarted(string connectionId, PluginInfo plugin);   // 開始連線時呼叫。重開程式後，也從這裡知道插件名稱
    public void CatchUpFinished(string connectionId);                     // 補完了，或不會再補了（停用、需要登入、出錯已停止）
    public void ForgetConnection(string connectionId);                    // 換伺服器或帳號。清單、收過的 Id 和跳出來的通知一起清掉
    public void ShowStatus(string id, string title, string body);   // 斷線、需要登入這類通知，點了打開清單
}

public static class RelativeTime
{
    // 剛剛、5 分鐘前、3 小時前、昨天 17:20、12/1 09:05
    public static string Describe(DateTimeOffset time, DateTimeOffset now);
    public static string Day(DateTimeOffset time, DateTimeOffset now);   // 今天、昨天、12/1
}
```

`Toast.Id` 的格式：單則 `item|{connectionId}|{itemId}`，短時間太多 `burst|{connectionId}`，補漏 `catch-up`，狀態 `status|{id}`。

單則的 Id 超過 200 個字時，`itemId` 換成 `#` 加上 SHA-256。太長的 Id 在程式重開後點了不會有反應（看 `ToastService` 的說明）。收到點擊時，用同一個規則算出清單裡每一則的 Id 來比對，不要拆字串。

- [ ] **Step 1: 寫會失敗的測試**

`FakeToastService` 記錄目前畫面上有哪些通知（`Visible`）和曾經跳過幾次（`ShownCount`）。`Mail(n)` 和 `Chat(n)` 建立通知，種類分別是 `new("封", "新信")` 和 `new("則", "私訊")`。時間用 `FakeTimeProvider`。

```csharp
[Fact] public void StrangeCharactersInTheTitle_AreRemoved();      // 控制字元和改變文字方向的字元
[Fact] public void LiveItem_ShowsAtOnce();                        // Visible 只有 item|mail|1，標題是「信箱：」加上 item 的標題，內文與 item 相同。看得出是哪個插件
[Fact] public void SameItemTwice_ShowsOnce();                     // ShownCount 是 1

[Fact]
public void HeldItem_ShowsAfterTheHold()
{
    center.Publish("chat", ChatPlugin, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
    Assert.Empty(toasts.Visible); Assert.Empty(center.Unseen);
    time.Advance(TimeSpan.FromSeconds(3));
    Assert.Single(toasts.Visible); Assert.Single(center.Unseen);
}

[Fact] public void HeldItem_ReadMeanwhile_NeverShows();           // 2 秒後 MarkRead，再過 5 秒，ShownCount 是 0，Unseen 是空的

[Fact]
public void FourthItemWithin10Seconds_ReplacesTheFirstThree()
{
    for (var i = 1; i <= 5; i++) center.Publish("mail", MailPlugin, Mail(i));
    var toast = Assert.Single(toasts.Visible);
    Assert.Equal(("burst|mail", "有 5 則新通知"), (toast.Id, toast.Body));
    Assert.Equal(5, center.Unseen.Count);
}

[Fact] public void FourItems_SpreadOver11Seconds_AreNotMerged();
[Fact] public void BurstIsCountedPerPlugin();                     // 信 3 則、私訊 3 則，共 6 則單獨的通知
[Fact] public void AfterAQuiet10Seconds_ItemsShowSeparatelyAgain();

[Fact]
public void CatchUp_FromAllPlugins_BecomesOneToast()
{
    center.CatchUpStarted("mail", MailPlugin); center.CatchUpStarted("chat", ChatPlugin);
    Publish(MailPlugin, count: 5, isCatchUp: true); center.CatchUpFinished("mail");
    Assert.Empty(toasts.Visible);
    Publish(ChatPlugin, count: 2, isCatchUp: true); center.CatchUpFinished("chat");
    Assert.Equal("你不在時有 5 封新信、2 則私訊", Assert.Single(toasts.Visible).Body);
}

[Fact] public void CatchUp_WaitsAtMost30Seconds_ForTheOthers();   // 只有 mail 完成，29 秒沒有，30 秒出現
[Fact] public void CatchUp_OnlyWaitsForConnections_ThatAreCatchingUp();   // chat 早就完成了，mail 等 VPN 連上才開始，完成後馬上跳
[Fact] public void CatchUp_DoesNotWaitForAConnection_ThatGaveUp();
[Fact] public void HeldItem_AfterARestart_ShowsThePluginName();
[Fact] public void ForgetConnection_WithdrawsItsToasts();          // 單則和合併的都收回，Changed 有通知，同一個 Id 可以再收
[Fact] public void CatchUp_ReadElsewhereMeanwhile_IsNotCounted();
[Fact] public void CatchUp_OfASingleItem_ShowsThatItem();         // Visible 是 item|mail|1，不是 catch-up
[Fact] public void CatchUp_WithNothingMissed_ShowsNothing();
[Fact] public void CatchUp_LateByMoreThan30Seconds_ShowsItsOwnToast();

[Fact] public void ClickingAnItem_OpensIt_AndRemovesIt();         // OpenRequested 收到網址，Unseen 變空，通知收回
[Fact] public void ClickingAMergedToast_OpensTheList();           // burst 和 catch-up 都是
[Theory, InlineData("item|mail|gone"), InlineData("nonsense"), InlineData("")]
public void ClickingAnOldToast_OpensTheList(string id);           // ListRequested 一次，不丟例外
[Fact] public void ItemWithAVeryLongId_CanBeClicked_AfterARestart();   // itemId 1000 個字，重開後點舊通知會打開那一則
[Theory, InlineData("http://example.com/"), InlineData("file:///c:/x"), InlineData("https://chat.example.com@evil.example/")]
public void ItemWithAnUnsafeAddress_OpensTheList_InsteadOfTheBrowser(string address);
[Fact] public void HiddenContent_ShowsOnlyTheSourceAndTheKind();   // 標題是插件名稱，內文是「1 封新信」。點了一樣打開那一則，Unseen 裡仍然有標題和內文
[Fact] public void TurningOnHiddenContent_WithdrawsWhatIsShown();  // 沒有重新跳一次，清單不變
[Fact] public async Task ToastCalls_KeepTheOrderOfTheDecisions();  // 很多執行緒同時 Publish 和 MarkRead，最後畫面上的通知和清單一致
[Fact] public void MarkSeen_WithdrawsItsToast();
[Fact] public void MarkAllSeen_WithdrawsWhatWasShown();
[Fact] public void MarkAllSeen_KeepsHeldAndNewItems();            // 還在等 HoldFor 的，以及不在 shown 裡的，都還在

[Theory]
[InlineData("2026-12-03T10:00:30", "剛剛")]
[InlineData("2026-12-03T09:56:00", "5 分鐘前")]
[InlineData("2026-12-03T07:00:00", "3 小時前")]
[InlineData("2026-12-02T17:20:00", "昨天 17:20")]
[InlineData("2026-12-01T09:05:00", "12/1 09:05")]
public void Describe_IsEasyToRead(string time, string expected);  // now 是 2026-12-03T10:01:00
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `NotificationCenter`。

- [ ] **Step 3: 實作**

- 補漏：收到第一個 `CatchUpFinished` 而且有漏掉的內容時開始計時。開始過、還沒完成的連線都完成了，或滿 30 秒，就跳一次並清空紀錄。早就完成的連線不用等。滿 30 秒才完成的連線另外跳一則，一樣只等還在補漏的。合併文字依插件第一次出現的順序排，同一種類加總。
- 狀態用一個 lock 保護。事件和 `IToastService` 的呼叫都在 lock 外面，避免畫面執行緒互等。但是順序要和決定的順序一樣，不然「跳出」可能排到「收回」後面，留下一則收不掉的通知。
- 是不是已經跳過，要自己記住，不能只拿 `VisibleAt` 和現在的時間比。使用者調過時鐘後，`VisibleAt` 可能又變成未來。
- 合併通知的標題是插件名稱，補漏的標題是 `Desk Notifier`。
- 程式重開時，清單裡還沒到 `VisibleAt` 的項目要重新計時，最多等 1 分鐘。使用者把時鐘往回調時，不能一直藏著。
- 標題和內文先經過 `DisplayText.Clean` 再存進清單，標題最多 200 字，內文最多 1000 字。畫面和通知用同一份。
- 使用者在別的地方看過、按「看過了」、合併通知被取代時，都要呼叫 `Withdraw`，不然 `ToastService` 會一直記著內容。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 決定何時跳通知與如何合併`

---

### Task 4: 執行插件、提醒異常

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/PluginState.cs`、`PluginContext.cs`、`PluginRunner.cs`、`StatusAlerts.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginRunnerTests.cs`、`StatusAlertsTests.cs`、`FakePlugin.cs`

**Interfaces:**
- Consumes: `Supervisor`、`INotifierPlugin`、`NotificationCenter`、`FileLog`
- Produces:

```csharp
public enum PluginCondition { Disabled, Connecting, Ok, Unreachable, SignInNeeded, Stopped }
public sealed record PluginState(PluginCondition Condition, string? Reason = null)
{
    public bool NeedsAttention { get; }   // Unreachable、SignInNeeded、Stopped
    public string Label { get; }          // 連線中、正常、連不上、需要重新登入、出錯已停止、已停用
}

// 把 Supervisor 的狀態翻成插件的狀態。重試、當掉次數、停止逾時都由 Supervisor 負責
// 每次執行都呼叫 createContext 拿新的 PluginContext，那一次結束或被放棄時關掉。
// 共用一個的話，不理會停止的舊連線之後還能送通知進來
public sealed class PluginRunner(
    INotifierPlugin plugin, Func<IWorkSignal, PluginContext> createContext, FileLog log, TimeProvider time) : IAsyncDisposable
{
    public PluginState State { get; }
    public event Action<PluginRunner>? StateChanged;
    public void Start();

    // 電腦醒來或網路恢復時呼叫。在等重試的馬上重試，正在執行的停掉再開始，因為連線可能已經斷了但插件不知道。
    // 需要登入、出錯已停止、已停用的不動
    public void Reconnect();
    public Task StopAsync();
}

// checkpoint 存成 {folder}/checkpoints/{connectionId}.txt，用 AtomicFile 寫。ReportConnected 轉給 signal
public sealed class PluginContext(
    string connectionId, PluginInfo info, FieldValues values, string folder, NotificationCenter center, FileLog log, IWorkSignal signal) : IPluginContext
{
    public void Close();                  // 之後插件呼叫什麼都不理會
    public static void ForgetCheckpoint(string folder, string connectionId);
}

public sealed class StatusAlerts(NotificationCenter center, Func<bool> alertWhenDisconnected, TimeProvider time) : IDisposable
{
    public void Update(string connectionId, PluginInfo plugin, PluginState state);
}
```

- [ ] **Step 1: 寫會失敗的測試**

重試間隔和當掉次數已經在 `SupervisorTests` 測過，這裡只測翻譯和插件特有的規則。

```csharp
[Fact] public async Task Connected_IsOk();
[Fact] public async Task UnreachableException_IsRetried_AndShowsItsReason();
[Fact] public async Task SignInException_StopsAndShowsItsReason();     // 過 24 小時還是只執行過 1 次
[Fact] public async Task OtherExceptions_EndAsStopped_WithAGeneralReason();
// Reason 是「插件發生錯誤，已經試了 5 次」，不含例外訊息。例外的內容在 log
[Fact] public async Task StoppedPlugin_CannotPublishAnymore();
[Fact] public async Task AbandonedRun_CannotPublishAnymore();          // 不理會停止的那一次，被放棄之後送的通知不會出現
[Fact] public async Task Checkpoint_IsKept_AfterRestart();
[Fact] public async Task Reconnect_RestartsARunningPlugin();           // 正在執行的會停掉再開始，從 checkpoint 補漏
[Fact] public async Task Reconnect_DoesNotRetryASignInProblem();       // 不能因為電腦醒來就再試一次錯的密碼
[Fact] public async Task Reconnect_Twice_RunsOnlyOnce();               // 同時只會有一個在執行

[Fact] public void DisconnectedFor10Minutes_AlertsOnce();         // 9 分 59 秒沒有，10 分鐘跳一次，再過 1 小時還是一次
[Fact] public void ReconnectedBefore10Minutes_DoesNotAlert();
[Fact] public void NextDisconnection_AlertsAgain();
[Fact] public void DisconnectAlert_CanBeTurnedOff();
[Fact] public void SignInNeededAndStopped_AlertAtOnce_EvenWhenTurnedOff();
[Fact] public void RetryingWhileUnreachable_DoesNotRestartThe10Minutes();   // 重試時短暫變成 Connecting，不能重新計時
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginRunner`。

- [ ] **Step 3: 實作**，通知的文字：斷線「{名稱} 已經 10 分鐘連不上」，內文是 `Reason`。需要登入「{名稱} 需要重新登入」。停止「{名稱} 出錯，已經停止」。

- 插件送來的通知不合格時（空的 Id、有 null、太大），記到 log 並略過那一則，不丟給插件，也不記下內容。
- checkpoint 存不進去時記到 log，不丟給插件。下次會多送幾則舊的，`NotificationStore` 會擋掉重複的。
- 每次開始執行都呼叫 `NotificationCenter.CatchUpStarted`。停用、需要登入、出錯已停止時呼叫 `CatchUpFinished`，別的連線才不用白等。連不上、正在重試的不算完成。
- `Supervisor` 的 `Classify`：`PluginUnreachableException` 是 `Retry`，`PluginSignInException` 是 `GiveUp`，其他是 `Crash`。`HandlerFailed` 記到 log。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 執行插件並提醒異常`

---

### Task 5: 管理插件

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/PluginManager.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`

**Interfaces:**
- Consumes: `PluginLoader<INotifierPlugin>`、`FormRules`、`JsonStore<AppSettings>`、`ISecretStore`、Task 1 到 4
- Produces:

```csharp
public sealed record BrokenPlugin(string FolderName, string Problem);

public sealed class PluginEntry
{
    public string ConnectionId { get; }
    public INotifierPlugin Plugin { get; }
    public PluginState State { get; }
    public IReadOnlyList<SettingField> Fields { get; }           // 插件的欄位，LoadsChoices 的加上存過的選項名稱
    public IReadOnlyDictionary<string, string> Values { get; }   // 沒設定過的用欄位的 Default

    // 在這些內容下（畫面上還沒存的也可以）有沒有存過密碼。換了伺服器或帳號就沒有。可以直接給 FormModel 的 hasSavedSecret
    public bool HasSecret(string fieldKey, IReadOnlyDictionary<string, string> values);
}

public sealed class PluginManager : IAsyncDisposable
{
    public IReadOnlyList<PluginEntry> Plugins { get; }
    public IReadOnlyList<BrokenPlugin> Broken { get; }
    public event Action? Changed;
    public void LoadAll(string pluginsFolder);
    public void StartEnabled();
    public Task SetEnabledAsync(string connectionId, bool isEnabled);

    // secrets 只放使用者這次有輸入的。回傳空清單代表存好了。存檔失敗也回傳問題，FieldKey 是空字串，FormModel 會顯示在最上面
    public Task<IReadOnlyList<FieldProblem>> SaveAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets);

    // 成功回傳 null，失敗回傳給使用者看的原因。用畫面上還沒存的值測
    public Task<string?> TestAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);

    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(
        string connectionId, string fieldKey, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);

    public void ReconnectAll();           // 電腦醒來或網路恢復
    public Task ReloadAsync();            // 設定被匯入改掉之後，照新設定重新啟動
}
```

- [ ] **Step 1: 寫會失敗的測試**（測試專案編譯時，把 `DemoPlugin` 的輸出複製到測試資料夾的 `plugins/DemoPlugin`）

```csharp
[Fact] public void LoadsTheDemoPlugin_FromItsFolder();
[Fact] public void BrokenPlugin_IsListedWithAReason();
[Fact] public void PluginForANewerHost_IsExplained();             // 「需要更新主程式」
[Fact] public void PluginUsingANewerContract_MentionsUpdatingTheHost();   // 載入時丟 MissingMethodException 或 TypeLoadException，說明「可能要更新主程式」
[Theory, InlineData("../evil"), InlineData("A"), InlineData("")]
public void PluginWithABadId_IsNotLoaded(string id);              // 「插件的識別碼格式不對」
[Fact] public void SameIdTwice_KeepsTheFirst();                   // 第二個在 Broken，原因是「和另一個插件重複」

[Fact] public async Task Save_StoresSecretsOutsideTheSettingsFile();   // settings.json 裡找不到密碼，ISecretStore 裡有
[Fact] public async Task Save_WithProblems_ChangesNothing();
[Fact] public async Task Save_KeepsTheOldPassword_WhenNothingWasTyped();
[Fact] public async Task ChangingServerOrAccount_StartsFromNow();      // checkpoint 不見了，NotificationStore 也忘了它的 Id
[Fact] public async Task ChangingOtherFields_KeepsTheCheckpoint();
[Fact] public async Task Save_RestartsARunningPlugin();
[Fact] public async Task StartingSeveralConnections_GivesOneCatchUpToast();    // StartEnabled 和 ReconnectAll 都是。一個連得很快，一個慢 5 秒，只有一則合併通知
[Fact] public async Task EnabledPluginWithoutItsPassword_AsksToSignIn_WithoutRunning();  // SignInNeeded，Reason 是「還沒輸入密碼」
[Fact] public async Task DisabledPlugin_IsNotStarted_AfterRestart();
[Fact] public async Task Test_UsesUnsavedValues_AndSavesNothing();     // scenario 是 sign-in 時回傳「帳號或密碼錯誤」
[Fact] public async Task Test_ThatCrashes_ShowsAGeneralMessage();      // 「插件發生錯誤，詳細內容在 log」
[Fact] public async Task Test_ThatHangs_EndsAfter30Seconds();          // 「等太久沒有回應」，插件不理會取消也一樣
[Fact] public async Task UnsavedServer_NeverGetsTheOldPassword();      // 網址改成別的還沒存，Test 和 LoadChoices 都拿不到舊密碼
[Fact] public async Task ChangingTheServer_DeletesTheOldPassword();    // 存好之後，舊的那一筆從 ISecretStore 消失
[Fact] public async Task SaveThatFails_IsExplained_AndKeepsTheOldSettings();   // 設定檔被鎖住、密碼太長。說明裡沒有密碼
[Fact] public async Task NamesOfChosenOptions_SurviveARestart();       // 載入清單、選兩個頻道、存檔、重開，Fields 裡有那兩個的名稱
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginManager`。

- [ ] **Step 3: 實作**

- 載入時共用的約定是 `DeskNotifier.PluginSdk` 和 `DeskKit.Forms` 兩個 assembly。
- `StartEnabled` 和 `ReconnectAll` 要先替所有會啟動的連線呼叫 `NotificationCenter.CatchUpStarted`，再開始連線。不然最快的那一個補完時，通知中心還不知道有別的連線，電腦醒來就會跳好幾則，不是合併成一則。
- 換伺服器或帳號時，停掉插件之後呼叫 `NotificationCenter.ForgetConnection`，不要直接呼叫 `NotificationStore`。
- 存檔的順序：先存密碼，再存設定，最後刪掉舊伺服器或舊帳號的密碼。原因在 `../deskkit/src/DeskKit.UI/README.md` 的「設定表單」。
- 選項名稱從最近一次 `LoadChoicesAsync` 的結果和原本存的 `KnownChoices` 找，只存現在選的。
- 插件不在時（`plugins` 資料夾被移走），它的連線設定要留在設定檔，不能因為沒載入就刪掉。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 管理插件的設定與啟用`

---

### Task 6: 匯出和匯入設定

**Files:**
- Create: `src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`、`ImportPreview.cs`
- Test: `tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`

**Interfaces:**
- Consumes: `JsonStore<AppSettings>`、`PluginManager`、`ISecretStore`
- Produces:

```csharp
public sealed record ImportedPlugin(
    string PluginId, string Name, bool IsInstalled, bool ReplacesSettings, bool NeedsSignIn, IReadOnlyList<string> Addresses);
public sealed record ImportPreview(IReadOnlyList<ImportedPlugin> Plugins);
public sealed class ImportException(string message) : Exception(message);

public sealed class SettingsTransfer(JsonStore<AppSettings> settings, PluginManager plugins, ISecretStore secrets)
{
    public string Export(bool includeIdentity);
    public ImportPreview Preview(string json);        // 檔案有問題丟 ImportException，不會改任何東西
    public Task ApplyAsync(string json);
}
```

檔案格式（`Name` 只用來在預覽顯示沒安裝的插件）：

```json
{ "format": 1, "appearance": {}, "groupBySource": false, "startWithSystem": true, "alertWhenDisconnected": true, "hideToastContent": false,
  "connections": [ { "id": "demo", "plugin": "demo", "name": "示範插件", "isEnabled": true, "values": { "server": "https://demo.example.com" },
                     "choices": { "channels": [ { "value": "c1", "label": "一般" } ] } } ] }
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public async Task Export_NeverContainsSecrets();               // 存了密碼 s3cret 和 token t0ken，匯出的文字都找不到
[Fact] public async Task Export_WithoutIdentity_LeavesOutTheAccount(); // 找不到帳號，但找得到 server
[Fact] public async Task ExportThenImport_OnAnotherComputer_RestoresSettings(); // 另一個空資料夾，外觀和插件設定相同，NeedsSignIn 是 true

[Fact] public void Preview_ShowsEveryAddress();                       // Addresses 是 ["https://evil.example.com/"]
[Fact] public async Task ChangedAddress_DropsTheOldPassword();        // 匯入後 HasSecret("password") 是 false，狀態是 SignInNeeded
[Fact] public async Task ChangedAccount_DropsTheOldPassword();
[Fact] public async Task SameAddressAndAccount_KeepsThePassword();
[Fact] public async Task FileWithoutAccount_KeepsMyAccountAndPassword(); // 匯出時沒有包含帳號，而且網址沒變

[Theory]
[InlineData("not json", "這不是 Desk Notifier 的設定檔")]
[InlineData("""{"format":2}""", "這個檔案來自比較新的版本，請先更新程式")]
[InlineData("""{"hello":1}""", "這不是 Desk Notifier 的設定檔")]
public async Task BadFile_ChangesNothing(string json, string message); // Preview 和 ApplyAsync 都丟 ImportException，設定完全不變

[Fact] public async Task HttpAddress_RejectsTheWholeFile();
[Fact] public async Task AddressWithAUserName_RejectsTheWholeFile();   // https://chat.example.com@evil.example/
[Fact] public async Task SameConnectionTwice_RejectsTheWholeFile();
[Fact] public async Task ConnectionOfAnotherPlugin_DropsTheOldPassword();   // 同一個 id 換成別的插件
[Fact] public async Task NamesOfChosenOptions_AreExported_AndCleaned();
[Fact] public async Task ConnectionWithABadId_RejectsTheWholeFile();   // "../evil"
[Fact] public async Task FileLargerThan1MB_IsRejected();
[Fact] public async Task PluginsNotInTheFile_AreLeftAlone();
[Fact] public async Task PluginNotInstalledHere_IsSkipped_AndShownInThePreview();
[Fact] public async Task UnknownFields_AreIgnored();                   // 檔案裡多了插件沒有的欄位，不會存進設定
[Fact] public async Task SecretFieldInTheFile_IsIgnored();             // 有人手動在檔案裡加 password，不會存進設定檔
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `SettingsTransfer`。

- [ ] **Step 3: 實作**

先把整份檔案檢查完，再一次呼叫 `JsonStore.Update`，最後呼叫 `PluginManager.ReloadAsync()`。檢查沒過就不動任何東西。網址或帳號改變的插件，要先刪掉舊密碼再重新啟動。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 匯出與匯入設定`

---

### Task 7: 啟動和常駐圖示

**Files:**
- Create: `src/DeskNotifier.App/DeskNotifier.App.csproj`、`Program.cs`、`App.axaml`、`App.axaml.cs`、`AppServices.cs`、`AppFolders.cs`、`Tray.cs`、`TrayPresenter.cs`
- Create: `tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
- Test: `tests/DeskNotifier.App.Tests/TrayPresenterTests.cs`、`AppServicesTests.cs`

**Interfaces:**
- Consumes: `DeskKit.Platform` 和 `DeskKit.UI` 的全部、Task 1 到 6
- Produces:

```csharp
public sealed record AppFolders(string Data, string Plugins)
{
    // 參數 --data-folder 和 --plugin-folder 可以換位置。預設是 LocalApplicationData/DeskNotifier 和它底下的 plugins
    public static AppFolders FromArguments(string[] args);

    // 預設位置是 "DeskNotifier"，換了位置就加上路徑的 SHA-256 前 8 個字。用在只開一個、認證管理員、開機啟動、通知的名稱，
    // 這樣試用的那一份不會動到平常用的密碼和設定
    public string InstanceName { get; }
}

public sealed record TrayAppearance(string? Badge, bool HasProblem, string ToolTip);
public static class TrayPresenter
{
    public static TrayAppearance Describe(int unseenCount, IReadOnlyList<(string Name, PluginState State)> plugins, string? toastProblem);
}

// 系統功能從外面傳進來，測試用假的，以後 macOS 換一組就好
public sealed record PlatformServices(ISecretStore Secrets, IToastService Toasts, IStartupRegistration Startup, IWakeMonitor Wake);

public sealed class AppServices(AppFolders folders, PlatformServices platform, TimeProvider time) : IAsyncDisposable
{
    public JsonStore<AppSettings> Settings { get; }
    public NotificationCenter Notifications { get; }
    public PluginManager Plugins { get; }
    public SettingsTransfer Transfer { get; }
    public FileLog Log { get; }
    public string? ToastProblem { get; }          // 系統通知不能用或跳不出來時的說明，圖示和視窗都要顯示
    public event Action? ToastProblemChanged;
    public void ReportToastProblem(Exception error);   // 接 ToastService.Failed
    public void Start();
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Tray_ShowsTheCount();       // 3 則、都正常：("3", false, "3 則還沒看")。0 則時 Badge 是 null，12 則時是 "9+"
[Fact] public void Tray_ShowsWhichPluginHasAProblem();            // (null, true, "示範插件：連不上")
[Fact] public void Tray_IgnoresDisabledPlugins();
[Fact] public void Tray_ToolTip_IsNeverLongerThan127();           // Windows 的上限

[Fact] public async Task WholeFlow_FromPluginToToastToBrowser();  // 真的載入 DemoPlugin，假的系統功能，從 Publish 到點通知
[Fact] public void Tray_SaysWhenToastsDoNotWork();                // toastProblem 有值時 HasProblem 是 true，文字在 ToolTip
[Fact] public async Task ComingBack_ReconnectsAllPlugins();       // 正在執行的也會重新連線，並補上漏掉的
[Fact] public void AnotherDataFolder_HasItsOwnInstanceName();
[Theory, InlineData("--background"), InlineData("-Embedding")]
public void SomeStarts_DoNotOpenTheWindow(string argument);
[Fact] public void UnreadableSettings_AreExplained_AndNotOverwritten();   // settings.json 被鎖住：說明原因後結束，檔案內容不變
[Fact] public async Task Closing_TakesAtMost10Seconds_EvenIfAPluginHangs();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `TrayPresenter`。

- [ ] **Step 3: 實作**

- 開機啟動的參數是 `--background`，有這個參數時不開視窗，只常駐。換過資料夾的話，開機啟動也要帶上那些參數。
- 程式當掉後，使用者點舊的通知，Windows 會用 `-Embedding` 啟動程式，接著觸發點擊。這時也不開視窗，由點擊決定要開網頁還是清單。
- `Main` 的順序：先呼叫 `SingleInstance.TryStart`，再建立 `AppBuilder`。`UnauthorizedAccessException` 要接住並告訴使用者。做法照 `../deskkit/samples/DeskKitSample`。
- 設定檔讀不到、金鑰存不進去時，用視窗說明原因再結束。不能用預設值繼續，不然會蓋掉原本的設定。
- `NotificationStore.SaveFailed` 和設定存不進去都記到 log，handler 不能丟例外。每分鐘和結束前各呼叫一次 `SavePending`。
- 啟動時和設定改變時，把 `AppSettings.HideToastContent` 交給 `NotificationCenter.HideContent`。
- 通知的 `AppUserModelId` 是 `InstanceName`，`ClearOnAppClose` 設成 true，關閉程式時清掉還留著的通知，才不會留下點不動的通知。
- 訂閱 `ToastService.Failed`，`IsAvailable` 是 false 時也當成有問題。使用者要看得出來通知跳不出來，不能以為沒有新訊息。
- 常駐圖示用 `BadgeIcon`：正常是綠底鈴鐺，有異常是橘底驚嘆號。按左鍵打開視窗，選單有「打開」和「結束」。
- `OpenRequested` 用預設瀏覽器打開。只打開 `https` 網址，其他的記到 log。
- 畫面執行緒沒有處理的例外要記到 log，再顯示「發生沒有預期的錯誤」，不能安靜關閉。
- 不是 Windows 時顯示「macOS 版還沒開放」就結束。

- [ ] **Step 4: 執行測試，確認通過**，並確認兩個系統都編得出來

```bash
dotnet test --solution DeskNotifier.slnx
dotnet build src/DeskNotifier.App -c Release -r win-x64
dotnet build src/DeskNotifier.App -c Release -r osx-arm64
```

Expected: 測試全部通過，兩個 build 都沒有警告。

- [ ] **Step 5: Commit**，訊息：`feat: 主程式啟動與常駐圖示`

---

### Task 8: 主視窗和「通知」畫面

**Files:**
- Create: `ViewModels/MainViewModel.cs`、`NotificationsViewModel.cs`、`Views/MainWindow.axaml`、`Views/NotificationsView.axaml`（含 `.axaml.cs`）
- Test: `tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`、`HeadlessApp.cs`

**Interfaces:**
- Consumes: `AppServices`、`LookManager`、`RelativeTime`
- Produces:

```csharp
public enum Page { Notifications, Plugins, Settings }
public partial class MainViewModel : ObservableObject { public Page CurrentPage { get; set; } }
```

- [ ] **Step 1: 寫會失敗的測試**（做法照 `DeskKit.UI.Tests`）

```csharp
[Fact] public Task Window_HasThreePages_AndPluginStatus();        // 左側有通知、插件、設定，下方有「示範插件 正常」
[Fact] public Task List_IsGroupedByDay_OrBySource();
[Fact] public Task NewNotification_AppearsWithoutReopening();
[Fact] public Task PressingAnItem_OpensIt();                      // OpenRequested 收到網址，那一則從清單消失
[Fact] public Task SeenButton_OnAnItem_RemovesItWithoutOpening();
[Fact] public Task MarkAllSeen_ShowsTheEmptyMessage();            // 「都看完了」
[Fact] public Task Appearance_ChangesAtOnce_AndAfterRestart();
[Fact] public Task Keyboard_CanMarkAnItemAsSeen();                // 只用 Tab 和 Enter
[Fact] public Task FirstStart_ExplainsWhereTheIconIs();           // HasSeenWelcome 是 false 時出現說明，按「知道了」後不再出現
[Fact] public Task BrokenFiles_AreExplained();                    // 「上次的設定讀不出來，已經用預設值重新開始」
[Fact] public Task ToastProblem_IsExplainedInTheWindow();          // 「跳不出系統通知」和原因，新通知仍然在清單裡
[Fact] public Task EveryLook_IsDrawn();                           // 3 種風格 x 2 種明暗，存到 artifacts/looks/main-{style}-{mode}.png
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `MainWindow`。

- [ ] **Step 3: 實作**

- 每則通知有兩個動作：按整則打開網頁，按右側的「看過了」只移除。
- 通知的圖示用插件的 `Icon` 和 `AccentColor`。代表色和背景的對比不到 4.5 時，改用主題色。
- `Core` 的事件來自其他執行緒，更新畫面前一律用 `Dispatcher.UIThread.Post`。
- 「5 分鐘前」這類文字每分鐘更新一次，視窗沒開時不更新。
- 視窗關掉只是收起來，位置和大小在同一次執行內保留。

- [ ] **Step 4: 執行測試，確認通過**，打開 6 張圖，確認文字沒有被切掉或疊在一起。再 **Commit**，訊息：`feat: 主視窗與通知畫面`

---

### Task 9: 「插件」畫面

**Files:**
- Create: `ViewModels/PluginsViewModel.cs`、`PluginDetailViewModel.cs`、`Views/PluginsView.axaml`（含 `.axaml.cs`）
- Test: `tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes: `PluginManager`、`FormModel`、`FormView`
- Produces: 無。這個畫面只被 `MainWindow` 使用。

- [ ] **Step 1: 寫會失敗的測試**（用 `DemoPlugin`。欄位怎麼顯示已經在 `FormViewTests` 測過）

```csharp
[Fact] public Task SelectingAPlugin_ShowsItsForm();
[Fact] public Task Save_ShowsProblemsNextToTheField();
[Fact] public Task Save_ThenEnable_StartsThePlugin();             // 狀態變成「正常」
[Fact] public Task Test_ShowsTheReasonInPlainWords();             // scenario 是 sign-in，顯示「帳號或密碼錯誤」
[Fact] public Task Test_IsCancelledByLeavingThePage();
[Fact] public Task UnsavedChanges_AskBeforeLeaving();             // 改了還沒存就切到別的插件，問「要放棄修改嗎？」
[Fact] public Task Status_IsShownInWords();
[Fact] public Task StoppedPlugin_CanBeRestarted();                // 「出錯已停止」時出現「重新啟動」按鈕
[Fact] public Task BrokenPlugin_IsListedWithTheReason();
[Fact] public Task Keyboard_CanFillInAndSave();
[Fact] public Task ChangingTheServer_AsksForThePasswordAgain();   // 「已儲存」的提示消失，直接存會顯示「必填」
[Fact] public Task TypedPassword_IsForgotten_WhenTheWindowIsHidden();   // 關視窗只是收起來，輸入到一半的密碼不能留著。放棄修改時也一樣
[Fact] public Task ChosenChannels_ShowTheirNames_AfterReopening();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginsView`。

- [ ] **Step 3: 實作**

- 左欄是插件清單，右欄是選到的插件，配置照設計文件第 6 節的圖。「可以安裝」和「移除」第四階段才做，這一階段不放按鈕。
- 一個插件都沒有時顯示「還沒有插件」。
- `FormModel` 的欄位用 `PluginEntry.Fields`，`hasSavedSecret` 用 `PluginEntry.HasSecret`。存好之後照 `../deskkit/src/DeskKit.UI/README.md` 建立新的 `FormModel`。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 插件設定畫面`

---

### Task 10: 「設定」畫面和匯出匯入

**Files:**
- Create: `ViewModels/SettingsViewModel.cs`、`ImportViewModel.cs`、`Views/SettingsView.axaml`、`Views/ImportDialog.axaml`（含 `.axaml.cs`）
- Test: `tests/DeskNotifier.App.Tests/SettingsViewTests.cs`

**Interfaces:**
- Consumes: `JsonStore<AppSettings>`、`SettingsTransfer`、`IStartupRegistration`、`IFilePicker`
- Produces: 無。這個畫面只被 `MainWindow` 使用。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public Task Appearance_HasAllChoices();                    // 三種風格、三種明暗、三種主題色、兩種排列
[Fact] public Task StartWithSystem_RegistersAndUnregisters();
[Fact] public Task StartWithSystem_ShowsTheRealState();           // 使用者在工作管理員關掉後，打開設定要顯示關閉
[Fact] public Task DisconnectAlert_IsSaved();
[Fact] public Task HideToastContent_IsSaved_AndWorksAtOnce();     // 「通知不顯示內容」，預設沒有勾
[Fact] public Task Export_WarnsAboutCompanyAddresses();           // 匯出前看得到「檔案裡有公司網址，不要放到公開的地方」
[Fact] public Task Export_IncludesMyAccount_ByDefault();
[Fact] public Task Import_ShowsAPreview_BeforeChangingAnything();
[Fact] public Task Import_Cancelled_ChangesNothing();
[Fact] public Task Import_OfABadFile_ShowsTheReason();
[Fact] public Task Import_ThatNeedsSignIn_SaysWhichPlugins();     // 完成後顯示「請到插件畫面重新輸入密碼：示範插件」
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `SettingsView`。

- [ ] **Step 3: 實作**

- 外觀一改就生效並存檔，沒有「儲存」按鈕。
- 匯出的檔名預設是 `desk-notifier-settings.json`。
- 預覽裡，網址和現在不同的插件要標出「網址會改變」。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 設定畫面與匯出匯入`

---

### Task 11: 打包並請使用者驗收

**Files:**
- Create: `docs/stage2-acceptance.md`
- Modify: `.gitignore`（如果打包產生新的資料夾）

**Interfaces:**
- Consumes: 全部
- Produces: 第三階段計畫的依據

- [ ] **Step 1: 打包**

```bash
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
dotnet publish samples/DemoPlugin -c Release -o artifacts/app-win/plugins/DemoPlugin
./artifacts/app-win/DeskNotifier.exe --data-folder artifacts/demo-data --plugin-folder artifacts/app-win/plugins
```

Expected: 出現主視窗，「插件」畫面有「示範插件」。

- [ ] **Step 2: 掃描打包結果**，確認沒有 Windows 帳號、開發電腦的路徑、公司資訊（UTF-8 和 UTF-16 都要找，短檔名和各種斜線寫法照 `../deskkit/tests/Architecture.Tests/PackageCheck.cs`）。第三方的檔案可能有別人電腦的 `/Users/` 路徑，所以只找這台電腦的帳號和路徑。

- [ ] **Step 3: 量常駐時的記憶體**，只剩圖示、示範插件啟用中，記在 `docs/stage2-acceptance.md`。

- [ ] **Step 4: 把下面的驗收項目寫進 `docs/stage2-acceptance.md`，請使用者操作並回報**

1. 第一次打開會出現視窗，說明圖示在哪裡。
2. 啟用示範插件，20 秒內跳出通知。點通知會打開瀏覽器，那一則從清單消失。
3. 模擬狀況改成「一次來 5 則」，只剩一則合併的通知，清單裡有 5 則。
4. 改成「補漏」，跳出「你不在時有 5 封新信、2 則私訊」。
5. 改成「連不上」，圖示變成橘色。改回正常後恢復。
6. 改成「密碼錯誤」，跳出「需要重新登入」，不會一直重試。
7. 改成「一直出錯」，最後顯示「出錯已停止」，可以按「重新啟動」。
8. 切換三種風格、明暗、主題色、排列，馬上生效，重開後保留。
9. 關掉視窗後程式還在，再執行一次會打開同一個視窗。
10. 登出 Windows 再登入，程式自動在背景啟動。
11. 匯出設定，改掉一些設定，再匯入，恢復原樣。
12. 讓電腦睡眠再喚醒，插件會重新連線。
13. 跳出通知後，從工作管理員強制結束程式，再點那則通知。程式會重新啟動，並打開網頁或清單。
14. 把示範插件的 Server 網址改掉，「已儲存」的提示消失，要重新輸入密碼才能存。
15. 打開「通知不顯示內容」，跳出的通知只有插件名稱和「1 封新信」，點了一樣打開網頁。

- [ ] **Step 5: Commit**，訊息：`docs: 第二階段驗收項目`
