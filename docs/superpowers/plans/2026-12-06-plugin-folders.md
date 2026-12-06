# 插件資料夾改用 uuid、顯示名稱、插件畫面調整 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:**
- 每次從檔案安裝插件，都放進一個新的 uuid 資料夾。
- 名稱一樣的插件可以同時安裝。使用者可以在「插件」畫面改顯示名稱。
- 新版載入失敗時，自動改用舊版，畫面上說明原因，不再重試。
- 「插件」畫面一起調整：
  - 確認視窗按 Enter 不會直接安裝。
  - 錯誤用中文講原因。
  - 狀態改成圖示。
  - 扁平按鈕的對齊改成全系統共用一套樣式。

**Architecture:**
- 安裝不再需要「排隊資料夾，啟動時搬進 plugins」。`Stage` 直接把插件解到 `plugins/{uuid}`。
  - 執行中的舊版在另一個資料夾，新資料夾沒有被鎖住，所以寫得進去。
- `{Data}/plugins.json` 記住兩件事：每個識別碼現在用哪個資料夾，以及排隊的新版是哪個資料夾。
- 啟動時，主程式先載入排隊的新版：
  - 成功：刪掉舊版資料夾。舊版資料夾還沒載入，所以刪得掉。
  - 失敗：改載入舊版，刪掉新版資料夾。
- 原本 `plugin-installs` 那一套要拿掉：搬資料夾、`.old-`/`.replaced-`/`.new-` 暫存、跨硬碟複製。
- DeskKit 的 `PluginLoader` 要能指定主檔名稱，現在是固定「資料夾名稱.dll」。

**Tech Stack:** C#、.NET 10、DeskKit（`../deskkit`）、Avalonia 12.2.1、CommunityToolkit.Mvvm 8.4.2、xunit.v3、Avalonia.Headless

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 6 節「插件」畫面、第 15 節第 19 項）。Task 2 第 1 步先照下面「設計文件要改的地方」改好。

**前提：** `feature/plugin-install` 在 650cd66，`feature/read-file-bytes` 在 38210cf（「從檔案安裝插件」已經做完、通過最後檢查）。

## 使用者決定的事（2026-12-05）

- 不做熱插拔，裝插件和更新插件仍然要重新啟動。
- 插件資料夾改用隨機 uuid，名稱一樣的插件可以並存，使用者可以在畫面上改顯示名稱。
- 新版和舊版各放一個 uuid 資料夾。新版載入失敗就改用舊版，畫面顯示訊息，下次啟動不重試。
- 錯誤認得出原因的，用中文講原因。認不出的用原本的文字，「…的檔案壞了，裝不上去，詳細內容在 log」這句留著。
- 兩顆「重新啟動」不改。
- 確認視窗的「安裝」不當預設按鈕，跟「匯入設定」的確認視窗一樣。
- 不知道目前版本時，不寫「目前是…」。
- 以好看為主。需要自訂樣式時，規劃全系統統一的寫法，不要每個畫面各寫一套。
- 設計文件第 15 節第 19 項補「不能按的按鈕除外」。
- 插件狀態改成圖示，滑鼠移上去顯示具體狀況。

## 計畫自己決定的事（請使用者看過）

1. **識別碼相同，就是同一個插件的新版。** 識別碼不同但名稱相同，就是兩個插件並存。
   - 原本的「已經裝了識別碼相同的插件，沒有安裝」不用了，改成換版本。
2. **手動放的舊資料夾照樣載入。** 例如 `plugins/DemoPlugin`，裡面有 `DemoPlugin.dll`。
   - 第一次啟動時，舊資料夾會記進 `plugins.json`，當成「現在用的那一份」。
   - 之後從檔案裝同一個識別碼的新版，舊資料夾和其他舊版一樣，裝好後刪掉。
3. **只刪安裝流程自己建的資料夾。** 啟動時只刪兩種：
   - `.stage-` 開頭的資料夾。
   - 名稱是 32 個十六進位字、`plugins.json` 裡卻沒有的資料夾。

   使用者自己放的其他資料夾都不動。
4. **舊版留下的 `{Data}/plugin-installs` 不處理。** 新程式不讀這個資料夾，也不刪。只有開發和測試的電腦上才會有。
5. **狀態圖示用現有的主題色，不加綠色。**
   - 正常：實心圓，主題色。
   - 連線中、已停用：空心圓，次要文字色。
   - 連不上、需要重新登入、出錯已停止：驚嘆號，錯誤色。
   - 沒有載入：叉叉，錯誤色。

   形狀本身就不一樣，所以分不出顏色的人也看得出差別。加綠色要替每一種外觀組合調一個顏色，所以這次不加。
6. **顯示名稱放在右欄，在插件設定的上面。**
   - 用同一個 `FormView` 畫一個「顯示名稱」欄位，跟著同一顆「儲存」和「放棄修改」。
   - 清空就恢復成插件自己的名稱。

## 設計文件要改的地方

Task 2 第 1 步照這裡改，commit 訊息：`docs: 設計文件改成插件資料夾用 uuid、顯示名稱、狀態圖示`。

- 第 6 節「插件」畫面第一條改成：「左欄分成『已安裝』和『可以安裝』，每個插件顯示名稱和狀態圖示，滑鼠移上去顯示狀態：正常、連線中、已停用、連不上、需要重新登入、出錯已停止。」
- 第 6 節「插件」畫面加一條：「使用者可以改插件的顯示名稱，預設是插件自己的名稱。名稱一樣的插件可以同時安裝。【已決定】」
- 第 6 節「從檔案安裝…」那一條最後加：「新版載入失敗時繼續用舊版，畫面上說明原因，要更新請再從檔案安裝一次。」
- 第 15 節第 19 項改成：「每一種外觀組合的文字對比都在 4.5 以上，不能按的按鈕除外。只用鍵盤可以完成安裝插件、填設定、標成看過。」

## 這一次不做

- 熱插拔：不重新啟動就載入或換掉插件。
- 移除插件、簽章、插件清單（第四階段）。
- 一個插件連多台伺服器（設計文件第 10 節「要撐得住很多系統」的【提案】）。
- 清 HKCU 的舊通知登記、改寫 git 歷史：另外做，做之前先問使用者。

## Global Constraints

- repo 會公開。程式、測試、文件、commit 訊息都不能出現公司名稱、公司網址、主機位址、真實帳號。範例用 `example.com`。
- 密碼和 token 只存在 `ISecretStore`。不寫進設定檔、log、例外訊息、`ToString()`。
- 不吞例外。認得的轉成白話，不認得的記到 log，並讓使用者看得到異常。
- 插件的 `Id` 只能是 `^[a-z0-9][a-z0-9-]{0,63}$`，用 `IdFormat`，不要另寫一份。
- 插件檔、說明檔、`plugins.json` 和使用者輸入的文字（名稱、主檔名稱、顯示名稱），顯示和寫進 log 之前先經過 `DisplayText.Clean`。
- 在使用者按「安裝」之前，不執行插件檔裡的任何程式碼，也不寫任何檔案。
- 解壓前檢查完整份插件檔，一個項目不對就整個不裝，不留下解到一半的資料夾。
- 會存進檔案的 record 以後要加欄位時，一定要有預設值。
- 通用的功能放 `DeskKit`，只有 Desk Notifier 才有的放 `src/`。兩邊的 `Architecture.Tests` 要一直通過。
- 不自創畫面樣式。要新的樣式就加進 DeskKit 的 `Look/Styles.axaml`，所有畫面共用，不在單一畫面的 `Styles` 裡重寫。
- 畫面上的文字要短，寫給一般使用者看，不加多餘的說明和提示圖示。同一個東西在每個畫面用同一個名稱：按鈕叫「從檔案安裝…」，檔案叫「插件檔」，欄位叫「顯示名稱」。
- 介面文字和註解用繁體中文。註解只寫「為什麼」。
- desk-notifier 的 commit 只能在 `feature/plugin-install`。deskkit 的 commit 只能在 `feature/read-file-bytes`。一律列出檔名，不用 `git add -A`。不 push。
- commit 前確認 `git var GIT_AUTHOR_IDENT` 是 `Mukula1221`。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。
- 這台電腦跑 git 會報 dubious ownership，用 `git -c safe.directory=<repo 路徑>`，不要改 global 設定。

## 固定的值

| 項目 | 值 |
|---|---|
| 插件資料夾 | `{plugins}/{uuid}`，uuid 是 `Guid.NewGuid().ToString("N")`（32 個小寫十六進位字） |
| 解壓用的暫時資料夾 | `{plugins}/.stage-{uuid}` |
| 安裝紀錄 | `{Data}/plugins.json`，用 DeskKit 的 `JsonStore` |
| 說明檔的 `folder` | 意思改成「主檔名稱」，主檔是 `{folder}.dll`。JSON 的 key 和 `format: 1` 不變，舊的插件檔照樣能裝 |
| 主檔名稱格式 | 和原本的資料夾名稱一樣：`^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`，不能以 `.` 結尾 |
| 顯示名稱 | 最長 50 字，存之前經過 `DisplayText.Clean`。清空時存 null，畫面改用插件自己的名稱 |
| 左欄排序 | 依顯示名稱，`StringComparer.CurrentCulture`。名稱一樣時，依識別碼 Ordinal |

## 給使用者看的文字

新加或改掉的。原本計畫 `2026-12-05-plugin-install.md` 的其他文字不變。

| 情況 | 文字 |
|---|---|
| 右欄的欄位 | 顯示名稱 |
| 檔案被別的程式鎖住（`IOException`，HResult `0x80070020` 或 `0x80070021`） | 原因：檔案被其他程式使用中，可能是防毒軟體 |
| 沒有權限（`UnauthorizedAccessException`），或存取被拒（`IOException`，HResult `0x80070005`，防毒軟體抓著檔案時會這樣） | 原因：沒有權限寫入插件資料夾，或檔案被其他程式使用中 |
| 磁碟滿了（HResult `0x80070070` 或 `0x80070027`） | 原因：磁碟空間不夠 |
| 啟動時讀不到 `plugins.json`（別的程式正開著） | 讀不到插件清單，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。（接著空一行放檔案路徑，再空一行放原因） |
| 按「安裝」後寫不進硬碟，原因認得 | 插件存不進去：{原因} |
| 按「安裝」後寫不進硬碟，原因認不得 | 插件存不進去，詳細內容在 log（原本的文字） |
| 啟動時新版沒裝上去，有舊版，原因認得 | {名稱} {新版本} 沒有裝上去：{原因}。現在用的是 {舊版本}，要更新請再從檔案安裝一次 |
| 啟動時新版沒裝上去，有舊版，原因認不得 | {名稱} {新版本} 的檔案壞了，裝不上去，詳細內容在 log。現在用的是 {舊版本} |
| 啟動時新裝的插件沒裝上去（沒有舊版） | 同上兩列，去掉「現在用的是…」那一句，認得的改成「要安裝請再從檔案安裝一次」 |
| 狀態圖示的 tooltip 和報讀名稱 | 狀態名稱，有原因時接「：原因」，例如「需要重新登入：帳號或密碼錯誤」。沒有載入的是「沒有載入」 |

「原因認得」的範圍：
- 上面的硬碟錯誤（鎖住、存取被拒、磁碟滿了）。
- DeskKit `PluginLoader` 和 `PluginInspection` 本來就給使用者看的原因。

拿掉的文字：
- 「已經裝了識別碼相同的插件「{名稱}」，沒有安裝」：改成換版本。
- 「新版裝不上去，下次啟動會再試，詳細內容在 log」：不再重試。

## Review Focus

1. **新版的主檔在建構式丟例外，或說明檔的識別碼和 DLL 裡的不同。** 重新啟動後：
   - 舊版照常載入，設定和密碼都還在。
   - 右欄看得到「沒有裝上去」的原因。
   - `plugins` 裡只剩舊版的資料夾。
   - 再重新啟動一次，不會再試新版。

   （Task 2）
2. **解壓到一半，或解完、還沒寫進 `plugins.json`，程式就被結束。** 下次啟動時：
   - `.stage-` 資料夾刪掉。
   - 沒記錄的 uuid 資料夾也刪掉。
   - 插件只載入一份。
   - 使用者手動放的資料夾不動。

   （Task 2、Task 3）
3. **啟動時要刪的舊版資料夾被防毒鎖住。** 新版照常用。舊版資料夾因為不在 `plugins.json`，下次啟動不會被載入，而是被刪掉。（Task 2）
4. **兩個識別碼不同、名稱都叫「郵件」的插件。**
   - 左欄兩筆都在。
   - 改其中一個的顯示名稱後，左欄、右欄標題、常駐圖示的狀態和通知標題都用新名稱。
   - 匯出再匯入後，新名稱還在。

   （Task 4）
5. **鍵盤操作。** 確認視窗按 Enter 不會安裝，Tab 到「安裝」再按 Enter 才會裝。扁平按鈕往左對齊後，焦點外框不會被切掉。（Task 5、Task 6）

## 檔案結構

```
../deskkit/src/DeskKit.Core/Plugins/PluginLoader.cs   加上 Load(folder, mainName)（Task 1）
../deskkit/src/DeskKit.UI/Look/Styles.axaml           Button.flat.accent、Button.flat.flush（Task 6）
src/DeskNotifier.Core/Plugins/Packages/
  InstalledPlugins.cs        plugins.json 的內容（Task 2）
  InstallErrors.cs           硬碟錯誤轉成中文原因（Task 2）
  PluginInstaller.cs         改寫：Check、Stage、Prepare、Commit（Task 2、Task 3）
  FolderMove.cs              只留同一個資料夾裡改名的重試（Task 3）
  PluginManifest.cs          Folder 改名成 MainName（Task 2）
src/DeskNotifier.Core/Plugins/PluginManager.cs     依候選清單載入，失敗改用舊版（Task 2）
src/DeskNotifier.Core/AppSettings.cs               ConnectionSettings.DisplayName（Task 4）
src/DeskNotifier.App/Views/PluginsView.axaml       狀態圖示、顯示名稱、按鈕樣式（Task 4、5、6）
src/DeskNotifier.App/Views/InstallDialog.axaml     拿掉 IsDefault（Task 5）
```

---

### Task 1: DeskKit 的 `PluginLoader` 可以指定主檔名稱

在 `../deskkit` 做。

**Files:**
- Modify: `../deskkit/src/DeskKit.Core/Plugins/PluginLoader.cs`、`../deskkit/src/DeskKit.Core/README.md`（有提到 PluginLoader 的話）、`../deskkit/CHANGELOG.md`
- Test: `../deskkit/tests/DeskKit.Core.Tests/PluginLoaderTests.cs`

**Interfaces:**
- Produces:

```csharp
/// <summary>載入一個插件資料夾，主檔是「{mainName}.dll」，函式庫清單是「{mainName}.deps.json」。其他規則和 LoadAll 一樣。</summary>
/// <param name="folder">插件資料夾的完整路徑。</param>
/// <param name="mainName">主檔名稱，不含 .dll，不能有路徑。</param>
/// <returns>載入結果，FolderName 是資料夾名稱。失敗時原因在 Error。</returns>
/// <exception cref="ArgumentException">folder 或 mainName 是空字串，或 mainName 有路徑字元。</exception>
public LoadedPlugin<T> Load(string folder, string mainName)
```

`LoadAll` 的行為不變：每個子資料夾的主檔還是「資料夾名稱.dll」，裡面改成呼叫 `Load(folder, Path.GetFileName(folder))`。`PluginLoadContext` 裡 `FindOwnFile` 用資料夾名稱找 `.deps.json` 裡的路徑，這段不變，因為那是資料夾名稱，不是主檔名稱。

- [ ] **Step 1: 寫測試**
  - `Load_UsesTheGivenMainFile_WhenTheFolderHasAnotherName`：
    - 準備：把 Greeter 插件裝進名叫 `3f2a…`（32 個十六進位字）的資料夾。
    - 斷言：`Load(folder, "Greeter")` 建得出插件，`FolderName` 是那個 32 字的名稱。
  - `Load_FindsLibrariesFromTheMainFilesDepsJson`：
    - 準備：插件帶自己的 Helper.dll，資料夾不叫 Greeter。
    - 斷言：用的是插件帶的那一份 Helper.dll。可以照既有的同類測試寫。
  - `Load_RefusesAMainNameWithAPath`：
    - 準備：`mainName` 分別給 `..\\Greeter`、`a/b`、`""`。
    - 斷言：三種都丟 `ArgumentException`。
  - `Load_RejectsLinks_LikeLoadAll`：
    - 準備：資料夾裡有連結。
    - 斷言：`Error` 和 `LoadAll` 的一樣。
- [ ] **Step 2: 跑測試，確認失敗的原因是 `Load` 不存在**
- [ ] **Step 3: 實作 `Load`，`LoadAll` 改成呼叫它**
- [ ] **Step 4: 跑 `dotnet test --solution DeskKit.slnx`，全過、沒有警告**
- [ ] **Step 5: commit** `feat: PluginLoader 可以指定主檔名稱`

### Task 2: 啟動時依 `plugins.json` 載入，新版載入失敗就改用舊版

這個 task 做完時，安裝的那一半還是舊的：`Stage` 解到 `plugin-installs`，`ApplyPending` 搬進 `plugins/{主檔名稱}`。`Prepare` 會把搬好的資料夾當成手動放的資料夾記進 `plugins.json`，所以每個 commit 都能編譯、測試全過。安裝的那一半在 Task 3 換掉。

**Files:**
- Modify: 設計文件（第 1 步）
- Create: `src/DeskNotifier.Core/Plugins/Packages/InstalledPlugins.cs`、`InstallErrors.cs`
- Modify:
  - `PluginInstaller.cs`：加 `Prepare`、`Commit`。
  - `PluginManifest.cs`：`Folder` 改名成 `MainName`，JSON key 不變。`PluginPackage.cs` 和 `src/DeskNotifier.PluginPack` 跟著改名。
  - `PluginManager.cs`：`LoadAll` 改收候選清單。
  - `PluginInspection.cs`：需要的話跟著改。
  - `PluginEntry.cs`：加 `InstallProblem`。
  - `BrokenPlugin`：`FolderName` 改成 `Name`。
  - `src/DeskNotifier.App/AppServices.cs`：`Start` 的順序。
  - `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`：`BrokenPlugin.Name` 改名要跟著改。`InstallProblem` 先不顯示，Task 5 才加進畫面。
- Test: `tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs`、`PluginManagerTests.cs`、`InstallErrorsTests.cs`、`PluginManifestTests.cs`、`tests/DeskNotifier.App.Tests/AppServicesTests.cs`

**Interfaces:**
- Consumes: `PluginLoader<T>.Load(folder, mainName)`（Task 1）。
- Produces:

```csharp
// plugins.json。一個識別碼一筆
public sealed record PluginCopy(string Folder, string MainName, string Name, Version Version);
public sealed record InstalledPlugin(string? Id)
{
    public PluginCopy? Current { get; init; }   // 現在用的。新裝、還沒重新啟動時是 null
    public PluginCopy? Pending { get; init; }   // 排隊的新版
}
public sealed record InstalledPlugins(IReadOnlyList<InstalledPlugin> Plugins) { public static InstalledPlugins Empty { get; } }

public static class InstallErrors { public static string? Reason(Exception error); }  // 認不得是 null

public sealed record PluginFolder(string Path, string MainName);
// 一個要載入的插件。First 失敗時改載入 Fallback
public sealed record PluginCandidate(PluginFolder First, PluginFolder? Fallback, string? Id, string Name, Version? FirstVersion, Version? FallbackVersion);
public sealed record CandidateResult(PluginCandidate Candidate, bool FirstLoaded, string? Problem);

// PluginInstaller
public IReadOnlyList<PluginCandidate> Prepare();          // 清掉剩下的資料夾、把手動放的資料夾記進 plugins.json，回傳要載入的清單
public void Commit(IReadOnlyList<CandidateResult> results); // 更新 plugins.json，刪掉不用的資料夾

// PluginManager
public IReadOnlyList<CandidateResult> LoadAll(IReadOnlyList<PluginCandidate> candidates);

// PluginEntry：啟動時新版沒裝上去的說明，照文字表。沒有是 null
public string? InstallProblem { get; }

public sealed record BrokenPlugin(string Name, string Problem);   // Name 是說明檔的名稱，手動放的資料夾才用資料夾名稱
```

`AppServices.Start` 改成四步：
1. 這個 task 先保留：`Installer.ApplyPending()`，Task 3 拿掉。
2. `var candidates = Installer.Prepare();`
3. `var results = Plugins.LoadAll(candidates);`
4. `Installer.Commit(results);`

`ApplyPending` 回傳的「換不上去」先併進 `Broken`。

`Prepare` 的規則：
- 刪掉 `.stage-` 開頭的資料夾。
- 刪掉 32 字、但 `plugins.json` 沒記錄的資料夾。
- `plugins.json` 指到不存在的資料夾時，拿掉那一份。
- 其他名稱的資料夾當成手動放的。
  - 主檔是「資料夾名稱.dll」。
  - 第一次看到時記成 `Current`，`Version` 先記 `0.0`。
  - 識別碼要載入後才知道，`Id` 先是 null。
- 有 `Pending` 的：`First` 是新版，`Fallback` 是 `Current`。

`LoadAll` 的規則：
- 先載入 `First`。
- 「載入失敗」包含三種情況：
  - DeskKit 回傳 `Error`。
  - `PluginInspection` 判定不能用。
  - 說明檔的識別碼和插件不同。
- `First` 載入失敗、而且有 `Fallback` 時，改載入 `Fallback`，`FirstLoaded` 是 false，`Problem` 照文字表。
- `First` 載入失敗、沒有 `Fallback` 時，放進 `Broken`，名稱用說明檔的名稱。

`Commit` 的規則：
- `First` 成功：`Current = Pending`、`Pending = null`，刪掉舊的 `Current` 資料夾。
- `First` 失敗：`Pending = null`，刪掉新版資料夾。
- 刪不掉的資料夾只記 log，不重試。下次啟動時，`Prepare` 會把它當成沒記錄的資料夾刪掉。手動放的資料夾不在這個規則裡，它的名稱不是 32 字。
- 手動放的資料夾載入成功後，補上 `Id` 和版本。

測試裡的「排隊」：直接寫 `plugins.json` 和 uuid 資料夾，不經過 `Stage`，因為 `Stage` 在 Task 3 才改。

- [ ] **Step 1: 照「設計文件要改的地方」改設計文件，commit**
- [ ] **Step 2: 寫測試**
  - `Start_LoadsTheQueuedVersion_AndDeletesTheOldFolder`：0.1.0 在用、0.2.0 排隊，`Start`。
    - 載入的是 0.2.0。
    - 0.1.0 的資料夾不見了。
    - `plugins.json` 的 `Current` 是 0.2.0、`Pending` 是 null。
  - `Start_FallsBackToTheOldVersion_WhenTheNewOneThrows`：0.2.0 的建構式丟例外。
    - 載入的是 0.1.0，設定和存過的密碼還在。
    - `InstallProblem` 是「示範插件 0.2.0 沒有裝上去：…。現在用的是 0.1.0，要更新請再從檔案安裝一次」。
    - 0.2.0 的資料夾不見了，`Pending` 是 null。
    - 再 `Start` 一次，`InstallProblem` 是 null，也沒有再試。
  - `Start_FallsBackToTheOldVersion_WhenTheIdsDiffer`：說明檔寫 `demo`，DLL 裡是 `mail`（Review Focus 1）。
  - `Start_NewPluginThatDoesNotLoad_IsBroken_WithItsName`：沒有舊版。`Broken` 裡的名稱是說明檔的「示範插件」，不是 32 字的資料夾名稱。
  - `Start_DeletesLeftovers_ButNotFoldersItDidNotCreate`：`plugins` 裡有三個資料夾，`.stage-x`、沒記錄的 32 字資料夾、`MyPlugin`。
    - 前兩個刪掉。
    - `MyPlugin` 還在，而且被當成插件載入。
  - `Start_ManuallyPlacedFolder_IsReplacedByAQueuedVersion`：`plugins/DemoPlugin` 是 0.1.0，`plugins.json` 排了 0.2.0 的 uuid 資料夾，`Start`。
    - 載入的是 0.2.0。
    - `DemoPlugin` 資料夾不見了。
  - `Start_OldFolderThatCannotBeDeleted_IsNotLoadedNextTime`：
    - 用 `FileShare.None` 鎖住舊版的一個檔案，`Start`。新版照常載入。
    - 放開鎖、再 `Start`。舊資料夾被刪掉，而且沒有被載入（Review Focus 3）。
  - `Start_RecordPointingToAMissingFolder_IsDropped`
  - `InstallErrorsTests`：四種 HResult 和 `UnauthorizedAccessException` 各回傳文字表的原因，其他例外回傳 null。
  - `PluginManifestTests`：說明檔 `folder` 讀成 `MainName`，寫回去還是 `folder`。
- [ ] **Step 3: 跑測試，確認因為還沒實作而失敗**
- [ ] **Step 4: 實作**
- [ ] **Step 5: 每一條規則故意弄壞一次，確認有測試會失敗。跑 `dotnet test --solution DeskNotifier.slnx`，全過、沒有警告**
- [ ] **Step 6: commit** `feat: 啟動時依 plugins.json 載入，新版載入失敗就改用舊版`

### Task 3: 從檔案安裝改成解到 `plugins/{uuid}`

**Files:**
- Modify:
  - `PluginInstaller.cs`：改寫 `Check`、`Stage`、`Pending`，拿掉 `ApplyPending` 和 `plugin-installs` 相關的程式。
  - `FolderMove.cs`：拿掉 `Copy`、`SameVolume`、`IsOtherVolume`。改名都在同一個 `plugins` 資料夾裡，不會跨硬碟。
  - `src/DeskNotifier.App/AppServices.cs`：拿掉 `ApplyPending()` 那一步。
  - `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`：`PendingInstall` 的欄位改了要跟著改。
- Test: `tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs`（拿掉 `plugin-installs` 的測試）、`tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes: `InstalledPlugins`、`InstallErrors`、`Prepare`/`Commit`（Task 2）。
- Produces:

```csharp
public sealed record PendingInstall(string Id, string Name, Version Version);   // 原本的 FolderName 改成 Id

// PluginInstaller（建構式參數不變）
public InstallCheck Check(PluginPackage package, IReadOnlyList<PluginEntry> installed, IReadOnlyList<BrokenPlugin> broken);
public void Stage(PluginPackage package);   // 寫不進去時丟 PluginInstallException，Message 照文字表，原本的例外在 InnerException
public IReadOnlyList<PendingInstall> Pending { get; }
public event Action? Changed;
```

`Check` 的規則：
- 識別碼和裝好的、排隊的、或 `plugins.json` 裡的任何一筆相同：`InstallKind.Replace`，`CurrentVersion` 是現在用的那一份的版本。不知道版本時是 null。
- 其他都是 `New`。
- 不再比對資料夾名稱。

`Stage` 的步驟：
1. 解到 `.stage-{uuid}`。
2. 改名成 `{uuid}`。
3. 寫進 `plugins.json` 的 `Pending`。
4. 同一個識別碼原本已經有排隊的新版：先刪掉那個資料夾，再換成這次的。那個資料夾還沒載入過，刪得掉。刪不掉的話留著，下次啟動 `Prepare` 會把它當成沒記錄的資料夾刪掉。

`Stage` 裡的每一步失敗，都不留下這次建的資料夾。IO 失敗先記 log，再丟 `PluginInstallException`。

- [ ] **Step 1: 寫測試**
  - `Stage_PutsTheFilesInANewFolderUnderPlugins_AndQueuesThem`：
    - `plugins` 裡多一個 32 字的資料夾，裡面有主檔。
    - `Pending` 有這一筆。
    - `plugins.json` 的 `Pending.Folder` 是那個名稱。
  - `Stage_SameIdAgain_ReplacesTheQueuedCopy_AndDeletesIt`：
    - 0.2.0 排隊後再裝 0.3.0。
    - `Pending` 只剩 0.3.0。
    - 0.2.0 的資料夾不見了。
  - `Stage_LeavesNothing_WhenWritingFails`：
    - 讓 `plugins` 是一個檔案，寫不進去。
    - 丟 `PluginInstallException`。
    - 沒有多出任何資料夾，`plugins.json` 不變。
  - `Stage_LockedFile_SaysWhyInChinese`：
    - 用 `FileShare.None` 鎖住 `plugins.json`。
    - `Message` 是「插件存不進去：檔案被其他程式使用中，可能是防毒軟體」。
  - `Pending_IsReadBackByANewInstaller`：新建一個 `PluginInstaller`，`Pending` 一樣。
  - `Check_SameIdAsInstalled_IsAReplace_WithItsVersion`
  - `Check_SameNameDifferentId_IsNew`
  - `InstallThenRestart_LoadsTheNewVersion`：從 `Stage` 到下一次 `Start` 走一遍，App 層的測試。
- [ ] **Step 2: 跑測試，確認因為還沒實作而失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 跑整個 solution 的測試，全過、沒有警告**
- [ ] **Step 5: commit** `feat: 從檔案安裝改成解到 plugins 底下的 uuid 資料夾`

### Task 4: 顯示名稱

**Files:**
- Modify:
  - `src/DeskNotifier.Core/AppSettings.cs`：加 `ConnectionSettings.DisplayName`。
  - `PluginEntry.cs`：加 `DisplayName`。
  - `PluginManager.cs`：`SaveAsync` 加參數；`Plugins` 改成依顯示名稱排序。
  - `PluginContext.cs`：通知用 `DisplayName`。
  - `NotificationCenter.cs`：`Publish`、`CatchUpStarted` 改收名稱。
  - 匯出匯入：`SettingsTransfer` 和預覽，需要的話才改。
  - `src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs`、`PluginsViewModel.cs`、`MainViewModel.cs`：改用顯示名稱。
  - `Views/PluginsView.axaml`：加「顯示名稱」欄位。
- Test: `PluginManagerTests.cs`、`NotificationCenterTests.cs`、`SettingsTransferTests.cs`、`tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**

```csharp
// ConnectionSettings 加上，舊設定檔沒有這個欄位時是 null
public string? DisplayName { get; init; }

// PluginEntry：使用者改過的名稱，沒改過是插件自己的名稱。整理過，可以直接顯示
public string DisplayName { get; }

// PluginManager.SaveAsync 最後加一個參數。null 代表不改，空字串或只有空白代表恢復成插件自己的名稱
string? displayName = null

// NotificationCenter：插件的 PluginInfo 參數改成整理過的名稱
public void Publish(string connectionId, string name, NotificationItem item);
public void CatchUpStarted(string connectionId, string name);
```

- `PluginContext` 每次送通知時讀 `entry.DisplayName`。這樣改名後不用重新啟動，下一則通知就用新名稱。
- 右欄在插件設定的上面加一個 `FormView`：
  - `FormModel` 只有一個文字欄位，標題「顯示名稱」，預設值是插件自己的名稱。
  - 跟著同一顆「儲存」和「放棄修改」，`CanSave` 兩個表單都要算。
- 左欄、右欄標題、常駐圖示的狀態清單、通知標題都改用 `DisplayName`。

- [ ] **Step 1: 寫測試**
  - `DisplayName_IsThePluginsName_UntilChanged`
  - `SaveAsync_StoresTheDisplayName_CleanedAndAtMost50`：存 60 個字，讀回 50 個字。
  - `SaveAsync_EmptyDisplayName_GoesBackToThePluginsName`
  - `OldSettingsFile_WithoutDisplayName_StillLoadsAndSaves`
  - `Toast_UsesTheDisplayName`：改名後送一則通知，標題開頭是新名稱。
  - `ExportThenImport_KeepsTheDisplayName`
  - `PluginsViewTests.Rename_ShowsTheNewName_InTheListAndHeading`：
    - 在「顯示名稱」輸入新名稱，按「儲存」。
    - 左欄和右欄標題都換成新名稱，左欄依新名稱排序。
  - `PluginsViewTests.TwoPluginsWithTheSameName_AreBothListed`（Review Focus 4）
  - `PluginsViewTests.DiscardChanges_AlsoUndoesTheDisplayName`
- [ ] **Step 2: 跑測試，確認因為還沒實作而失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 跑整個 solution 的測試**
- [ ] **Step 5: commit** `feat: 插件可以改顯示名稱，名稱一樣的插件可以並存`

### Task 5: 「插件」畫面：Enter 不安裝、中文原因、狀態圖示

**Files:**
- Modify:
  - `src/DeskNotifier.App/Views/InstallDialog.axaml`：拿掉「安裝」的 `IsDefault`。
  - `ViewModels/PluginsViewModel.cs`：`Stage` 錯誤顯示 `PluginInstallException.Message`。
  - `Views/PluginsView.axaml`：左欄狀態改成圖示，右欄顯示 `InstallProblem`。
  - `ViewModels/PluginsViewModel.cs` 的 `PluginItemViewModel`：圖示種類和 tooltip 文字。
- Test: `tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**

```csharp
public enum StatusKind { Ok, Idle, Attention, NotLoaded }   // 實心圓、空心圓、驚嘆號、叉叉
// PluginItemViewModel
public StatusKind StatusKind { get; }
public string StatusText { get; }   // tooltip 和報讀名稱，照文字表
```

- 圖示的形狀放進 DeskKit 或 App 共用的資源，不在 `PluginsView` 裡寫死路徑資料。
- 顏色只用現有的 `DeskKitAccentBrush`、`DeskKitSubtleBrush`、`DeskKitProblemBrush`。
- 圖示設 `ToolTip.Tip` 和 `AutomationProperties.Name`，兩個都是 `StatusText`。
- 右欄標題下面原本的狀態文字保留。
- `InstallProblem` 用既有的 `TextBlock.problem` 顯示在說明下面。

- [ ] **Step 1: 寫測試**
  - `Keyboard_CanInstall` 改成兩個測試：
    - `Enter_DoesNotInstall`：確認視窗開著時按 Enter，`plugins` 沒有多出資料夾，`Pending` 是空的。
    - `Keyboard_CanInstall_WithTab`：Tab 到「安裝」再按 Enter，裝進排隊。
  - `StatusIcon_ShowsTheStateAsATooltip`：分別讓插件是以下五種狀態，檢查 `StatusKind`，以及 tooltip 和報讀名稱的文字。
    - 正常
    - 已停用
    - 需要重新登入，原因是「帳號或密碼錯誤」
    - 出錯已停止
    - 沒有載入
  - `FailedUpdate_IsExplainedInTheDetails`：`InstallProblem` 的文字出現在右欄。
  - `InstallThatCannotBeWritten_SaysWhy`：鎖住 `plugins.json`，顯示「插件存不進去：檔案被其他程式使用中，可能是防毒軟體」。
- [ ] **Step 2: 跑測試，確認因為還沒實作而失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 截圖淺色和深色各一張到 `artifacts/looks/`，確認圖示在每種外觀都看得清楚。既有的外觀測試有算對比的話，把圖示顏色加進去，標準是 3 以上**
- [ ] **Step 5: 跑整個 solution 的測試，commit** `feat: 插件畫面的狀態改成圖示，安裝錯誤講原因，Enter 不會直接安裝`

### Task 6: 扁平按鈕的樣式全系統共用，靠左的對齊文字

在 `../deskkit` 和 desk-notifier 兩邊做。

現在 `Button.flat` 的「主題色文字」寫了四份：
- `PluginsView.axaml`
- `SettingsView.axaml`
- `MainWindow.axaml`（`Border.notice` 裡）
- DeskKit 的 `FormView.axaml`

扁平按鈕的邊框加內距是 12，所以放在一欄文字最左邊時，字會比上面的文字往右縮 12。

**Files:**
- Modify: `../deskkit/src/DeskKit.UI/Look/Styles.axaml`、`../deskkit/src/DeskKit.UI/Forms/FormView.axaml`、`../deskkit/CHANGELOG.md`
- Modify: `src/DeskNotifier.App/Views/PluginsView.axaml`、`SettingsView.axaml`、`MainWindow.axaml`，以及其他用到扁平按鈕的畫面
- Modify: `docs/stage2-acceptance.md`（安裝、換版本、改名、狀態圖示的驗收項目）、`docs/writing-plugins.md`（說明檔的 `folder` 是主檔名稱）
- Test: `../deskkit/tests/DeskKit.UI.Tests/` 的樣式測試、`tests/DeskNotifier.App.Tests/` 的外觀測試

**Interfaces:**
- DeskKit `Styles.axaml` 新增兩個 class：
  - `Button.flat.accent`：文字用 `DeskKitAccentBrush`，滑鼠移上去用 `DeskKitTextBrush`。
  - `Button.flat.flush`：`Margin="-12,0,0,0"`，讓按鈕上的字和上面的文字對齊。滑鼠移上去和按下去的底色會往左延伸到 Margin 裡。
- 使用規則，寫在 DeskKit `README` 的樣式那一段：
  - 旁邊都是文字的扁平按鈕，加 `accent`。
  - 一欄裡最左邊的扁平按鈕，加 `flush`。和別的按鈕並排時，只有第一顆加。

- [ ] **Step 1: 寫測試**
  - `NoViewRedefinesFlatButtons`：
    - 掃描兩個 repo 的 `.axaml`。
    - 除了 DeskKit 的 `Styles.axaml`，沒有任何檔案寫 `Selector="Button.flat` 開頭的樣式。
    - 例外：`Border.notice Button.flat` 只設 `Margin`，允許。
  - `FlushFlatButton_LinesUpWithTheTextAbove`：
    - headless 量「還沒有插件」標題和「從檔案安裝…」按鈕裡的字，兩者的左邊 x 相差不到 1。
    - 「設定」畫面「匯出和匯入設定」標題和「匯出設定」也一樣。
  - `FlushFlatButton_FocusRingIsNotClipped`：Tab 到「從檔案安裝…」，焦點外框完整，沒有被父層切掉（Review Focus 5）。
- [ ] **Step 2: 跑測試，確認失敗**
- [ ] **Step 3: 實作**
  - 拿掉四份重複的樣式，改用 `accent`。
  - 逐一檢查每個畫面的扁平按鈕，該加 `flush` 的加上。
  - 在報告裡列出每個畫面改了哪幾顆。
- [ ] **Step 4: 每個畫面淺色和深色各截一張到 `artifacts/looks/`，和改之前對照，確認沒有跑版**
- [ ] **Step 5: 更新驗收文件和寫插件文件**
- [ ] **Step 6: 實際跑一次：打包、用 `--data-folder <暫存資料夾>` 啟動，走過以下步驟。跑完只清掉這次的 HKCU 和憑證項目**
  1. 裝 0.1.0 → 重新啟動。
  2. 裝壞掉的 0.2.0 → 重新啟動 → 看到原因、仍是 0.1.0。
  3. 改顯示名稱 → 收到的通知標題是新名稱。
- [ ] **Step 7: 跑兩邊的測試，commit**
  - deskkit：`feat: 扁平按鈕的主題色和靠左對齊改成共用樣式`
  - desk-notifier：`refactor: 扁平按鈕改用 DeskKit 的共用樣式，靠左的對齊文字`
