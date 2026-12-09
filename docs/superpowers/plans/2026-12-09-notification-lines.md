# 通知內文換行實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 通知內文最多保留 2 行：Windows 系統通知和閱讀畫面標頭分兩行，清單維持一行。

**Architecture:** deskkit 的 `DisplayText` 加一個指定最多行數的 `Clean`，系統通知和主程式存內文時改用它。畫面上清單、螢幕報讀、搜尋用換行換成空白的版本，閱讀畫面標頭最多兩行。

**Tech Stack:** .NET 10、xUnit v3、Avalonia 12 headless。

**Spec:** `docs/superpowers/specs/2026-12-09-notification-lines-design.md`

## Global Constraints

- 分支：deskkit 和 desk-notifier 都在 `feature/notification-lines`（從 `feature/plugin-sandbox` 切出）。
- `dotnet test` 要在各自的 repo 資料夾裡跑。
- deskkit 裡任何地方（測試也是）不能提到產品名稱。
- 註解用繁體中文，只寫為什麼、反直覺的處理、陷阱。
- 版本：desk-notifier 0.6.1。

## Review Focus

1. 內文全是空白行或看不見的字元：結果是空字串，系統通知照樣跳（Windows 顯示程式名稱）。
2. 第一行就超過長度：截斷加「…」，沒有第二行。
3. 很長的內文（例如 50,000 字、上萬個空行）：只從頭看過一次，不會變慢。
4. 改變文字方向的字元放在第二行開頭：照樣拿掉。
5. 舊通知（內文已經是一行）：顯示和以前一樣。

---

### Task 1: deskkit 整理文字可以保留換行

**Files:**
- Modify: `deskkit/src/DeskKit.Core/Text/DisplayText.cs`
- Test: `deskkit/tests/DeskKit.Core.Tests/DisplayTextTests.cs`

**Interfaces:**
- Produces: `public static string DisplayText.Clean(string text, int maxLength, int maxLines)`。`maxLines` 小於 1 丟 `ArgumentOutOfRangeException`。換行一律是 `\n`。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Theory]
[InlineData("主旨\n\n尊督賈闔\r\n：$/$/$/8888", "主旨\n尊督賈闔 ：$/$/$/8888")]
[InlineData("第一行\n第二行\n第三行", "第一行\n第二行 第三行")]
[InlineData("\n 　\n  a  \n​\n b \n", "a\nb")]
[InlineData("a‮b\u0007\n⁦c", "ab\nc")]
public void CleanLines_KeepsTheFirstBreak_AndJoinsTheRest(string text, string expected) =>
    Assert.Equal(expected, DisplayText.Clean(text, 100, 2));

[Theory]
[InlineData("a\rb")] [InlineData("a\nb")] [InlineData("a\r\nb")] [InlineData("a\u0085b")] [InlineData("a b")] [InlineData("a b")]
public void CleanLines_EveryLineBreak_Counts(string text) => Assert.Equal("a\nb", DisplayText.Clean(text, 100, 2));

[Theory]
[InlineData("a\tb")] [InlineData("a\vb")] [InlineData("a\fb")]
public void CleanLines_TabsAndOtherSpaces_StaySpaces(string text) => Assert.Equal("a b", DisplayText.Clean(text, 100, 2));

[Theory]
[InlineData("ab\ncd", 5, "ab\ncd")]
[InlineData("ab\ncde", 5, "ab\nc…")]
[InlineData("abcdef\ngh", 4, "abc…")]
[InlineData("ab\ncd", 3, "ab")]
public void CleanLines_TheBreakCountsInTheLength(string text, int maxLength, string expected) =>
    Assert.Equal(expected, DisplayText.Clean(text, maxLength, 2));

[Fact]
public void CleanLines_OneLine_IsTheSameAsBefore() — 幾個含換行、空白、危險字元、超長的字串，Clean(x, n, 1) == Clean(x, n)

[Fact]
public void CleanLines_LongText_StaysWithinTheLength() — 50,000 個空行接 "a\n" + 5,000 個字，Clean(x, 1000, 2) 長度 <= 1000、開頭是 "a\n"

[Fact]
public void CleanLines_NoLines_Throws() — Clean("a", 10, 0) 丟 ArgumentOutOfRangeException
```

- [ ] **Step 2: 跑測試確認失敗**

Run: `cd deskkit && dotnet test --project tests/DeskKit.Core.Tests --filter "FullyQualifiedName~DisplayTextTests"`
Expected: 編譯失敗，沒有三個參數的 `Clean`

- [ ] **Step 3: 實作**

原本 `Clean(string, int)` 的本體搬成 `private static string CleanLine(ReadOnlySpan<char> text, int maxLength)`，兩個公開的 `Clean` 都用它。多行的版本：從頭找換行，每段用 `CleanLine` 整理，空的跳過，放滿「最多行數 - 1」行之後，剩下的整段用 `CleanLine` 接成最後一行。每一行能用的長度是「maxLength - 已經有的長度 - 換行」，小於 1 就停。用 span 切，不複製剩下的文字。

- [ ] **Step 4: 跑測試確認通過**（同 Step 2 指令，全部通過）

- [ ] **Step 5: Commit**（deskkit：`DisplayText.cs`、`DisplayTextTests.cs`）

### Task 2: deskkit 系統通知內文最多 2 行

**Files:**
- Modify: `deskkit/src/DeskKit.UI/ToastService.cs`、`deskkit/CHANGELOG.md`、`deskkit/docs/design.md`
- Test: `deskkit/tests/DeskKit.UI.Tests/ToastServiceTests.cs`

**Interfaces:**
- Consumes: `DisplayText.Clean(string, int, int)`。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact]
public Task Toast_Body_KeepsAtMostTwoLines() — Show(new Toast("1", "寄件者", "主旨\r\n\r\n第一段\n第二段"))，system.Shown 的 Body 是 "主旨\n第一段 第二段"，Title 是 "寄件者"
```

`Toast_TextIsAlwaysCleaned` 的 `"第一行\r\n第二行"` 預期改成 `"第一行\n第二行"`：規格改了，內文不再一律整理成一行。

- [ ] **Step 2: 跑測試確認失敗**

Run: `cd deskkit && dotnet test --project tests/DeskKit.UI.Tests --filter "FullyQualifiedName~ToastServiceTests"`
Expected: 兩個測試失敗，實際值是 `"主旨 第一段 第二段"`、`"第一行 第二行"`

- [ ] **Step 3: 實作** — `ToastService.Show` 的內文用 `Clean(toast.Body, MaxBody, maxLines: 2)` 整理。`Clean` 輔助方法加 `maxLines` 參數，標題照舊 1 行。`CHANGELOG.md` 的 `DisplayText`、`ToastService` 那兩行和 `docs/design.md` 第 79 行補一句可以保留換行、最多幾行。

- [ ] **Step 4: 跑測試確認通過**（同 Step 2）

- [ ] **Step 5: Commit**（deskkit：上面四個檔）

### Task 3: 主程式存內文時保留第一個換行，清單、搜尋用一行

**Files:**
- Modify: `src/DeskNotifier.Core/Notifications/NotificationCenter.cs:574`、`src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs`、`src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs:690-694`、`src/DeskNotifier.App/Views/NotificationsView.axaml:262`、`src/DeskNotifier.App/Views/ReadingView.axaml:89`
- Test: `tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs`、`tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`、`tests/DeskNotifier.App.Tests/NotificationsViewTests.Reading.cs`

**Interfaces:**
- Consumes: `DisplayText.Clean(string, int, int)`。
- Produces: `NotificationItemViewModel.BodyLine`：`Body` 的換行換成空白。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
// NotificationCenterTests
[Fact]
public void Body_KeepsTheFirstLineBreak() — Publish Mail(1) with Body = "主旨\r\n\r\n內文第一行\n內文第二行"；Inbox 那一則的 Body 和系統通知的 Body 都是 "主旨\n內文第一行 內文第二行"

// NotificationsViewTests
[Fact]
public Task List_BodyWithALineBreak_StaysOneLine() — Publish Body "主旨\n內文開頭"；清單那一列 TextBlock.preview 的 Text 是 "主旨 內文開頭"、TextLayout.TextLines.Count 是 1、項目的 AutomationProperties.Name 不含 "\n"

[Fact]
public Task Search_MatchesTheTextAsShown() — Publish Body "主旨\n內文開頭"，搜尋「主旨 內文」找得到那一則

// NotificationsViewTests.Reading
[Fact]
public Task Reading_Header_ShowsTwoLines() — Publish Body "很長的主旨…（超過視窗寬度）\n內文開頭"；閱讀畫面標頭 TextBlock.preview 的 TextLayout.TextLines.Count 是 2，第一行有截斷；SaveLook("reading-two-lines.png")
```

- [ ] **Step 2: 跑測試確認失敗**

Run: `dotnet test --project tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~NotificationCenterTests"`，`dotnet test --project tests/DeskNotifier.App.Tests --filter "FullyQualifiedName~NotificationsViewTests"`
Expected: 新的四個測試失敗

- [ ] **Step 3: 實作**
  - `NotificationCenter.Clean`：`Body = DisplayText.Clean(item.Body, 1000, maxLines: 2)`。
  - `NotificationItemViewModel`：加 `BodyLine`，`ItemName` 改用它。清單那一行綁 `BodyLine`。
  - `NotificationsViewModel.IsWanted`：內文比對換行換成空白的版本。
  - `ReadingView.axaml` 標頭第二行加 `MaxLines="2"`。

- [ ] **Step 4: 跑測試確認通過**（同 Step 2），看 `artifacts/looks/reading-two-lines.png`

- [ ] **Step 5: Commit**（desk-notifier：上面的程式和測試檔）

### Task 4: 文件和版本號

**Files:**
- Modify: `docs/superpowers/specs/2026-12-07-message-content-design.md:201,205`、`docs/writing-plugins.md:408` 附近、`src/DeskNotifier.PluginSdk/NotificationItem.cs:25`、`Directory.Build.props:13`、`CHANGELOG.md`

- [ ] **Step 1:** 閱讀畫面設計標頭第二行改成「最多兩行，各自太長用「…」截掉」，Mattermost 那句跟著改。沒有內文的通知那句一起改。
- [ ] **Step 2:** 插件撰寫指南和 `NotificationItem` 的 `Body` 說明：可以放一個換行，系統通知和閱讀畫面分兩行，清單接成一行，更多換行接到第二行。
- [ ] **Step 3:** 版本 0.6.1。`CHANGELOG.md` 加 `## 0.6.1 - 2026-12-09`：系統通知和閱讀畫面的內文可以分兩行，例如 Mail2000 的主旨和信件內文開頭。
- [ ] **Step 4:** 跑兩個 repo 的全部測試。Expected: 0 失敗。
- [ ] **Step 5: Commit**（desk-notifier：上面五個檔，加這份設計和計畫）
