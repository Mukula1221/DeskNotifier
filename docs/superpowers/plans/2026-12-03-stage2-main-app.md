# 第二階段：主程式 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 做出可以每天開著的主程式：常駐圖示、系統通知、通知清單、插件設定、外觀設定、匯出匯入。先用一個「示範插件」產生假通知，確認整套流程能用。

**Architecture:** 分三層。`PluginSdk` 是主程式和插件之間的約定。`Core` 是不含畫面的規則：要不要跳、怎麼合併、怎麼重試、怎麼存檔。`App` 是 Avalonia 畫面，加上 Windows 才有的功能（常駐圖示、通知、存密碼、開機啟動）。規則都在 `Core`，所以可以自動測試，以後加 macOS 也只要補 `App` 裡的系統功能。

**Tech Stack:** C#、.NET 10、Avalonia 12.2.1、Avalonia.Labs.Notifications 12.2.0、CommunityToolkit.Mvvm 8.4.2、Microsoft.Win32.SystemEvents 11.0.0、xunit.v3 4.0.3、Avalonia.Headless 12.2.1、Microsoft.Extensions.TimeProvider.Testing 11.0.1

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 6 到 10 節、第 14 節第 2 步）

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
- `Core` 不能參考 Avalonia，也不能直接使用 `DateTime.Now` 或 `Task.Delay(TimeSpan)`，一律透過 `TimeProvider`，規則才能測試。
- `PluginSdk` 不能參考任何套件。
- `TargetFramework` 是 `net10.0`，`Nullable` 和 `TreatWarningsAsErrors` 已經在 `Directory.Build.props` 開啟。
- 介面文字和註解用繁體中文。註解只寫「為什麼」。
- 外觀的顏色值照設計文件第 6 節的配色表。狀態圓點固定用 `#1D9E75`，不跟主題色。
- commit 只能在 `feature/stage2-main-app` 分支，從 `feature/stage1-feasibility` 開出來。一律列出檔名，不用 `git add -A`。不 push。
- commit 前確認 `git var GIT_AUTHOR_IDENT` 是 `Mukula1221`。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。

## Review Focus

1. 存設定存到一半，程式被關掉或電腦斷電。下次打開時設定要完整，不是壞掉的檔案。（Task 2）
2. 一則通知使用者已經看過，程式重開後插件又送同一則。不能再跳一次。（Task 4）
3. 插件卡住，不理會停止的要求。按「結束」時程式要在 10 秒左右關掉，不能一直掛著。（Task 6）
4. 匯入檔被人改過，網址換成假的主機。預覽要看得到新網址，舊密碼不能送過去。（Task 8）
5. 通知中心還留著上次執行時的通知，使用者現在才點。程式要打開清單，不能當掉。（Task 5）

## 檔案結構

```
src/
  DeskNotifier.PluginSdk/       插件作者會用到的約定，沒有邏輯
  DeskNotifier.Core/
    Settings/                   設定的內容和存檔
    Secrets/ISecretStore.cs     存密碼的介面
    Notifications/              還沒看的清單、跳通知和合併的規則
    Plugins/                    載入、執行、重試、停止插件
    Transfer/                   匯出和匯入
    FileLog.cs                  寫 log，保留 7 天
  DeskNotifier.App/
    Program.cs、App.axaml       啟動
    AppServices.cs              把所有零件組起來
    Platform/                   系統功能的介面
    Platform/Windows/           Windows 的做法
    Look/                       配色和三種風格
    ViewModels/、Views/         通知、插件、設定三個畫面
samples/DemoPlugin/             示範插件
tests/
  DeskNotifier.Core.Tests/
  DeskNotifier.App.Tests/
```

`probe/` 保留不動。配色和三種風格可以從 `probe/ShellTrial/Look` 複製過來改，不要互相參考。

---

### Task 1: 插件的約定

**Files:**
- Create: `src/DeskNotifier.PluginSdk/DeskNotifier.PluginSdk.csproj`、`INotifierPlugin.cs`、`PluginInfo.cs`、`SettingField.cs`、`PluginValues.cs`、`NotificationItem.cs`、`IPluginContext.cs`、`PluginExceptions.cs`
- Create: `tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
- Modify: `DeskNotifier.slnx`
- Test: `tests/DeskNotifier.Core.Tests/PluginValuesTests.cs`、`SettingFieldTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskNotifier.PluginSdk;

public interface INotifierPlugin
{
    PluginInfo Info { get; }
    IReadOnlyList<SettingField> Fields { get; }

    // 連不到或登入失敗時丟下面兩種例外，正常結束代表成功
    Task TestConnectionAsync(PluginValues values, CancellationToken ct);

    Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, PluginValues values, CancellationToken ct);

    // 一直執行到 ct 取消。斷線就丟 PluginUnreachableException，主程式會負責重試
    Task RunAsync(IPluginContext context, CancellationToken ct);
}

// Icon 是 24x24 的 SVG path，AccentColor 是 #RRGGBB
public sealed record PluginInfo(
    string Id, string Name, string Description, Version Version, Version MinimumHostVersion, string Icon, string AccentColor);

public enum FieldKind { Text, Url, Secret, Choice, Toggle, MultiChoice }
public sealed record FieldChoice(string Value, string Label);
public sealed record FieldCondition(string Key, string Value);

public sealed record SettingField(string Key, string Label, FieldKind Kind)
{
    public string? Help { get; init; }
    public string Default { get; init; } = "";
    public bool IsRequired { get; init; }
    public bool IsIdentity { get; init; }
    public IReadOnlyList<FieldChoice> Choices { get; init; }   // 預設是空的
    public bool LoadsChoices { get; init; }                    // true 時用 LoadChoicesAsync 取得選項
    public FieldCondition? VisibleWhen { get; init; }
    public bool IsVisible(IReadOnlyDictionary<string, string> values);
}

// 勾選存成 "true"／"false"，多選存成 JSON 字串陣列
public sealed class PluginValues(IReadOnlyDictionary<string, string> values, Func<string, string?> readSecret)
{
    public string Text(string key);
    public bool Toggle(string key);
    public IReadOnlyList<string> List(string key);
    public Uri Url(string key);
    public string? Secret(string key);
}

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
    PluginValues Values { get; }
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
```

- [ ] **Step 1: 開分支**

```bash
git switch -c feature/stage2-main-app
git var GIT_AUTHOR_IDENT
```

Expected: 開頭是 `Mukula1221`。

- [ ] **Step 2: 寫會失敗的測試**

```csharp
private static PluginValues Values(params (string Key, string Value)[] pairs) =>
    new(pairs.ToDictionary(p => p.Key, p => p.Value), key => key == "password" ? "s3cret" : null);

[Fact] public void Toggle_IsTrue_OnlyForTrue() { Assert.True(Values(("a", "true")).Toggle("a")); Assert.False(Values(("a", "")).Toggle("a")); Assert.False(Values().Toggle("a")); }
[Fact] public void List_ReadsJsonArray() => Assert.Equal(["x,1", "y"], Values(("a", """["x,1","y"]""")).List("a"));
[Fact] public void List_IsEmpty_WhenMissing() => Assert.Empty(Values().List("a"));
[Fact] public void Url_RejectsHttp() => Assert.Throws<FormatException>(() => Values(("a", "http://example.com")).Url("a"));
[Fact] public void ToString_DoesNotShowSecrets() => Assert.DoesNotContain("s3cret", Values(("a", "b")).ToString());

[Fact]
public void Field_IsVisible_OnlyWhenItsConditionMatches()
{
    var token = new SettingField("token", "Token", FieldKind.Secret) { VisibleWhen = new("login", "token") };
    Assert.True(token.IsVisible(new Dictionary<string, string> { ["login"] = "token" }));
    Assert.False(token.IsVisible(new Dictionary<string, string> { ["login"] = "password" }));
    Assert.False(token.IsVisible(new Dictionary<string, string>()));
}
```

- [ ] **Step 3: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginValues`。

- [ ] **Step 4: 實作**，然後執行同一個指令，Expected: 全部通過。

- [ ] **Step 5: Commit**，訊息：`feat: 定義主程式和插件的約定`

---

### Task 2: 設定和 log

**Files:**
- Create: `src/DeskNotifier.Core/DeskNotifier.Core.csproj`、`Settings/AppSettings.cs`、`Settings/SettingsStore.cs`、`FileLog.cs`
- Modify: `tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`（加上 `Microsoft.Extensions.TimeProvider.Testing` 11.0.1）
- Test: `tests/DeskNotifier.Core.Tests/SettingsStoreTests.cs`、`FileLogTests.cs`

**Interfaces:**
- Produces:

```csharp
public enum LookStyle { Cards, Lines, Compact }
public enum ColorMode { System, Light, Dark }
public enum AccentColor { Teal, Blue, Coral }

public sealed record Appearance(LookStyle Style, ColorMode Mode, AccentColor Accent, bool GroupBySource)
{
    public static Appearance Default { get; }   // Cards、System、Teal、false
}

public sealed record PluginSettings(bool IsEnabled, IReadOnlyDictionary<string, string> Values);

public sealed record AppSettings(
    Appearance Appearance, bool StartWithSystem, bool AlertWhenDisconnected, bool HasSeenWelcome,
    IReadOnlyDictionary<string, PluginSettings> Plugins)
{
    public static AppSettings Default { get; }  // 開機啟動和斷線通知都是 true，HasSeenWelcome 是 false
}

public sealed class SettingsStore(string folder)
{
    public AppSettings Current { get; }
    public bool WasBroken { get; }              // 上次的檔案讀不出來，已經用預設值重新開始
    public event Action? Changed;
    public void Update(Func<AppSettings, AppSettings> change);
}

public sealed class FileLog(string folder, TimeProvider time)
{
    public void Write(string source, string message);
    public void Write(string source, Exception error);   // 記例外的類別、訊息、stack trace
}
```

- [ ] **Step 1: 寫會失敗的測試**（每個測試用自己的暫存資料夾）

```csharp
[Fact] // Update 後用同一個資料夾建立新的 SettingsStore
public void Update_IsKept_AfterRestart();            // 改 Accent 為 Coral、加一個插件設定，重開後都還在

[Fact]
public void BrokenFile_StartsOver_AndKeepsTheOldFile()
{
    File.WriteAllText(Path.Combine(_folder, "settings.json"), "{ not json");
    var store = new SettingsStore(_folder);
    Assert.True(store.WasBroken);
    Assert.Equal(AppSettings.Default.Appearance, store.Current.Appearance);
    Assert.Equal("{ not json", File.ReadAllText(Path.Combine(_folder, "settings.broken.json")));
}

[Fact] // 模擬存到一半：資料夾裡留著寫了一半的 settings.json.tmp
public void HalfWrittenTempFile_DoesNotAffectTheRealFile();

[Fact] // 檔案裡沒有的新欄位用預設值，不認得的欄位略過
public void OlderFile_StillLoads();

[Fact] public void Log_DeletesFilesOlderThan7Days();  // 用 FakeTimeProvider，留下第 7 天的，刪掉第 8 天的
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `SettingsStore`。

- [ ] **Step 3: 實作**

- 存檔先寫 `settings.json.tmp`，用 `FileStream.Flush(flushToDisk: true)` 確定寫進磁碟，再用 `File.Move(overwrite: true)` 換掉舊檔。
- JSON 用 `System.Text.Json`，列舉存成文字。
- log 檔名是 `yyyy-MM-dd.log`，放在 `logs` 子資料夾。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 儲存設定與 log`

---

### Task 3: 存密碼

**Files:**
- Create: `src/DeskNotifier.Core/Secrets/ISecretStore.cs`
- Create: `src/DeskNotifier.App/DeskNotifier.App.csproj`、`Platform/Windows/WindowsSecretStore.cs`
- Create: `tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`、`tests/DeskNotifier.Core.Tests/MemorySecretStore.cs`
- Test: `tests/DeskNotifier.App.Tests/WindowsSecretStoreTests.cs`

**Interfaces:**
- Produces:

```csharp
public interface ISecretStore
{
    string? Read(string name);
    void Write(string name, string value);
    void Delete(string name);          // 沒有這個名稱時不做任何事
}

public static class SecretNames
{
    public const string StoreKey = "store-key";
    public static string ForPlugin(string pluginId, string fieldKey);   // "plugin/{pluginId}/{fieldKey}"
}

// prefix 讓測試不會碰到真的資料，正式版是 "DeskNotifier"
public sealed class WindowsSecretStore(string prefix = "DeskNotifier") : ISecretStore;
```

- [ ] **Step 1: 寫會失敗的測試**（非 Windows 用 `Assert.SkipUnless` 略過，`prefix` 用隨機字串，測完刪掉）

```csharp
[Fact] public void WriteThenRead_ReturnsTheSameValue();        // 值是 "密碼 p@ss\n123"，包含中文和換行
[Fact] public void Write_ReplacesTheOldValue();
[Fact] public void Read_IsNull_WhenMissing();
[Fact] public void Delete_Twice_IsFine();
[Fact] public void Names_DoNotMixUp();                         // plugin/a/password 和 plugin/b/password 各自獨立
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `WindowsSecretStore`。

- [ ] **Step 3: 實作**

用 `advapi32` 的 `CredWriteW`、`CredReadW`、`CredDeleteW`，類型是 `CRED_TYPE_GENERIC`，保存範圍是 `CRED_PERSIST_LOCAL_MACHINE`，內容是 UTF-8。找不到（錯誤碼 1168）回傳 `null`，其他錯誤丟 `Win32Exception`。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 用 Windows 認證管理員存密碼`

---

### Task 4: 還沒看的通知清單

**Files:**
- Create: `src/DeskNotifier.Core/Notifications/NotificationStore.cs`
- Test: `tests/DeskNotifier.Core.Tests/NotificationStoreTests.cs`

**Interfaces:**
- Consumes: `ISecretStore`、`SecretNames.StoreKey`、`NotificationItem`
- Produces:

```csharp
public sealed record UnseenItem(string PluginId, NotificationItem Item, DateTimeOffset VisibleAt);

public sealed class NotificationStore(string folder, ISecretStore secrets, TimeProvider time)
{
    public bool WasBroken { get; }
    public IReadOnlyList<UnseenItem> Items { get; }             // 新的在前
    public bool Add(string pluginId, NotificationItem item);    // 以前收過同一個 Id 就回傳 false
    public bool Remove(string pluginId, string itemId);
    public void RemoveAll();
    public void ForgetPlugin(string pluginId);                  // 換帳號或換主機時用
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Items_AreKept_AfterRestart();
[Fact] public void SameItem_IsAddedOnce();                       // 第二次 Add 回傳 false，清單只有一則
[Fact] public void SeenItem_IsNotAddedAgain_AfterRestart();      // Add、Remove、重開、Add 同一個 Id，回傳 false
[Fact] public void SameIdFromAnotherPlugin_IsDifferent();
[Fact] public void Items_OlderThan30Days_AreDropped();           // 用 FakeTimeProvider，第 30 天還在，第 31 天不在
[Fact] public void VisibleAt_IncludesHoldFor();                  // HoldFor 3 秒，VisibleAt 是收到的時間加 3 秒

[Fact]
public void File_IsEncrypted()
{
    Store().Add("mail", Item(title: "年底特休結算"));
    var bytes = File.ReadAllBytes(Path.Combine(_folder, "notifications.dat"));
    Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("特休")));
}

[Fact] // 換一個空的 MemorySecretStore，等於金鑰不見了
public void LostKey_StartsOver_AndKeepsTheOldFile();             // WasBroken 是 true，舊檔改名成 notifications.broken.dat
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `NotificationStore`。

- [ ] **Step 3: 實作**

- 用 `AesGcm`，金鑰 32 bytes 亂數，第一次使用時產生並存進 `ISecretStore`。每次存檔換新的 nonce。
- 寫檔方式和 Task 2 一樣，先寫暫存檔再換掉。`Add` 回傳前就要寫進磁碟。
- 每個插件記住最近 2000 個收過的 Id，存在同一個檔案。
- 所有公開方法可以從不同執行緒呼叫。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 加密保存還沒看的通知`

---

### Task 5: 什麼時候跳通知、怎麼合併

**Files:**
- Create: `src/DeskNotifier.Core/Notifications/IToastService.cs`、`NotificationCenter.cs`、`RelativeTime.cs`
- Test: `tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs`、`RelativeTimeTests.cs`、`FakeToastService.cs`

**Interfaces:**
- Consumes: `NotificationStore`、`PluginInfo`、`NotificationItem`
- Produces:

```csharp
public sealed record Toast(string Id, string Title, string Body);

public interface IToastService
{
    event Action<string>? Clicked;     // 參數是 Toast.Id
    void Show(Toast toast);            // 同一個 Id 再呼叫一次就是更新
    void Withdraw(string id);
}

public sealed class NotificationCenter(NotificationStore store, IToastService toasts, TimeProvider time) : IDisposable
{
    public event Action? Changed;
    public event Action<Uri>? OpenRequested;
    public event Action? ListRequested;
    public IReadOnlyList<UnseenItem> Unseen { get; }          // 不含還在等待（HoldFor）的
    public void SetEnabledPlugins(IReadOnlyCollection<string> pluginIds);
    public void Publish(PluginInfo plugin, NotificationItem item);
    public void MarkRead(string pluginId, string itemId);     // 在別的地方讀過
    public void MarkSeen(string pluginId, string itemId);     // 在這裡按「看過了」
    public void MarkAllSeen();
    public void Open(string pluginId, string itemId);         // 發出 OpenRequested，並標成看過
    public void CatchUpFinished(string pluginId);
    public void ShowStatus(string id, string title, string body);   // 斷線、需要登入這類通知，點了打開清單
}

public static class RelativeTime
{
    // 剛剛、5 分鐘前、3 小時前、昨天 17:20、12/1 09:05
    public static string Describe(DateTimeOffset time, DateTimeOffset now);
    public static string Day(DateTimeOffset time, DateTimeOffset now);   // 今天、昨天、12/1
}
```

`Toast.Id` 的格式：單則 `item|{pluginId}|{itemId}`，短時間太多 `burst|{pluginId}`，補漏 `catch-up`，狀態 `status|{id}`。

- [ ] **Step 1: 寫會失敗的測試**

`FakeToastService` 記錄目前畫面上有哪些通知（`Visible`）和曾經跳過幾次（`ShownCount`）。`Mail(n)` 和 `Chat(n)` 建立通知，種類分別是 `new("封", "新信")` 和 `new("則", "私訊")`。時間用 `FakeTimeProvider`。

```csharp
[Fact] public void LiveItem_ShowsAtOnce();                        // Visible 只有 item|mail|1，標題和內文與 item 相同
[Fact] public void SameItemTwice_ShowsOnce();                     // ShownCount 是 1

[Fact]
public void HeldItem_ShowsAfterTheHold()
{
    center.Publish(ChatPlugin, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
    Assert.Empty(toasts.Visible); Assert.Empty(center.Unseen);
    time.Advance(TimeSpan.FromSeconds(3));
    Assert.Single(toasts.Visible); Assert.Single(center.Unseen);
}

[Fact] public void HeldItem_ReadMeanwhile_NeverShows();           // 2 秒後 MarkRead，再過 5 秒，ShownCount 是 0，Unseen 是空的

[Fact]
public void FourthItemWithin10Seconds_ReplacesTheFirstThree()
{
    for (var i = 1; i <= 5; i++) center.Publish(MailPlugin, Mail(i));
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
    center.SetEnabledPlugins(["mail", "chat"]);
    Publish(MailPlugin, count: 5, isCatchUp: true); center.CatchUpFinished("mail");
    Assert.Empty(toasts.Visible);
    Publish(ChatPlugin, count: 2, isCatchUp: true); center.CatchUpFinished("chat");
    Assert.Equal("你不在時有 5 封新信、2 則私訊", Assert.Single(toasts.Visible).Body);
}

[Fact] public void CatchUp_WaitsAtMost30Seconds_ForTheOthers();   // 只有 mail 完成，29 秒沒有，30 秒出現
[Fact] public void CatchUp_OfASingleItem_ShowsThatItem();         // Visible 是 item|mail|1，不是 catch-up
[Fact] public void CatchUp_WithNothingMissed_ShowsNothing();
[Fact] public void CatchUp_LateByMoreThan30Seconds_ShowsItsOwnToast();

[Fact] public void ClickingAnItem_OpensIt_AndRemovesIt();         // OpenRequested 收到網址，Unseen 變空，通知收回
[Fact] public void ClickingAMergedToast_OpensTheList();           // burst 和 catch-up 都是
[Theory, InlineData("item|mail|gone"), InlineData("nonsense"), InlineData("")]
public void ClickingAnOldToast_OpensTheList(string id);           // ListRequested 一次，不丟例外
[Fact] public void MarkSeen_WithdrawsItsToast();
[Fact] public void MarkAllSeen_WithdrawsEverything();

[Theory]
[InlineData("2026-12-03T10:00:30", "剛剛")]
[InlineData("2026-12-03T09:55:00", "5 分鐘前")]
[InlineData("2026-12-03T07:00:00", "3 小時前")]
[InlineData("2026-12-02T17:20:00", "昨天 17:20")]
[InlineData("2026-12-01T09:05:00", "12/1 09:05")]
public void Describe_IsEasyToRead(string time, string expected);  // now 是 2026-12-03T10:01:00
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `NotificationCenter`。

- [ ] **Step 3: 實作**

- 補漏：收到第一個 `CatchUpFinished` 而且有漏掉的內容時開始計時。所有啟用中的插件都完成，或滿 30 秒，就跳一次並清空紀錄。合併文字依插件第一次出現的順序排，同一種類加總。
- 狀態用一個 lock 保護。事件和 `IToastService` 的呼叫都在 lock 外面，避免畫面執行緒互等。
- 程式重開時，清單裡還沒到 `VisibleAt` 的項目要重新計時。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 決定何時跳通知與如何合併`

---

### Task 6: 執行插件、重試、停止

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/PluginContext.cs`、`PluginRunner.cs`、`StatusAlerts.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginRunnerTests.cs`、`StatusAlertsTests.cs`、`FakePlugin.cs`

**Interfaces:**
- Consumes: `INotifierPlugin`、`NotificationCenter`、`FileLog`、`SettingsStore`、`ISecretStore`
- Produces:

```csharp
public enum PluginCondition { Disabled, Connecting, Ok, Unreachable, SignInNeeded, Stopped }
public sealed record PluginState(PluginCondition Condition, string? Reason = null)
{
    public bool NeedsAttention { get; }   // Unreachable、SignInNeeded、Stopped
}

public sealed class PluginRunner(INotifierPlugin plugin, IPluginContext context, FileLog log, TimeProvider time) : IAsyncDisposable
{
    public PluginState State { get; }
    public event Action<PluginRunner>? StateChanged;
    public void Start();
    public void RetryNow();               // 只在 Unreachable 時有作用
    public Task StopAsync();
}

// checkpoint 存成 {folder}/checkpoints/{pluginId}.txt
public sealed class PluginContext : IPluginContext
{
    public event Action? Connected;       // PluginRunner 用來得知已經連上
    public void ForgetCheckpoint();
}

public sealed class StatusAlerts(NotificationCenter center, SettingsStore settings, TimeProvider time)
{
    public void Update(PluginInfo plugin, PluginState state);
}
```

- [ ] **Step 1: 寫會失敗的測試**

`FakePlugin` 的 `RunAsync` 依序執行指定的動作：連上、丟例外、等到取消、或不理會取消。`Runs` 記錄執行次數。

```csharp
[Fact] public async Task ConnectedPlugin_IsOk();
[Fact] public async Task Unreachable_RetriesWithLongerWaits();
// 連續 8 次 PluginUnreachableException，重試間隔依序是 5、15、30、60、120、300、300 秒

[Fact] public async Task AfterReconnecting_WaitsStartOverAt5Seconds();
[Fact] public async Task RetryNow_DoesNotWait();
[Fact] public async Task SignInFailure_IsNeverRetried();          // 過 24 小時，Runs 還是 1，State 是 SignInNeeded，Reason 是例外的訊息
[Fact] public async Task RetryNow_DoesNotRetrySignInFailure();

[Fact] public async Task FiveCrashesInARow_StopThePlugin();       // 丟 InvalidOperationException，Runs 是 5，State 是 Stopped
[Fact] public async Task CrashesFarApart_DoNotAddUp();            // 每次正常執行超過 10 分鐘才當掉，第 6 次之後還是會重新啟動
[Fact] public async Task RunAsyncThatReturnsEarly_CountsAsACrash();
[Fact] public async Task CrashReason_DoesNotShowTheExceptionMessage();  // Reason 是「插件發生錯誤，已經重新啟動 5 次」

[Fact] public async Task Stop_EndsWithin10Seconds_EvenIfThePluginIgnoresIt();   // 假時間前進 10 秒後 StopAsync 完成
[Fact] public async Task StoppedPlugin_CannotPublishAnymore();    // StopAsync 之後插件呼叫 Publish，清單沒有變

[Fact] public void DisconnectedFor10Minutes_AlertsOnce();         // 9 分 59 秒沒有，10 分鐘跳一次，再過 1 小時還是一次
[Fact] public void ReconnectedBefore10Minutes_DoesNotAlert();
[Fact] public void NextDisconnection_AlertsAgain();
[Fact] public void DisconnectAlert_CanBeTurnedOff();              // 設定 AlertWhenDisconnected 是 false
[Fact] public void SignInNeededAndStopped_AlertAtOnce_EvenWhenTurnedOff();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginRunner`。

- [ ] **Step 3: 實作**

- 插件在背景執行緒跑（`Task.Run`），插件在第一個 `await` 之前卡住也不會拖住畫面。
- 當掉後的重新啟動間隔和連不到一樣，從 5 秒開始。
- 正常執行滿 10 分鐘，當掉次數歸零。
- 通知的文字：斷線「{名稱} 已經 10 分鐘連不上」，內文是 `Reason`。需要登入「{名稱} 需要重新登入」。停止「{名稱} 出錯，已經停止」。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 執行插件並處理斷線與錯誤`

---

### Task 7: 載入插件，加上示範插件

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/PluginLoader.cs`、`PluginManager.cs`
- Create: `samples/DemoPlugin/DemoPlugin.csproj`、`DemoPlugin.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginLoaderTests.cs`、`PluginManagerTests.cs`

**Interfaces:**
- Consumes: Task 1 到 6
- Produces:

```csharp
public sealed record LoadedPlugin(INotifierPlugin? Plugin, string FolderName, string? Problem);

public sealed class PluginLoader(Version hostVersion, FileLog log)
{
    // 每個子資料夾一個插件，主檔是 {資料夾名稱}.dll
    public IReadOnlyList<LoadedPlugin> LoadAll(string pluginsFolder);
}

public sealed class PluginEntry
{
    public INotifierPlugin Plugin { get; }
    public PluginState State { get; }
    public IReadOnlyDictionary<string, string> Values { get; }   // 沒設定過的用欄位的 Default
    public bool HasSecret(string fieldKey);
}

public sealed record SettingsProblem(string FieldKey, string Message);

public sealed class PluginManager : IAsyncDisposable
{
    public IReadOnlyList<PluginEntry> Plugins { get; }
    public IReadOnlyList<LoadedPlugin> Broken { get; }
    public event Action? Changed;
    public void StartEnabled();
    public Task SetEnabledAsync(string pluginId, bool isEnabled);

    // secrets 只放使用者這次有輸入的。回傳空清單代表存好了
    public Task<IReadOnlyList<SettingsProblem>> SaveAsync(
        string pluginId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets);

    // 成功回傳 null，失敗回傳給使用者看的原因。用畫面上還沒存的值測
    public Task<string?> TestAsync(
        string pluginId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);

    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(
        string pluginId, string fieldKey, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);

    public void RetryAll();
    public Task ReloadAsync();            // 設定被匯入改掉之後，照新設定重新啟動
}
```

- [ ] **Step 1: 寫示範插件**

`DemoPlugin` 的 Id 是 `demo`，名稱是「示範插件」，不連任何主機。欄位涵蓋全部六種型別和一個有條件顯示的欄位：

| Key | 標題 | 型別 | 說明 |
|---|---|---|---|
| `server` | Server 網址 | Url | 必填，預設 `https://demo.example.com` |
| `login` | 登入方式 | Choice | `password` 帳號密碼、`token` 個人 token |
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

- [ ] **Step 2: 寫會失敗的測試**（測試專案編譯時，把 `DemoPlugin` 的輸出複製到測試資料夾的 `plugins/DemoPlugin`）

```csharp
[Fact] public void LoadsTheDemoPlugin_FromItsFolder();            // Info.Id 是 demo，Problem 是 null
[Fact] public void BrokenPlugin_DoesNotStopTheOthers();           // 加一個內容是亂碼的 bad/bad.dll，demo 還是載入，bad 有 Problem
[Fact] public void PluginForANewerHost_IsExplained();             // hostVersion 用 0.0.1，Problem 是「需要更新主程式」
[Fact] public void MissingFolder_MeansNoPlugins();

[Fact] public async Task Save_StoresSecretsOutsideTheSettingsFile();   // settings.json 裡找不到密碼，ISecretStore 裡有
[Fact] public async Task Save_WithMissingRequiredField_IsRefused();    // 回傳 account 的 SettingsProblem，設定沒變
[Fact] public async Task Save_IgnoresRequiredFieldsThatAreHidden();    // login 是 token 時，不要求 account 和 password
[Fact] public async Task Save_KeepsTheOldPassword_WhenNothingWasTyped();
[Fact] public async Task Save_RejectsHttpAddress();                    // 訊息是「只接受 https 開頭的網址」
[Fact] public async Task ChangingServerOrAccount_ForgetsTheCheckpoint();
[Fact] public async Task ChangingOtherFields_KeepsTheCheckpoint();
[Fact] public async Task Save_RestartsARunningPlugin();
[Fact] public async Task EnabledPluginWithoutItsPassword_AsksToSignIn_WithoutRunning();  // SignInNeeded，Reason 是「還沒輸入密碼」，RunAsync 沒有被呼叫
[Fact] public async Task DisabledPlugin_IsNotStarted_AfterRestart();
[Fact] public async Task Test_UsesUnsavedValues_AndSavesNothing();     // scenario 是 sign-in 時回傳「帳號或密碼錯誤」
[Fact] public async Task Test_ThatCrashes_ShowsAGeneralMessage();      // 「插件發生錯誤，詳細內容在 log」
```

- [ ] **Step 3: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginLoader`。

- [ ] **Step 4: 實作**

- 每個插件用自己的 `AssemblyLoadContext`，用 `AssemblyDependencyResolver` 找它附帶的套件。`DeskNotifier.PluginSdk` 一定要用主程式已經載入的那一份，不然型別會對不起來。
- 網址欄位或身分欄位改變時，清掉 checkpoint，並呼叫 `NotificationStore.ForgetPlugin`，從改完的那一刻重新開始算。
- 同一個 Id 出現兩次時，第二個記成 `Problem`「和另一個插件重複」。
- `TestAsync` 最多 30 秒，逾時回傳「等太久沒有回應」。

- [ ] **Step 5: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 載入插件並加上示範插件`

---

### Task 8: 匯出和匯入設定

**Files:**
- Create: `src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`、`ImportPreview.cs`
- Test: `tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`

**Interfaces:**
- Consumes: `SettingsStore`、`PluginManager`、`ISecretStore`
- Produces:

```csharp
public sealed record ImportedPlugin(
    string PluginId, string Name, bool IsInstalled, bool ReplacesSettings, bool NeedsSignIn, IReadOnlyList<string> Addresses);
public sealed record ImportPreview(IReadOnlyList<ImportedPlugin> Plugins);
public sealed class ImportException(string message) : Exception(message);

public sealed class SettingsTransfer(SettingsStore settings, PluginManager plugins, ISecretStore secrets)
{
    public string Export(bool includeIdentity);
    public ImportPreview Preview(string json);        // 檔案有問題丟 ImportException，不會改任何東西
    public Task ApplyAsync(string json);
}
```

檔案格式（`Name` 只用來在預覽顯示沒安裝的插件）：

```json
{ "format": 1, "appearance": {}, "startWithSystem": true, "alertWhenDisconnected": true,
  "plugins": [ { "id": "demo", "name": "示範插件", "isEnabled": true, "values": { "server": "https://demo.example.com" } } ] }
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
[Fact] public async Task PluginsNotInTheFile_AreLeftAlone();
[Fact] public async Task PluginNotInstalledHere_IsSkipped_AndShownInThePreview();
[Fact] public async Task UnknownFields_AreIgnored();                   // 檔案裡多了插件沒有的欄位，不會存進設定
[Fact] public async Task SecretFieldInTheFile_IsIgnored();             // 有人手動在檔案裡加 password，不會存進設定檔
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `SettingsTransfer`。

- [ ] **Step 3: 實作**

先把整份檔案檢查完，再一次呼叫 `SettingsStore.Update`，最後呼叫 `PluginManager.ReloadAsync()`。檢查沒過就不動任何東西。網址或帳號改變的插件，要先刪掉舊密碼再重新啟動。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 匯出與匯入設定`

---

### Task 9: 啟動、常駐圖示和 Windows 功能

**Files:**
- Create: `src/DeskNotifier.App/Program.cs`、`App.axaml`、`App.axaml.cs`、`AppServices.cs`、`AppFolders.cs`
- Create: `Platform/IPlatform.cs`、`Platform/Windows/WindowsPlatform.cs`、`WindowsStartup.cs`、`SingleInstance.cs`、`ToastService.cs`
- Create: `TrayIconImage.cs`、`TrayPresenter.cs`
- Test: `tests/DeskNotifier.App.Tests/WindowsStartupTests.cs`、`SingleInstanceTests.cs`、`TrayPresenterTests.cs`

**Interfaces:**
- Consumes: Task 1 到 8
- Produces:

```csharp
public interface IStartupRegistration { bool IsEnabled { get; } void Set(bool isEnabled); }

public interface IPlatform : IDisposable
{
    ISecretStore Secrets { get; }
    IToastService Toasts { get; }
    IStartupRegistration Startup { get; }
    event Action? CameBack;            // 電腦喚醒，或網路恢復
}

public sealed record AppFolders(string Data, string Plugins)
{
    // 參數 --data-folder 和 --plugin-folder 可以換位置。預設是 LocalApplicationData/DeskNotifier 和它底下的 plugins
    public static AppFolders FromArguments(string[] args);
}

public sealed record TrayAppearance(int UnseenCount, bool HasProblem, string ToolTip);
public static class TrayPresenter
{
    public static TrayAppearance Describe(int unseenCount, IReadOnlyList<(string Name, PluginState State)> plugins);
}

public sealed class AppServices : IAsyncDisposable   // 建立 Core 的所有物件並接好事件
{
    public SettingsStore Settings { get; }
    public NotificationCenter Notifications { get; }
    public PluginManager Plugins { get; }
    public SettingsTransfer Transfer { get; }
    public IPlatform Platform { get; }
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Tray_ShowsTheCount();       // 3 則、都正常：(3, false, "3 則還沒看")
[Fact] public void Tray_ShowsWhichPluginHasAProblem();
// 0 則、示範插件 Unreachable：(0, true, "示範插件：連不上")。SignInNeeded 是「需要重新登入」，Stopped 是「出錯已停止」
[Fact] public void Tray_IgnoresDisabledPlugins();
[Fact] public void Tray_ToolTip_IsNeverLongerThan127();   // Windows 的上限
[Fact] public void Startup_CanBeTurnedOnAndOff();         // 用測試專用的 Run 名稱，測完刪掉
[Fact] public async Task StartingAgain_TellsTheRunningOne();   // 照 probe 的 SingleInstanceTests
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `TrayPresenter`。

- [ ] **Step 3: 實作**

- 開機啟動寫在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值是加引號的執行檔路徑加 `--background`。有 `--background` 時不開視窗，只常駐。
- `AppNotificationOptions` 的 `AppUserModelId` 是 `DeskNotifier`，`ClearOnAppClose` 是 `true`，關閉後不留下點不動的通知。
- `CameBack`：喚醒用 `SystemEvents.PowerModeChanged` 的 `Resume`，網路用 `NetworkChange.NetworkAddressChanged`。5 秒內多次只算一次，再呼叫 `PluginManager.RetryAll()`。
- 常駐圖示：正常是綠底鈴鐺，有異常是橘底驚嘆號。有未看數量時，右下角加上數字，超過 9 顯示 `9+`。按左鍵打開視窗，選單有「打開」和「結束」。
- `OpenRequested` 用預設瀏覽器打開。只打開 `https` 網址，其他的記到 log。
- 畫面執行緒沒有處理的例外要記到 log，再顯示「發生沒有預期的錯誤」，不能安靜關閉。
- 按「結束」時先停止所有插件，最多等 10 秒。
- 不是 Windows 時顯示「macOS 版還沒開放」就結束。

- [ ] **Step 4: 執行測試，確認通過**，並確認兩個系統都編得出來

```bash
dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj
dotnet build src/DeskNotifier.App -c Release -r win-x64
dotnet build src/DeskNotifier.App -c Release -r osx-arm64
```

Expected: 測試全部通過，兩個 build 都沒有警告。

- [ ] **Step 5: Commit**，訊息：`feat: 主程式啟動與 Windows 系統功能`

---

### Task 10: 主視窗、外觀、「通知」畫面

**Files:**
- Create: `src/DeskNotifier.App/Look/Palette.cs`、`Look/LookManager.cs`、`Look/Styles.axaml`
- Create: `ViewModels/MainViewModel.cs`、`NotificationsViewModel.cs`、`Views/MainWindow.axaml`、`Views/NotificationsView.axaml`（含 `.axaml.cs`）
- Test: `tests/DeskNotifier.App.Tests/PaletteTests.cs`、`NotificationsViewTests.cs`、`HeadlessApp.cs`

**Interfaces:**
- Consumes: `AppServices`、`Appearance`、`RelativeTime`
- Produces:

```csharp
public static class Palette { public static PaletteColors Get(bool dark, AccentColor accent); public static double Contrast(Color a, Color b); }
public sealed class LookManager { public void Attach(Window window, SettingsStore settings); }   // 設定一改就換，不用重開
public enum Page { Notifications, Plugins, Settings }
public partial class MainViewModel : ObservableObject { public Page CurrentPage { get; set; } }
```

- [ ] **Step 1: 寫會失敗的測試**

沿用 `probe/ShellTrial.Tests` 的做法：整個測試類別共用一個 `HeadlessUnitTestSession`，`UseHeadlessDrawing` 設成 `false`。

```csharp
// PaletteTests 照 probe 的版本搬過來
[Fact] public Task Window_HasThreePages_AndPluginStatus();        // 左側有通知、插件、設定，下方有「示範插件 正常」
[Fact] public Task List_IsGroupedByDay_OrBySource();
[Fact] public Task NewNotification_AppearsWithoutReopening();
[Fact] public Task PressingAnItem_OpensIt();                      // OpenRequested 收到網址，那一則從清單消失
[Fact] public Task SeenButton_OnAnItem_RemovesItWithoutOpening();
[Fact] public Task MarkAllSeen_ShowsTheEmptyMessage();            // 「都看完了」
[Fact] public Task Appearance_ChangesAtOnce_AndAfterRestart();    // 改成 Compact、Dark、Coral，視窗的樣式類別和顏色跟著變
[Fact] public Task Keyboard_CanMarkAnItemAsSeen();                // 只用 Tab 和 Enter
[Fact] public Task FirstStart_ExplainsWhereTheIconIs();           // HasSeenWelcome 是 false 時出現說明，按「知道了」後不再出現
[Fact] public Task BrokenFiles_AreExplained();                    // SettingsStore.WasBroken 時，上方顯示「上次的設定讀不出來，已經用預設值重新開始」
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
- 視窗關掉只是收起來，位置和大小下次打開時保留（同一次執行內）。

- [ ] **Step 4: 執行測試，確認通過**，打開 6 張圖，確認文字沒有被切掉或疊在一起。再 **Commit**，訊息：`feat: 主視窗與通知畫面`

---

### Task 11: 「插件」畫面

**Files:**
- Create: `ViewModels/PluginsViewModel.cs`、`PluginDetailViewModel.cs`、`FieldViewModel.cs`、`Views/PluginsView.axaml`（含 `.axaml.cs`）
- Test: `tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes: `PluginManager`、`SettingField`
- Produces: 無。這個畫面只被 `MainWindow` 使用。

- [ ] **Step 1: 寫會失敗的測試**（用 `DemoPlugin`）

```csharp
[Fact] public Task Form_IsBuiltFromThePluginsFields();            // Server 網址、登入方式、帳號、密碼、私訊、指定頻道、模擬狀況
[Fact] public Task ChoosingToken_SwapsTheSignInFields();          // 帳號和密碼消失，出現 Token
[Fact] public Task SavedPassword_IsNeverShown();                  // 輸入框是空的，提示文字是「已儲存，要換才需要輸入」
[Fact] public Task Save_ShowsProblemsNextToTheField();            // 帳號空白時，帳號下方出現「必填」，沒有存檔
[Fact] public Task Save_ThenEnable_StartsThePlugin();             // 狀態變成「正常」
[Fact] public Task Test_ShowsTheReasonInPlainWords();             // scenario 是 sign-in，顯示「帳號或密碼錯誤」
[Fact] public Task Test_CanBeCancelledByLeavingThePage();
[Fact] public Task Channels_AreLoadedOnRequest();                 // 按「載入清單」後出現三個頻道可以勾選
[Fact] public Task UnsavedChanges_AskBeforeLeaving();             // 改了還沒存就切到別的插件，問「要放棄修改嗎？」
[Fact] public Task Status_IsShownInWords();                       // 使用中、已停用、連不上、需要重新登入、出錯已停止
[Fact] public Task StoppedPlugin_CanBeRestarted();                // 「出錯已停止」時出現「重新啟動」按鈕
[Fact] public Task BrokenPlugin_IsListedWithTheReason();
[Fact] public Task Keyboard_CanFillInAndSave();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginsView`。

- [ ] **Step 3: 實作**

- 左欄是插件清單，右欄是選到的插件，配置照設計文件第 6 節的圖。「可以安裝」和「移除」第四階段才做，這一階段不放按鈕。
- 一個插件都沒有時顯示「還沒有插件」。
- 密碼輸入框用 `PasswordChar`，而且不放進任何會寫 log 的物件。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 插件設定畫面`

---

### Task 12: 「設定」畫面和匯出匯入

**Files:**
- Create: `ViewModels/SettingsViewModel.cs`、`ImportViewModel.cs`、`Views/SettingsView.axaml`、`Views/ImportDialog.axaml`（含 `.axaml.cs`）
- Create: `Platform/IFilePicker.cs`、`Platform/FilePicker.cs`
- Test: `tests/DeskNotifier.App.Tests/SettingsViewTests.cs`

**Interfaces:**
- Consumes: `SettingsStore`、`SettingsTransfer`、`IStartupRegistration`
- Produces:

```csharp
public interface IFilePicker
{
    Task<string?> ReadTextAsync();                                  // 使用者取消時是 null
    Task<bool> WriteTextAsync(string suggestedName, string text);
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public Task Appearance_HasAllChoices();                    // 三種風格、三種明暗、三種主題色、兩種排列
[Fact] public Task StartWithSystem_RegistersAndUnregisters();
[Fact] public Task StartWithSystem_ShowsTheRealState();           // 使用者在工作管理員關掉後，打開設定要顯示關閉
[Fact] public Task DisconnectAlert_IsSaved();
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

### Task 13: 打包並請使用者驗收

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

- [ ] **Step 2: 掃描打包結果**，確認沒有 Windows 帳號、開發電腦的路徑、公司資訊（UTF-8 和 UTF-16 都要找）。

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

- [ ] **Step 5: Commit**，訊息：`docs: 第二階段驗收項目`
