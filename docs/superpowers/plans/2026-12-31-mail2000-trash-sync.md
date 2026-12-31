# 刪除通知時把信移到 Mail2000 資源回收筒：實作計畫

用 `superpowers:executing-plans` 在主對話一個任務一個任務做，每個任務先寫會失敗的測試。

**目標：** 在 Desk Notifier 刪除或復原 Mail2000 的通知時，信跟著移到資源回收筒，或移回原本的資料夾。

**做法：** 主程式把「移到回收桶、移回收件夾」告訴插件，走和已讀同步一樣的路。Mail2000 插件先複製、在目的地用 Message-ID 找到，才刪原本那封，每一步之前都先存進 checkpoint。

**技術：** .NET 10、MailKit 5.2.1、xUnit v3。不加新套件，DeskKit 不改。

**設計：** `docs/superpowers/specs/2026-12-31-mail2000-trash-sync-design.md`

兩個 repo 都在 `feature/mail2000-trash-sync`，從 `feature/plugin-store-window` 開。不推送、不發布。

## 全部任務都要守的

- 沒有在目的地找到同一封，絕對不刪原本那封。
- 開關 `syncTrash` 預設關閉。關著時，不送任何會改信箱的指令。
- log 只寫資料夾名稱和幾封，不寫主旨、寄件人。checkpoint 只放資料夾、編號和 Message-ID 的雜湊。
- 舊的 checkpoint（沒有新欄位）照樣讀得懂，`v` 維持 1。
- 參數：`Checkpoint.MaxMoved` 300、`MailMover.BatchSize` 50、`MailMover.MaxTries` 5。

## 容易出錯的情況

每一條都有測試，寫在後面括號的任務裡。

1. 搬到一半斷線，存檔沒跟上，下一輪把回收桶裡的通知當成「來源刪掉了」永久刪除（任務 2、4）。
2. 搬回來的信編號比較新，被當成新信又跳一次通知（任務 5）。
3. 刪了又馬上復原，或復原之後再刪（任務 4、5）。
4. 主機回報複製成功，其實沒有複製（任務 3、4）。
5. 某一封一直讓主機斷線，從此查不到新信（任務 4）。

## 任務

### Task 1：主程式告訴插件「移到回收桶、移回來」

**檔案：**
- 新增：`src/DeskNotifier.PluginSdk/TrashChange.cs`
- 改名：`ReadSyncQueue.cs` → `ChangeQueue.cs`，`ReadChangeChannel.cs` → `ChangeChannel.cs`，兩種變動共用
- 修改：`IPluginContext`、`NotificationCenter.cs`、`NotificationCenter.List.cs`、`PluginContext`、`PluginEntry`、`PluginManager`、`PluginManager.Connections`、`RemotePlugin.Connection`、`Messages.cs`、`HostContext`、`HostSession`、`RecordingContext`
- 測試：`NotificationCenterTests.TrashSync.cs`（新），和已讀同步現有的測試檔

**介面：**

```csharp
public sealed record TrashChange(string ItemId, bool IsTrashed);
// IPluginContext，預設是已經結束的空通道
ChannelReader<TrashChange> TrashChanges { get; }
// NotificationCenter
public event Action<string, IReadOnlyList<TrashChange>>? TrashChangedHere;
public sealed class ChangeQueue<T>(Func<T, string> itemIdOf) where T : class;      // Add、Attach、Detach、Clear、Pending
public static class ChangeChannel { public const int Capacity = 1000; public static Channel<T> Create<T>(); }
// PluginEntry
internal ChangeQueue<TrashChange> TrashSync { get; }
public sealed record TrashChangesRequest(long RunId, IReadOnlyList<TrashChange> Changes) : MainMessage;   // "trash-changes"
// RecordingContext
public void AddTrashChange(TrashChange change);
```

- [ ] 測試：刪一則、勾選好幾則、復原、移回收件夾都發事件，只帶真的有移的。滿 30 天、超過上限、永久刪除、插件說來源刪掉了都不發。送得到那一組連線的插件，停用中的不留，沒連上時留著、連上再送。從主程式到插件執行程式整條路走得通。
- [ ] 確認失敗、實作、確認通過、commit。

### Task 2：定時查詢的插件收得到

**檔案：** `PollingNotifierPlugin.cs`、`PollRequest.cs`，測試 `PollingNotifierPluginTests.cs`

**介面：**

```csharp
protected virtual Task<string> SyncTrashAsync(PollRequest request, IReadOnlyList<TrashChange> changes, CancellationToken ct);
public void SaveCheckpoint(string checkpoint);   // PollRequest
```

- [ ] 測試：兩輪之間送來就呼叫，查詢的時間不變。同一批先已讀再搬移。`SaveCheckpoint` 之後丟例外，下一輪拿到的是最後存的那一份。測試連線時存檔沒有作用。舊的主程式沒有通道時照常查詢。
- [ ] 確認失敗、實作、確認通過、commit。

### Task 3：信箱主機的動作（desk-notifier-plugins）

**檔案：** `Imap/IMailServer.cs`、`Imap/ImapMailServer.cs`、`Rules/FolderSelection.cs`，測試 `ImapMailServerTests.cs`、`FolderSelectionTests.cs`、`FakeMailServer.cs`

**介面：**

```csharp
// 還在、沒有刪除記號的信，UID 對 Message-ID 的雜湊，沒有 Message-ID 是 null。資料夾打不開或重建過回傳 null
Task<IReadOnlyDictionary<uint, string?>?> IdentifyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct);
// 位置之後的信，用法同上，用來找剛複製過去的
Task<IReadOnlyDictionary<uint, string?>?> IdentifySinceAsync(string folder, FolderPosition since, CancellationToken ct);
// 只代表主機沒有拒絕，有沒有真的複製要用 IdentifySinceAsync 確認
Task<bool> CopyAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, string target, CancellationToken ct);
// beforeClearing：主機要暫時拿掉哪幾封別的信的刪除記號，拿掉之前先告訴呼叫的人
Task<bool> DeleteAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, Action<IReadOnlyList<uint>> beforeClearing, CancellationToken ct);
Task MarkDeletedAsync(string folder, uint uidValidity, IReadOnlyCollection<uint> uids, CancellationToken ct);
// FolderSelection
public static MailFolder? Trash(IReadOnlyList<MailFolder> all);
```

- [ ] 測試（用 `FakeImapServer` 走真的 MailKit）：每個動作送出的指令和信箱最後的樣子。別的信標成刪除的不受影響。資料夾重建過、打不開、主機拒絕。斷線往上丟。
- [ ] 確認失敗、實作、確認通過、commit。

### Task 4：搬信

**檔案：** 新增 `src/Mail2000/MailMover.cs`，修改 `Checkpoint.cs`，測試 `MailMoverTests.cs`、`CheckpointTests.cs`

**介面：**

```csharp
/// Mail：通知的識別碼。At：現在在哪裡。Leftover：已經複製好、還沒刪的原本那封。Since：複製之前目的地的位置
internal sealed record MailMove(TrackedMail Mail, TrackedMail At, bool WantsTrash, TrackedMail? Leftover = null, FolderPosition? Since = null, int Tries = 0);
internal sealed record ClearedMarks(string Folder, uint UidValidity, IReadOnlyList<uint> Uids);
// Checkpoint 多兩個 init 屬性，預設是空的
public IReadOnlyList<MailMove> Moves { get; init; }
public ClearedMarks? Cleared { get; init; }
public TrackedMail LocationOf(TrackedMail mail);

internal sealed class MailMover(IMailServer server, Action<Checkpoint> save, Action<string> log)
{
    public static Checkpoint Want(Checkpoint checkpoint, IReadOnlyList<TrashChange> changes);
    public Task<Checkpoint> ResumeAsync(Checkpoint checkpoint, CancellationToken ct);
}
```

- [ ] 測試：設計「測試」列的每一條。每個方法各自在執行前、執行後斷線，再接著做，信至少有一份，最後在對的地方。
- [ ] 確認失敗、實作、確認通過、commit。

### Task 5：查信和已讀跟著信走

**檔案：** `Mail2000Plugin.cs`、`MailPoller.cs`、`ReadSync.cs`，測試 `Mail2000PluginTests.cs`、`MailPollerTests.cs`

- [ ] 開關欄位 `syncTrash`，文字照設計第 1 節。
- [ ] 測試：從插件收到變動開始，到信移過去、下一輪回收桶裡的通知還在、復原、不重複跳通知、復原後已讀兩個方向都同步。開關關著不動。連線斷了重新登入一次。
- [ ] 確認失敗、實作、確認通過、commit。

### Task 6：收尾

- [ ] 設計「一起改的文件」每一份，主程式 1.8.0、Mail2000 1.3.0。
- [ ] 兩個 repo 全部測試、`check`。
- [ ] 試用版：真的主視窗加記憶體裡的假信箱，看得到信在哪個資料夾。
- [ ] 重看整個分支的改動一次。
