# 可安裝插件的小視窗：實作計畫

用 `superpowers:executing-plans` 在主對話一個任務一個任務做，每個任務先寫會失敗的測試。

**目標：** 「插件」畫面按「查看可安裝插件」，跳出左右兩欄的小視窗，裝之前就看得到通知的樣子和要準備的東西。

**做法：** 每個插件的介紹寫在插件 repo 的 `preview.json`，發布指令放進簽過章的插件索引，主程式讀出來顯示。小視窗是新的 `PluginStoreDialog`，下載和安裝沿用現有的 `PluginUpdates`、`OfferLook`。

**技術：** .NET 10、Avalonia 12、CommunityToolkit.Mvvm、xUnit v3。不加新套件，DeskKit 不改。

**設計：** `docs/superpowers/specs/2026-12-31-plugin-store-window-design.md`（下面叫「設計」）

兩個 repo（`desk-notifier`、`desk-notifier-plugins`）都在 `feature/plugin-store-window`，從 `main` 開。不推送、不發布。

## 全部任務都要守的

- 上限：範例 1 到 3 則，標題 100 字、內文 200 字。要準備的 0 到 4 項，每項 100 字。
- 畫面上的字照設計一字不差。不寫 Windows。
- 介紹只當純文字，不解析 Markdown、HTML 和網址。
- `format` 維持 1，插件的版本不變。
- 公開的 repo 不寫公司、帳號、本機路徑。範例的人名、專案是假的，email 用 `example.com`。
- 三種風格、明暗都要看過。只用鍵盤做得到滑鼠做得到的事。

## 容易出錯的情況

每一條都有測試，寫在後面括號的任務裡。

1. 看到一半往下捲，再換另一個插件，右邊停在捲到一半的位置，看不到名稱和「安裝」（任務 4）。
2. 名稱、說明、範例都寫到最長，「安裝」被擠到看不見（任務 4）。
3. 小視窗開著時抓到新的插件索引，選到的插件不見了（任務 4）。
4. 接連按好幾個插件的「安裝」，後面的沒有反應或漏掉（任務 4）。
5. 下載到一半關掉小視窗，再打開看不到進度，或下載停了（任務 5）。

## 任務

### Task 1：插件索引多讀兩個欄位

**檔案：**
- 新增：`src/DeskNotifier.Core/Updates/PluginPreview.cs`
- 修改：`src/DeskNotifier.Core/Updates/PluginIndex.cs`
- 測試：`tests/DeskNotifier.Core.Tests/PluginIndexTests.cs`

**介面（後面的任務會用到）：**

```csharp
public sealed record PluginSample(string Title, string Body);

public sealed record PluginPreview(IReadOnlyList<PluginSample> Samples, IReadOnlyList<string> Setup)
{
    public static PluginPreview Empty { get; }
    public const int MaxSamples = 3, MaxSetup = 4, MaxTitleLength = 100, MaxBodyLength = 200, MaxSetupLength = 100;
    internal static PluginPreview Read(JsonElement plugin);   // 寬鬆：看不懂的略過，不丟例外
}

// IndexedPlugin 加一個有預設值的屬性，不改建構式的參數
public PluginPreview Preview { get; init; } = PluginPreview.Empty;
```

- [ ] **步驟 1：寫測試**
  - `Read_ReturnsTheSamplesAndSetup`：`samples` 兩則、`setup` 兩項，照順序讀出來。
  - `Read_CleansAndLimitsThePreview`：標題 101 字、內文 201 字、要準備 101 字都截斷到上限。4 則範例只留前 3 則，5 項要準備的只留前 4 項。標題夾著換行和 U+202E 時拿掉。
  - `Read_KeepsThePlugin_WhenThePreviewIsNotRight`（Theory）：`samples` 是文字、`samples` 裡有數字、`title` 是數字、`title` 整理完是空的、`body` 沒寫、`setup` 是物件、`setup` 裡有數字、兩個欄位都沒有。插件都還在，名稱和版本不變，看不懂的那一則或那一項不見，其他的留著。`body` 沒寫的那一則留著，內文是空的。
- [ ] **步驟 2：確認失敗。** `dotnet test --project tests/DeskNotifier.Core.Tests -- --filter-class "*PluginIndexTests"`，預期編譯失敗，沒有 `Preview`。
- [ ] **步驟 3：實作。** 文字都經過 `DisplayText.Clean`。全部看不懂時回傳 `Empty` 同一個物件，`IndexedPlugin` 才比得出相等。
- [ ] **步驟 4：確認通過**，同一個指令。
- [ ] **步驟 5：commit** `feat: 插件索引可以放通知的範例和要準備的東西`

### Task 2：發布指令讀 preview.json

**檔案：**
- 新增：`src/DeskNotifier.Release/PreviewFile.cs`
- 修改：`src/DeskNotifier.Release/ReleaseCommands.cs`（`CollectAsync`、`Entry`、`Verify`）
- 測試：`tests/DeskNotifier.Core.Tests/ReleaseCommandsTests.cs`

**介面：**

```csharp
internal static class PreviewFile
{
    public const string FileName = "preview.json";
    /// <exception cref="InvalidOperationException">沒有這個檔、看不懂或超過上限，訊息可以直接給維護者看。</exception>
    public static PluginPreview Read(string projectFolder);
}
```

- [ ] **步驟 1：寫測試。** `AddPlugin` 多一個參數 `preview`，預設寫一份對的，現有的測試才不用改。
  - `Release_PutsThePreviewIntoTheIndex`：索引裡的 `Preview` 和檔案一樣。
  - `SameVersion_TakesTheNewPreview_ButKeepsThePublishedFile`：版本沒變，介紹換成插件 repo 現在的，插件檔的 bytes、說明和 `notes` 都還是上次發布的。
  - `PreviewThatIsNotRight_StopsTheRelease`（Theory）：沒有檔案、不是 JSON、多了不認得的欄位、沒有 `setup`、0 則範例、4 則範例、5 項要準備的、標題空白、標題 101 字、內文 201 字、有 U+202E。訊息裡有 `preview.json` 的路徑，`Output` 沒有產生。
- [ ] **步驟 2：確認失敗。** `dotnet test --project tests/DeskNotifier.Core.Tests -- --filter-class "*.ReleaseCommandsTests"`，預期新的三個失敗。
- [ ] **步驟 3：實作。** 用 `JsonSerializer`，`UnmappedMemberHandling = Disallow`。`DisplayText.Clean` 之後和原文不同就停下來，才不會發布出去被截斷。兩個欄位空的就不寫進索引。`Verify` 多比對一次讀回來的介紹。
- [ ] **步驟 4：確認通過**，同一個指令。
- [ ] **步驟 5：commit** `feat: 發布插件時放進通知的範例和要準備的東西`

### Task 3：五個插件的介紹（desk-notifier-plugins）

**檔案：**
- 新增：`src/{GitHub,GitLab,Jira,Mail2000,Mattermost}/preview.json`，內容照設計第 3 節的表
- 新增：`tests/Shared/PreviewSamples.cs`
- 修改：`tests/Shared/ProjectVersion.cs`（找 repo 根目錄的方法改成 `internal`，兩個檔共用）
- 測試：每個插件的 `NotificationFactoryTests.cs`（Mail2000 是 `MailNotificationsTests.cs`）

**介面：**

```csharp
internal static class PreviewSamples
{
    /// 範例的標題和內文，清單那一行的樣子：內文的換行換成空白
    public static IReadOnlyList<(string Title, string Body)> Of(string project);
    public static (string Title, string Body) LineOf(NotificationItem item);
}
```

- [ ] **步驟 1：寫測試。** 每個插件一個 `PreviewSamples_LookLikeRealNotifications`：用插件真正產生通知的程式做出設計那幾則，`LineOf` 要等於 `PreviewSamples.Of("…")`。GitHub 從 `GitHubPoller` 加 `FakeGitHub` 開始，因為標題在 `Classifier` 組，不在 `NotificationFactory`。
- [ ] **步驟 2：確認失敗。** 每個專案 `dotnet test --project tests/X.Tests -- --filter-method "*PreviewSamples_LookLikeRealNotifications"`，預期找不到 `preview.json`。
- [ ] **步驟 3：寫五個 `preview.json`。** 真正的通知和設計的表不一樣時，以真正的通知為準，並改設計的表。
- [ ] **步驟 4：確認通過**，跑 `dotnet test --solution DeskNotifier.Plugins.slnx`。
- [ ] **步驟 5：打包一個插件，確認插件檔裡沒有 `preview.json`。**
- [ ] **步驟 6：commit** `feat: 五個插件加上通知的範例和要準備的東西`

### Task 4：小視窗

**檔案：**
- 新增：`src/DeskNotifier.App/ViewModels/PluginStoreViewModel.cs`、`src/DeskNotifier.App/Views/PluginStoreDialog.axaml`、`.axaml.cs`
- 修改：`ViewModels/AvailablePluginViewModel.cs`、`ViewModels/PluginsViewModel.cs`、`ViewModels/PluginItemViewModel.cs`、`Views/PluginsView.axaml`、`.axaml.cs`、`App.axaml`、`Views/MainWindow.axaml`
- 測試：新增 `tests/DeskNotifier.App.Plugins.Tests/PluginsViewTests.Store.cs`

**介面：**

```csharp
public sealed partial class PluginStoreViewModel : ObservableObject, IDisposable
{
    internal PluginStoreViewModel(PluginsViewModel page, PluginUpdates updates);
    public PluginsViewModel Page { get; }                         // 下面那一條用 Page.PendingInstalls
    public ObservableCollection<AvailablePluginViewModel> Items { get; }
    public AvailablePluginViewModel? Selected { get; }
    public string? Message { get; }                               // 「讀取中…」「讀不到可安裝的插件：…」，有插件時是 null
    public bool CanRetry { get; }
    public IAsyncRelayCommand RetryCommand { get; }
    internal event Action? CloseRequested;
    internal void RequestClose();
    internal void Refresh(IReadOnlyList<PluginOffer> offers);     // 「插件」畫面 Refresh 時一起呼叫
}

// AvailablePluginViewModel：左邊一列和右邊的內容共用一個
internal AvailablePluginViewModel(PluginStoreViewModel store, IndexedPlugin latest);
public bool IsSelected { get; set; }
public string? StatusLabel { get; }                               // 已安裝、重新啟動後裝好、重新啟動後移除，還沒裝是 null
public IReadOnlyList<PluginSample> Samples { get; }
public IReadOnlyList<string> Setup { get; }
internal void Show(IndexedPlugin latest, PluginItemViewModel? row, PluginOffer? offer);

// PluginsViewModel
public PluginStoreViewModel OpenStore();                          // 關掉時由小視窗 Dispose

// PluginItemViewModel
internal bool IsRemoving { get; }
```

`row` 是「已安裝」裡同一個識別碼的第一列，決定狀態的順序：`Install` 有值是排好了，`IsRemoving` 或 `Removal` 是排定移除，其他的 `row` 是已安裝，沒有 `row` 就照 `offer`。

- [ ] **步驟 1：寫測試**
  - `Store_ListsNotInstalledFirst_ThenInstalled`：發布 Zeta、示範插件（已安裝）、Alpha，左邊是 Alpha、Zeta、示範插件，示範插件下面是「已安裝」，選到 Alpha。
  - `Store_ShowsThePreview`：說明、「通知的樣子」、兩則範例、「要準備」和每一項都看得到。沒有介紹的插件，兩個標題都不顯示。
  - `Store_ShowsEachState`：設計第 2 節那張表的每一列，看右上角的按鈕、提示文字和說明下面的字。
  - `Store_InstallsSeveral_WithoutClosing`：連按兩個插件的「安裝」，兩個都變成「重新啟動後裝好」，順序不變，小視窗還開著。
  - `Store_ShowsLoading_ThenWhyItFailed_ThenRetries`：沒有插件索引時打開，依序看到「讀取中…」「讀不到可安裝的插件：GitHub 回應錯誤（503）」「再試一次」，成功後列出插件。
  - `Store_ChecksAtOnce_WithoutAnIndex`：剛檢查失敗不到 10 分鐘，打開小視窗還是馬上再抓。
  - `Store_StartsAtTheTop_ForEachPlugin`：捲到最下面再換插件，右邊的捲動位置是 0。
  - `Store_LongTexts_KeepTheButtonInView`：全部寫到最長，「安裝」整顆在視窗裡，左右沒有捲軸。
  - `Store_KeepsTheSelection_WhenANewIndexArrives`：選到的還在就留著、內容換新的。拿掉了就選第一個。新的排在最後面。
  - `Store_Looks_AreReadable_InEveryAppearance`：三種風格和明暗各存一張圖，文字沒有被切掉。
- [ ] **步驟 2：確認失敗。** `dotnet test --project tests/DeskNotifier.App.Plugins.Tests -- --filter-method "*.Store_*"`，預期編譯失敗。
- [ ] **步驟 3：把 `Border.icon`、`RadioButton.plugin`、`Border.notice` 的樣式搬到 `App.axaml`。** 跑同一個專案的全部測試，畫面不能變。
- [ ] **步驟 4：實作 ViewModel 和小視窗。** 寬 720、高 500、`CanResize="False"`、標題「可安裝插件」。要準備的用 DeskKit 的 `ItemsControl.points`。「插件」畫面先加上「查看可安裝插件」（`x:Name="BrowseButton"`），「可以安裝」下一個任務才拿掉。
- [ ] **步驟 5：確認通過**，跑整個 `DeskNotifier.App.Plugins.Tests`，打開 `artifacts/looks/store-*.png` 看過。
- [ ] **步驟 6：commit** `feat: 「查看可安裝插件」的小視窗，裝之前看得到通知的樣子`

### Task 5：「插件」畫面和關掉小視窗

**檔案：**
- 修改：`Views/PluginsView.axaml`、`.axaml.cs`、`ViewModels/PluginsViewModel.cs`、`PluginsViewModel.Actions.cs`、`PluginItemViewModel.cs`、`Views/PluginStoreDialog.axaml.cs`、`src/DeskNotifier.Core/Updates` 裡提到「可以安裝」的註解
- 測試：`PluginsViewTests.Store.cs`、`PluginsViewTests.Updates.cs`

**介面：** `PluginsViewModel.CloseStore()`（`internal void`），小視窗沒開時不做任何事。

- [ ] **步驟 1：寫測試**
  - `Page_HasNoAvailableList_ButABrowseButton`：發布 Alpha，左欄沒有「可以安裝」和 Alpha。三顆按鈕由上到下是「查看可安裝插件」「從檔案安裝…」「檢查更新」。
  - `EmptyPage_OffersToBrowse`：一個都沒裝時有「還沒有插件」，「查看可安裝插件」是主按鈕。只用鍵盤裝好一個，關掉小視窗，左欄選到新的那一列。
  - `Store_KeepsUnsavedChanges`：改到一半裝一個插件，關掉之後改的字還在，右欄還是原本的插件。
  - `Store_Restart_ClosesFirst_ThenAsksAboutUnsavedChanges`：按下面的「重新啟動」，小視窗關掉，「插件」畫面問要不要放棄修改。沒有修改時直接重新啟動。
  - `Store_Closes`（Theory）：Esc、「更新主程式」（換到「版本」區塊）、點一則通知、點「需要重新登入」的通知。
  - `Store_ClosedWhileDownloading_KeepsGoing`：下載中關掉再打開，還是「下載中…」。放行之後裝好。
  - `Store_KeepsTheFocus`：打開時焦點在選到的那一列。用鍵盤按「安裝」之後回到那一列。按 Esc 之後回到「查看可安裝插件」。
- [ ] **步驟 2：確認失敗。** `dotnet test --project tests/DeskNotifier.App.Plugins.Tests -- --filter-method "*.Store_*" "*Page_*"`，預期新的失敗。
- [ ] **步驟 3：實作。** `CloseStore` 在三個地方呼叫：`IsPageShown` 變成 false、`SelectConnection`、`ShowHostUpdate`。拿掉 `Available`、`HasAvailable`、`HasInstalled`、`PluginItemViewModel.Offer`。
- [ ] **步驟 4：改掉設計「測試」列出的舊測試**：移到小視窗測，操作不存在的刪掉。
- [ ] **步驟 5：確認通過**，跑整個 `DeskNotifier.App.Plugins.Tests` 和 `DeskNotifier.App.Tests`。
- [ ] **步驟 6：commit** `feat: 「插件」畫面改用小視窗安裝，左欄只列已安裝的`

### Task 6：收尾

- [ ] 設計「一起改的文件」列的每一份。`docs/writing-plugins.md` 寫清楚 `preview.json` 的格式和上限。
- [ ] `Directory.Build.props` 的 `<Version>` 改成 1.7.0，`CHANGELOG.md` 加一段。
- [ ] 新增 `docs/plugin-store-window-acceptance.md`：使用者怎麼自己測。
- [ ] 真的視窗看過三種風格的淺色和深色。重拍 `docs/images/plugins.png`，新增 `docs/images/plugin-store.png`。
- [ ] 兩個 repo 全部測試、`dotnet run --project src/DeskNotifier.Release -- check`。用測試金鑰和假的 Releases 跑過一次發布的流程，不上傳。
- [ ] 重看整個分支的改動一次。
- [ ] commit `docs: 可安裝插件的小視窗`、`chore: 1.7.0`
