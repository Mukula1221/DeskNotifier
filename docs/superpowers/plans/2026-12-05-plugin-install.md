# 從檔案安裝插件 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 使用者在「插件」畫面按「從檔案安裝…」，選維護者打包好的插件檔（`.dnplugin`），確認後按一次「重新啟動」就裝好或換成新版，不用自己把檔案放進 `plugins` 資料夾。維護者用一個指令把插件專案打包成插件檔。

**Architecture:** 插件檔是一個 zip，根目錄放插件 `dotnet publish` 的輸出，再加一個說明檔 `desk-notifier-plugin.json`。主程式先只讀說明檔和檔案清單，檢查過才顯示確認，不執行插件的程式碼。確認後解壓到資料夾 `plugin-installs`，下次啟動、還沒載入任何插件之前，搬進 `plugins`。原因是 Windows 會鎖住載入過的 DLL，執行中換不掉舊版，而且 DeskKit 的 `PluginLoader` 只能啟動時載入一次。

**Tech Stack:** C#、.NET 10、`System.IO.Compression`（.NET 內建）、DeskKit（`../deskkit`）、Avalonia 12.2.1、CommunityToolkit.Mvvm 8.4.2、xunit.v3、Avalonia.Headless

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 6 節「插件」畫面、第 9 節、第 13 節、第 14 節）。Task 2 第 1 步先照下面「設計文件要改的地方」改好設計文件。

**前提：** 第二階段（`docs/superpowers/plans/2026-12-03-stage2-main-app.md`）已經驗收。

## 使用者決定的事（2026-12-05）

- 插件要能在畫面上從檔案匯入，不要使用者自己放進 `plugins` 資料夾。
- 簽章還沒做之前，沒有簽章的插件檔可以安裝，但安裝前要跳警告，說明插件讀得到密碼，使用者確認才裝。第四階段加上簽章後，改成只接受簽章正確的。
- 第二階段先驗收，這個功能開新分支做。

## 設計文件要改的地方

Task 2 第 1 步照這裡改，commit 訊息：`docs: 設計文件加上從檔案安裝插件`。

- 第 6 節「插件」畫面，加一條：「左欄下方有『從檔案安裝…』，選維護者給的插件檔（`.dnplugin`）安裝或換成新版。裝好之後要重新啟動主程式才會生效，畫面上有『重新啟動』，按一次就好。【已決定】」
- 第 9 節攻擊表「惡意插件」那一列的防護改成：「第四階段之前：從檔案安裝時跳警告，說明插件讀得到密碼，使用者確認才安裝。第四階段起：插件和清單都要有維護者的簽章，先驗證再載入。」擋不住的部分加上「第四階段之前，使用者裝了別人給的惡意插件檔」。
- 第 9 節攻擊表加一列：「插件檔裡藏了 `../` 或絕對路徑，想寫到別的資料夾｜解壓之前檢查每個路徑，有一個不對就整個不裝；限制檔案大小和數量｜」。
- 第 9 節「具體做法」最後一條「不提供從檔案安裝沒有簽章的插件…【提案】」改成：「可以從檔案安裝插件【已決定】。第四階段加上簽章之前，沒有簽章的插件檔安裝前要跳警告；第四階段起只接受簽章正確的插件檔。」
- 第 13 節「更新插件時要不要重新啟動主程式」改成：「要重新啟動，使用者按一次『重新啟動』就好。【已決定】」
- 第 14 節第 2 步後面加：「2-1. 從檔案安裝插件，以及維護者打包插件的指令。」

## 這一次不做

- 移除插件、停用以外的刪除設定和密碼（第四階段，設計文件第 6 節）。
- 簽章和插件清單（第四階段）。
- 取消已經排好、還沒重新啟動的安裝。要換掉的話，再裝一次別的版本就會蓋過去。

## Global Constraints

- repo 會公開。程式、測試、文件、commit 訊息都不能出現公司名稱、公司網址、主機位址、真實帳號。範例用 `example.com`。
- 密碼和 token 只存在 `ISecretStore`。不寫進設定檔、log、例外訊息、`ToString()`。
- 不吞例外。認得的轉成白話，不認得的記到 log，並讓使用者看得到異常。
- 插件的 `Id` 只能是 `^[a-z0-9][a-z0-9-]{0,63}$`，用 `IdFormat`，不要另寫一份。
- 插件檔和說明檔裡的文字（名稱、資料夾名稱）都當成陌生人寫的，顯示和寫進 log 之前先經過 `DisplayText.Clean`。
- 在使用者按「安裝」之前，不執行插件檔裡的任何程式碼，也不寫任何檔案。
- 解壓前檢查完整份插件檔，一個項目不對就整個不裝，不留下解到一半的資料夾。
- 會存進檔案的 record 以後要加欄位時，一定要有預設值。
- 通用的功能放 `DeskKit`，只有 Desk Notifier 才有的放 `src/`。DeskKit 少了東西就在 `../deskkit` 開分支修改並補測試。兩邊的 `Architecture.Tests` 要一直通過。
- 畫面上的文字要短，寫給一般使用者看，不加多餘的說明和提示圖示。同一個東西在每個畫面用同一個名稱：按鈕叫「從檔案安裝…」，檔案叫「插件檔」。
- 介面文字和註解用繁體中文。註解只寫「為什麼」。
- desk-notifier 的 commit 只能在 `feature/plugin-install`，從 `feature/stage2-main-app` 開出來。deskkit 的 commit 只能在 `feature/read-file-bytes`，從 `feature/initial-libraries` 開出來。一律列出檔名，不用 `git add -A`。不 push。
- commit 前確認 `git var GIT_AUTHOR_IDENT` 是 `Mukula1221`。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。
- 這台電腦跑 git 會報 dubious ownership，用 `git -c safe.directory=<repo 路徑>`，不要改 global 設定。

## 固定的值

| 項目 | 值 |
|---|---|
| 插件檔副檔名 | `dnplugin` |
| 插件檔大小上限 | 100 MB（`100 * 1024 * 1024`） |
| 解開後總大小上限 | 300 MB |
| 項目數上限 | 5000 |
| 一個項目的路徑長度上限 | 260 字 |
| 說明檔名稱 | `desk-notifier-plugin.json`，放在 zip 根目錄 |
| 說明檔大小上限 | 64 KB |
| 資料夾名稱格式 | `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`，不能以 `.` 結尾 |
| 排隊中的安裝 | `{資料夾}/plugin-installs/{插件資料夾名稱}`，`{資料夾}` 是 `AppFolders.Data` |
| 打包出來的檔名 | `{插件資料夾名稱}-{版本}.dnplugin`，例如 `DemoPlugin-0.1.0.dnplugin` |

說明檔格式：

```json
{ "format": 1, "folder": "DemoPlugin", "id": "demo", "name": "示範插件", "version": "0.1.0", "minimumHostVersion": "0.1.0" }
```

## 給使用者看的文字

| 情況 | 文字 |
|---|---|
| 按鈕 | 從檔案安裝… |
| 選檔案視窗的檔案種類 | 插件檔 |
| 確認（新裝） | 標題「要安裝「{名稱}」嗎？」，內容「版本 {版本}」 |
| 確認（換版本） | 標題「要把「{名稱}」換成 {新版本} 嗎？」，內容「目前是 {舊版本}」 |
| 確認的警告 | 這個插件沒有簽章，沒辦法確認是誰做的。插件讀得到你在 Desk Notifier 存的密碼，只安裝你信得過的人給的檔案。 |
| 確認的按鈕 | 安裝、取消 |
| 排隊中 | 重新啟動後才會裝好：{名稱} {版本}（多個用「、」接） |
| 排隊中的按鈕 | 重新啟動 |
| 不是 zip、沒有說明檔、說明檔看不懂、少了主檔 | 這不是 Desk Notifier 的插件檔 |
| 說明檔的 format 比 1 大 | 這個插件檔來自比較新的版本，請先更新程式 |
| 需要的主程式版本比現在新 | 需要更新主程式才能安裝這個插件 |
| 路徑不安全、有連結 | 插件檔裡有不安全的路徑，沒有安裝 |
| 超過大小或數量上限 | 插件檔太大，沒有安裝 |
| 識別碼和別的資料夾的插件一樣 | 已經裝了識別碼相同的插件「{名稱}」，沒有安裝 |
| 寫不進硬碟 | 插件存不進去，詳細內容在 log |
| 啟動時新版搬不進去 | 新版裝不上去，下次啟動會再試，詳細內容在 log |
| 裝好的插件和說明檔的識別碼不同 | 插件檔寫的識別碼和插件本身不同 |

## Review Focus

1. 插件檔裡有 `../evil.dll`、`C:\x.dll`、`/x.dll` 這類路徑。整個不裝，`plugin-installs` 和 `plugins` 都沒有多出任何檔案。（Task 2、Task 4）
2. 使用者按了「安裝」，但沒按「重新啟動」，而是從常駐圖示按「結束」再打開。新版一樣要裝好。（Task 4、Task 5）
3. 啟動時舊版的資料夾被防毒軟體鎖住，搬不動。舊版照常載入，新版留著下次再試，「插件」畫面看得到原因。（Task 4）
4. 說明檔寫識別碼 `demo`，DLL 裡的插件其實是 `mail`。不能用 `demo` 的身分載入。（Task 4）
5. 插件表單改到一半沒存，就按「重新啟動」。要先問「要放棄修改嗎？」。（Task 6）

## 檔案結構

```
../deskkit/src/DeskKit.UI/IFilePicker.cs、FilePicker.cs   加上讀二進位檔（Task 1）
src/DeskNotifier.Core/Plugins/Packages/
  PluginManifest.cs           說明檔的內容（Task 2）
  PluginPackage.cs            讀插件檔、檢查、解壓（Task 2）
  PluginInstaller.cs          排隊、啟動時搬進 plugins、安裝前的衝突檢查（Task 4）
src/DeskNotifier.PluginPack/  維護者打包插件的指令（Task 3）
src/DeskNotifier.App/
  Program.cs                  重新啟動（Task 5）
  ViewModels/InstallViewModel.cs、Views/InstallDialog.axaml   確認視窗（Task 6）
```

---

### Task 1: DeskKit 的選檔案功能可以讀二進位檔

在 `../deskkit` 做。

**Files:**
- Modify: `../deskkit/src/DeskKit.UI/IFilePicker.cs`、`../deskkit/src/DeskKit.UI/FilePicker.cs`、`../deskkit/src/DeskKit.UI/README.md`、`../deskkit/CHANGELOG.md`
- Test: `../deskkit/tests/DeskKit.UI.Tests/` 裡 `FilePicker` 的測試檔
- Modify: 兩個 repo 裡所有實作 `IFilePicker` 的假物件（例如 `tests/DeskNotifier.App.Tests` 裡的）

**Interfaces:**
- Produces: `IFilePicker.ReadBytesAsync()`

```csharp
/// <summary>請使用者選一個檔案，讀出全部的內容。</summary>
/// <returns>檔案的內容，使用者取消時是 null。</returns>
/// <exception cref="InvalidDataException">檔案太大。訊息可以直接給使用者看。</exception>
/// <exception cref="IOException">讀不到檔案。</exception>
/// <exception cref="UnauthorizedAccessException">沒有權限讀取。</exception>
Task<byte[]?> ReadBytesAsync();
```

- [ ] **Step 1: 寫會失敗的測試**（用現有測試的假 `IStorageProvider`）

```csharp
[Fact] public Task ReadBytes_ReturnsTheWholeFile();          // 內容是 0x50 0x4B 0x03 0x04 0xFF，原樣讀回來，不檢查是不是文字
[Fact] public Task ReadBytes_ReturnsNull_WhenCancelled();
[Fact] public Task ReadBytes_RejectsAFileOverTheLimit();      // maxBytes 10，檔案 11 bytes，丟 InvalidDataException，訊息和 ReadTextAsync 的一樣
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --solution DeskKit.slnx`（在 `../deskkit`）
Expected: 編譯失敗，找不到 `ReadBytesAsync`。

- [ ] **Step 3: 實作**，和 `ReadTextAsync` 共用選檔案和讀取上限的程式，不另寫一份。`maxBytes` 的上限照舊是建構式的參數。
- [ ] **Step 4: 執行測試，確認通過**，再補 README 和 CHANGELOG。
- [ ] **Step 5: Commit**，訊息：`feat: 選檔案可以讀二進位檔`
- [ ] **Step 6:** 在 desk-notifier 把所有實作 `IFilePicker` 的假物件補上 `ReadBytesAsync`，`dotnet test --solution DeskNotifier.slnx` 全部通過後 commit，訊息：`test: 假的選檔案補上讀二進位檔`

---

### Task 2: 插件檔的格式和檢查

**Files:**
- Modify: `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（照上面「設計文件要改的地方」）
- Create: `src/DeskNotifier.Core/Plugins/Packages/PluginManifest.cs`、`PluginPackage.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginPackageTests.cs`

**Interfaces:**
- Consumes: `IdFormat`、`DisplayText.Clean`
- Produces:

```csharp
public sealed record PluginManifest(string Folder, string Id, string Name, Version Version, Version MinimumHostVersion)
{
    public const string FileName = "desk-notifier-plugin.json";
    public string ToJson();                                  // format 固定寫 1
    public static PluginManifest Parse(string json);         // 看不懂丟 PluginPackageException
}

public sealed class PluginPackageException(string message) : Exception(message);   // 訊息直接給使用者看

public sealed class PluginPackage
{
    public PluginManifest Manifest { get; }                  // Name 已經清過，最長 50 字
    // 只讀說明檔和檔案清單，不解壓、不寫檔。檢查沒過丟 PluginPackageException
    public static PluginPackage Read(byte[] bytes, Version hostVersion);
    // 解到 folder（必須不存在），失敗時刪掉 folder 再往外丟
    public void ExtractTo(string folder);
}
```

- [ ] **Step 1: 改設計文件並 commit**，訊息：`docs: 設計文件加上從檔案安裝插件`
- [ ] **Step 2: 寫會失敗的測試**（在測試裡用 `ZipArchive` 組出各種插件檔，正常的那份放 `DemoPlugin.dll` 和說明檔）

```csharp
[Fact] public void ValidPackage_IsRead_WithoutWritingAnything();      // Manifest.Id 是 "demo"，暫存資料夾沒有多出檔案
[Theory]
[InlineData("../evil.dll")] [InlineData("..\\evil.dll")] [InlineData("C:/evil.dll")] [InlineData("/evil.dll")]
[InlineData("sub/../../evil.dll")] [InlineData("C:evil.dll")]
public void UnsafePath_RejectsThePackage(string entry);                // 「插件檔裡有不安全的路徑，沒有安裝」
[Fact] public void SymbolicLinkEntry_RejectsThePackage();             // ExternalAttributes 的 Unix 模式是 0xA000
[Fact] public void SameNameTwice_IgnoringCase_RejectsThePackage();     // a.dll 和 A.DLL
[Fact] public void TooManyEntries_RejectsThePackage();                 // 5001 個，「插件檔太大，沒有安裝」
[Fact] public void TooLargeWhenUnpacked_RejectsThePackage();           // 說明的總大小超過 300 MB
[Fact] public void PathLongerThan260_RejectsThePackage();
[Theory]
[InlineData("not a zip")]          // 「這不是 Desk Notifier 的插件檔」
[InlineData("zip without manifest")]
[InlineData("manifest is not json")]
[InlineData("manifest without id")]
[InlineData("main dll missing")]   // 說明檔 folder 是 DemoPlugin，但沒有 DemoPlugin.dll
public void NotAPluginPackage_IsExplained(string kind);
[Fact] public void NewerFormat_AsksToUpdate();                         // format 2，「這個插件檔來自比較新的版本，請先更新程式」
[Fact] public void PluginForANewerHost_IsRejected();                   // minimumHostVersion 99.0，「需要更新主程式才能安裝這個插件」
[Theory, InlineData("../evil"), InlineData("A"), InlineData("")]
public void BadId_IsRejected(string id);                               // 「這不是 Desk Notifier 的插件檔」
[Theory, InlineData(".hidden"), InlineData("a/b"), InlineData("name.")]
public void BadFolderName_IsRejected(string folder);
[Fact] public void NameWithControlCharacters_IsCleaned();
[Fact] public void ExtractTo_WritesEveryFile_InsideTheFolder();
[Fact] public void ExtractTo_ThatFails_LeavesNoFolder();               // 第二個項目的位置被一個同名資料夾佔住，丟 IOException，folder 不存在
[Fact] public void Manifest_RoundTrips();
```

- [ ] **Step 3: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginPackage`。

- [ ] **Step 4: 實作。** 路徑檢查：把 `\` 當成 `/`，拒絕開頭是 `/`、任何一段是 `..` 或 `.`、含 `:`，再確認 `Path.GetFullPath(Path.Combine(folder, entry))` 在 `folder` 裡面（解壓時再檢查一次）。總大小用每個項目的 `Length` 加總，解壓時實際寫入超過也要停。說明檔用 `System.Text.Json`，多的欄位忽略。主檔是 zip 根目錄的 `{Folder}.dll`。
- [ ] **Step 5: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 讀取並檢查插件檔`

---

### Task 3: 維護者打包插件的指令

**Files:**
- Create: `src/DeskNotifier.PluginPack/DeskNotifier.PluginPack.csproj`、`Program.cs`、`PluginPacker.cs`
- Modify: `DeskNotifier.slnx`、`docs/writing-plugins.md`（加「打包」一節）、`tests/Architecture.Tests/DependencyTests.cs`（如果專案依賴有清單要更新）
- Test: `tests/DeskNotifier.Core.Tests/PluginPackerTests.cs`（或新的 `tests/DeskNotifier.PluginPack.Tests`，照現有專案的切法選一個）

**Interfaces:**
- Consumes: `PluginManifest`、`PluginPackage.Read`、`PluginLoader<INotifierPlugin>`、`PluginInspection`
- Produces: 指令 `dotnet run --project src/DeskNotifier.PluginPack -- <插件的 .csproj> --output <資料夾>`，印出插件檔的完整路徑；失敗時印原因，結束碼不是 0。

```csharp
public static class PluginPacker
{
    // publishFolder 是 dotnet publish 的輸出，資料夾名稱等於主檔名稱。回傳寫好的插件檔路徑
    public static string Pack(string publishFolder, string outputFolder, Version hostVersion);
}
```

- [ ] **Step 1: 寫會失敗的測試**（用 Core 測試已經複製好的 `plugins/DemoPlugin`）

```csharp
[Fact] public void PackedDemoPlugin_CanBeRead();          // 檔名 DemoPlugin-{版本}.dnplugin；PluginPackage.Read 成功，Id "demo"、Name "示範插件"
[Fact] public void Manifest_ComesFromThePluginItself();   // version、minimumHostVersion 和 DemoPlugin 的 Info 相同
[Fact] public void BrokenPlugin_IsNotPacked();            // 資料夾裡沒有主檔，丟例外，訊息有原因，輸出資料夾沒有檔案
[Fact] public void PackageHasNoAbsolutePaths();           // 每個項目都是相對路徑，用 / 分隔
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --solution DeskNotifier.slnx`
Expected: 編譯失敗，找不到 `PluginPacker`。

- [ ] **Step 3: 實作。** `Pack` 用 `PluginLoader` 載入 publish 的輸出，經過 `PluginInspection` 檢查，從插件的 `Info` 產生說明檔，再把整個資料夾和說明檔壓成 zip，最後用 `PluginPackage.Read` 讀一次確認。`Program` 對 .csproj 執行 `dotnet publish -c Release -o <暫存>/<.csproj 檔名>`，再呼叫 `Pack`。主程式版本用 `PluginManager` 的那個版本，不另寫一份。`PluginInspection` 是 internal，Core 加 `InternalsVisibleTo` 給 `DeskNotifier.PluginPack`。
- [ ] **Step 4: 執行測試，確認通過。** 再實際跑一次 `dotnet run --project src/DeskNotifier.PluginPack -- samples/DemoPlugin/DemoPlugin.csproj --output artifacts/plugins`，確認產生 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`。
- [ ] **Step 5: 寫 `docs/writing-plugins.md` 的「打包」一節**：一行指令、產生的檔名、交給使用者後在「插件」畫面按「從檔案安裝…」。範例用上面的指令。
- [ ] **Step 6: Commit**，訊息：`feat: 打包插件的指令`

---

### Task 4: 排隊安裝和啟動時換上新版

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/Packages/PluginInstaller.cs`
- Modify: `src/DeskNotifier.Core/Plugins/PluginEntry.cs`（加 `FolderName`）、`PluginInspection.cs`（檢查說明檔的識別碼）、`PluginManager.cs`（傳資料夾名稱和說明檔的識別碼給檢查）
- Test: `tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs`、`PluginManagerTests.cs`

**Interfaces:**
- Consumes: `PluginPackage`、`PluginManifest`、`PluginEntry`、`BrokenPlugin`、`FileLog`
- Produces:

```csharp
public sealed record PendingInstall(string FolderName, string Name, Version Version);
public enum InstallKind { New, Replace }
public sealed record InstallCheck(InstallKind Kind, Version? CurrentVersion);

public sealed class PluginInstaller(string dataFolder, string pluginsFolder, FileLog log)
{
    public IReadOnlyList<PendingInstall> Pending { get; }    // 建構時讀 plugin-installs 裡的說明檔
    public event Action? Changed;

    // 衝突檢查。識別碼和別的資料夾的插件一樣丟 PluginPackageException（「已經裝了識別碼相同的插件「{名稱}」，沒有安裝」）
    public InstallCheck Check(PluginPackage package, IReadOnlyList<PluginEntry> installed, IReadOnlyList<BrokenPlugin> broken);

    // 解到 plugin-installs/{Folder}，同一個資料夾已經排隊的換掉。寫不進去丟 IOException 或 UnauthorizedAccessException
    public void Stage(PluginPackage package);

    // 啟動時、PluginManager.LoadAll 之前呼叫。回傳換不上去的，放進「插件」畫面的 Broken
    public IReadOnlyList<BrokenPlugin> ApplyPending();
}

// PluginEntry 加上
public string FolderName { get; }
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Stage_ThenApply_PutsThePluginIntoThePluginsFolder();   // plugins/DemoPlugin/DemoPlugin.dll 存在，plugin-installs 空了
[Fact] public void Pending_IsKept_AfterRestart();                          // 新的 PluginInstaller 讀得到 Pending
[Fact] public void StagingTheSameFolderAgain_ReplacesTheQueuedOne();        // 先排 0.1.0 再排 0.2.0，Pending 只有 0.2.0
[Fact] public void Apply_ReplacesTheOldVersion_AndKeepsNoOldFiles();       // 舊版多了一個 old.txt，換完不見
[Fact] public void Apply_WhenTheOldFolderIsLocked_KeepsTheOldVersion();     // 舊版裡開著一個 FileShare.None 的檔案；舊版完整，Pending 還在，回傳 BrokenPlugin，原因「新版裝不上去，下次啟動會再試，詳細內容在 log」
[Fact] public void Check_NewPlugin_IsNew();
[Fact] public void Check_SameFolder_IsReplace_WithTheCurrentVersion();
[Fact] public void Check_SameFolderAsABrokenPlugin_IsReplace();             // CurrentVersion 是 null
[Fact] public void Check_SameIdInAnotherFolder_IsRejected();
[Fact] public void Stage_ThatFails_LeavesNothingBehind();                   // plugin-installs 的位置是一個檔案（Windows 的唯讀屬性擋不住寫入，不要用）
// PluginManagerTests
[Fact] public void ManifestWithAnotherId_IsNotLoaded();                     // 說明檔寫 "other"，DemoPlugin 是 "demo"；在 Broken，原因「插件檔寫的識別碼和插件本身不同」
[Fact] public void FolderWithoutManifest_StillLoads();                      // 開發時手動放的資料夾照舊可以用
[Fact] public void Entry_KnowsItsFolderName();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginInstaller`。

- [ ] **Step 3: 實作。** `Stage` 先解到 `plugin-installs/.{Folder}-{亂數}`，成功才改名成 `plugin-installs/{Folder}`，所以 `ApplyPending` 看到的一定是完整的。`ApplyPending` 先把舊版改名成 `plugin-installs/.old-{Folder}-{亂數}`，再把新版搬進 `plugins`，搬失敗就把舊版改回去；最後才刪 `.old-*`，刪不掉記到 log、下次啟動再刪。`plugins` 和資料資料夾不在同一顆硬碟時 `Directory.Move` 會失敗，改成複製再刪除。開頭是 `.` 的資料夾不算排隊中的安裝。
- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 排隊安裝插件，啟動時換上新版`

---

### Task 5: 啟動時套用排隊的安裝，按一次重新啟動

**Files:**
- Modify: `src/DeskNotifier.App/AppServices.cs`、`src/DeskNotifier.App/Program.cs`、`src/DeskNotifier.App/App.axaml.cs`
- Test: `tests/DeskNotifier.App.Tests/AppServicesTests.cs`、新增 `tests/DeskNotifier.App.Tests/ProgramTests.cs`（已經有測 `Program` 的檔案就加在那裡）

**Interfaces:**
- Consumes: `PluginInstaller`
- Produces:

```csharp
// AppServices
public PluginInstaller Installer { get; }
public event Action? RestartRequested;
public void RequestRestart();               // 只觸發事件，關程式由 App 做

// Program
internal static string[] RestartArguments(string[] args);   // 拿掉 -Embedding 和 --background，其他照舊
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Start_AppliesPendingInstalls_BeforeLoadingPlugins();   // 排一個 DemoPlugin，Start 後 Plugins.Plugins 有 demo
[Fact] public void InstallThatCannotBeApplied_IsListedAsBroken();          // Plugins.Broken 有那個資料夾和原因
[Fact] public void RequestRestart_RaisesTheEvent();
[Theory]
[InlineData(new[] { "-Embedding" }, new string[0])]
[InlineData(new[] { "--background" }, new string[0])]
[InlineData(new[] { "--data-folder", "D:\\x" }, new[] { "--data-folder", "D:\\x" })]
public void RestartArguments_OpenTheWindow_AndKeepTheFolders(string[] args, string[] expected);
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `Installer`。

- [ ] **Step 3: 實作。** `AppServices.Start` 先 `Installer.ApplyPending()`，再 `LoadAll`，換不上去的併進 `Plugins.Broken`（`PluginManager` 加一個接收額外 `BrokenPlugin` 的方式，或 `LoadAll` 加參數，選改動小的）。`App` 收到 `RestartRequested` 時記下要重新啟動，照平常「結束」的流程關掉。`Program.Main` 在 `using (instance)` 結束、`SingleInstance` 放掉之後，才用 `Environment.ProcessPath` 和 `RestartArguments(args)` 啟動新的程式，順序反過來的話新的那一份會以為已經有一份在執行而直接結束。啟動新程式失敗時記到 log，不能讓程式當掉。
- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 啟動時套用排隊的插件安裝，可以重新啟動`

---

### Task 6: 「插件」畫面的「從檔案安裝…」

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/InstallViewModel.cs`、`src/DeskNotifier.App/Views/InstallDialog.axaml`（含 `.axaml.cs`）
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`、`src/DeskNotifier.App/Views/PluginsView.axaml`、`src/DeskNotifier.App/Views/MainWindow.axaml.cs`（第二個 `FilePicker`：「插件檔」、`dnplugin`、上限 100 MB）、`MainViewModel.cs`
- Modify: `docs/stage2-acceptance.md`、`README.md`
- Test: `tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes: `IFilePicker.ReadBytesAsync`、`PluginPackage`、`PluginInstaller`、`AppServices.RequestRestart`
- Produces: 無，只有畫面用。

- [ ] **Step 1: 寫會失敗的測試**（插件檔用 Task 3 的 `PluginPacker` 從 `DemoPlugin` 打包，或在測試裡組）

```csharp
[Fact] public Task InstallButton_IsShown_EvenWithoutPlugins();            // 「還沒有插件」時也看得到「從檔案安裝…」
[Fact] public Task Install_AsksFirst_WithTheWarning();                     // 確認視窗有「要安裝「示範插件」嗎？」、「版本 0.1.0」和警告全文
[Fact] public Task Install_ThenConfirm_ShowsItIsWaitingForARestart();     // 「重新啟動後才會裝好：示範插件 0.1.0」和「重新啟動」
[Fact] public Task Install_ThenCancel_ChangesNothing();                    // plugin-installs 沒有東西
[Fact] public Task InstallingANewerVersion_SaysWhatItReplaces();           // 「要把「示範插件」換成 0.2.0 嗎？」、「目前是 0.1.0」
[Fact] public Task BadFile_IsExplained_WithoutAsking();                    // 不是 zip 的檔案，顯示「這不是 Desk Notifier 的插件檔」，沒有確認視窗
[Fact] public Task FileThatIsTooLarge_IsExplained();                       // ReadBytesAsync 丟 InvalidDataException，顯示它的訊息
[Fact] public Task Restart_WithUnsavedChanges_AsksBeforeDiscarding();      // 「要放棄修改嗎？」，按「繼續編輯」不重新啟動
[Fact] public Task Restart_RequestsARestart();
[Fact] public Task Keyboard_CanInstall();                                  // Tab 到「從檔案安裝…」按 Enter，確認視窗用 Enter 按「安裝」
[Fact] public Task PendingInstalls_AreShown_AfterReopening();              // 新的 PluginsViewModel 一打開就顯示排隊中的
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`
Expected: 編譯失敗，找不到 `InstallViewModel`。

- [ ] **Step 3: 實作。** 按鈕放在左欄「已安裝」清單下方，樣式用現有的 `Button.flat`；沒有插件時放在「還沒有插件」下面。確認視窗照 `ImportDialog` 的樣子和按鍵處理做，不另外設計。錯誤文字放在按鈕下方，用現有的 `TextBlock.problem`。讀檔、檢查、排隊的時候畫面照「匯入設定」的做法擋住操作。「重新啟動」走 `PluginsViewModel` 現有的「要放棄修改嗎？」流程。
- [ ] **Step 4: 執行測試，確認通過。**
- [ ] **Step 5: 更新文件。**
  - `docs/stage2-acceptance.md`：打包步驟改成打包主程式，再用 `PluginPack` 打包示範插件到 `artifacts/plugins`，不再直接發布到 `%LOCALAPPDATA%\DeskNotifier\plugins`。「第一則通知」之前加一項「從檔案安裝」：按「從檔案安裝…」選 `DemoPlugin-0.1.0.dnplugin`，看到警告，按「安裝」再按「重新啟動」，「插件」畫面出現「示範插件」。最後加兩項：選一個隨便改副檔名的檔案，顯示「這不是 Desk Notifier 的插件檔」；再裝一次同一個插件檔，確認視窗寫「換成」。清理清單照舊，`plugin-installs` 在 `%LOCALAPPDATA%\DeskNotifier` 裡面，會一起刪掉。
  - `README.md`：「還在開發」那段，插件的說明改成可以在「插件」畫面從檔案安裝。
- [ ] **Step 6: 打包並實際操作一次**：照驗收文件新的打包步驟打包，用暫存的資料夾（`--data-folder`）啟動，從檔案安裝示範插件、按「重新啟動」、確認出現並能啟用。截圖確認視窗和排隊中的樣子，存到 `artifacts/looks/`。
- [ ] **Step 7: Commit**，訊息：`feat: 插件畫面可以從檔案安裝插件`
