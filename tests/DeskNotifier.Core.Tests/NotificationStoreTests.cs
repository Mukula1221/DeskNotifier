using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class NotificationStoreTests : IDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly DateTimeOffset Start = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly MemorySecretStore _secrets = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly Background _background = new();
    private readonly HeldWrite _held = new();

    public void Dispose()
    {
        // 測試失敗時，停在一半的寫檔才不會等到 Patience 用完
        _held.Release();
        WhenNobodyHoldsTheFile(() =>
        {
            _folder.Delete(recursive: true);
            return true;
        });
    }

    private string FilePath => Path.Combine(_folder.FullName, "notifications.dat");

    private string BrokenPath => Path.Combine(_folder.FullName, "notifications.broken.dat");

    // 每呼叫一次就是重開一次程式。背景存檔要等 _background.Run() 才做，_held.Hold() 之後的下一次寫檔會停在一半
    private NotificationStore Open() => new(FilePath, _secrets, _time, _background.Add, _held.Write);

    // 防毒軟體還在掃剛寫好的檔案時，不能改名也不能刪，會丟例外。等掃完再做一次
    internal static T WhenNobodyHoldsTheFile<T>(Func<T> act)
    {
        var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        while (true)
        {
            try
            {
                return act();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < giveUp)
            {
                Thread.Sleep(20);
            }
        }
    }

    // 給不是在測存檔的測試：背景存檔當場在呼叫的執行緒上做完，改變返回時檔案已經寫好
    // 測試結束刪掉資料夾之後，也不會有晚到的背景寫檔把資料夾建回來
    internal static void RunNow(Action work) => work();

    private static NotificationItem Mail(string id, TimeSpan holdFor = default, bool isCatchUp = false) => new(
        id, $"寄件人 {id}", $"主旨 {id}", Start, new Uri($"https://mail.example.com/?id={Uri.EscapeDataString(id)}"), new NotificationKind("封", "新信"), isCatchUp)
    {
        HoldFor = holdFor,
    };

    private static NotificationItem Mail(int number) => Mail($"{number}");

    private static void RemoveAll(NotificationStore store)
    {
        foreach (var item in store.Items) store.Remove(item.ConnectionId, item.Item.Id);
    }

    private static IEnumerable<string> Ids(NotificationStore store) => store.Items.Select(i => i.Item.Id);

    // 剛收到、還沒讀的那一則，在收件夾裡
    private static StoredItem Inbox(string connectionId, NotificationItem item, DateTimeOffset receivedAt, DateTimeOffset? visibleAt = null) =>
        new(connectionId, item, visibleAt ?? receivedAt, IsRead: false, InboxSince: receivedAt, TrashedAt: null);

    [Fact]
    public void FirstStart_IsEmpty()
    {
        var store = Open();

        Assert.Empty(store.Items);
        Assert.False(store.WasBroken);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Items_AreKept_AfterRestart()
    {
        // 每個欄位都不是預設值，少存一個就會不一樣
        var item = new NotificationItem(
            "mail-1", "小明 😀", "測試\n\"環境\" <好了>", new DateTimeOffset(2026, 12, 3, 9, 59, 58, TimeSpan.FromHours(8)),
            new Uri("https://mail.example.com/信件?a=1#b"), new NotificationKind("封", "新信"), IsCatchUp: true)
        {
            HoldFor = TimeSpan.FromSeconds(3),
        };
        var store = Open();
        Assert.True(store.Add("mail", item));
        _time.Advance(TimeSpan.FromHours(1));
        Assert.True(store.Add("chat", Mail("chat-1")));

        _time.Advance(TimeSpan.FromHours(1));
        var again = Open();

        Assert.False(again.WasBroken);
        Assert.Equal([Inbox("chat", Mail("chat-1"), Start.AddHours(1)), Inbox("mail", item, Start)], again.Items);
        Assert.True(item.Time.EqualsExact(again.Items[1].Item.Time));
    }

    [Fact]
    public void SameItem_IsAddedOnce()
    {
        var store = Open();

        Assert.True(store.Add("mail", Mail("1")));
        Assert.False(store.Add("mail", Mail("1") with { Title = "改過的標題" }));

        Assert.Equal([Inbox("mail", Mail("1"), Start)], store.Items);
    }

    [Fact]
    public void SeenItem_IsNotAddedAgain_AfterRestart()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        Assert.True(store.Remove("mail", "1"));
        _background.Run();

        var again = Open();

        Assert.Empty(again.Items);
        Assert.False(again.Add("mail", Mail("1")));
        Assert.Empty(again.Items);
    }

    [Fact]
    public void AllSeenItems_AreNotAddedAgain_AfterRestart()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("chat", Mail("2"));
        RemoveAll(store);
        Assert.Empty(store.Items);
        _background.Run();

        var again = Open();

        Assert.Empty(again.Items);
        Assert.False(again.Add("mail", Mail("1")));
        Assert.False(again.Add("chat", Mail("2")));
    }

    [Fact]
    public void SameIdFromAnotherConnection_IsDifferent()
    {
        var store = Open();

        Assert.True(store.Add("mail", Mail("1")));
        Assert.True(store.Add("mail2", Mail("1")));
        Assert.True(store.Remove("mail", "1"));

        Assert.Equal("mail2", Assert.Single(store.Items).ConnectionId);
        Assert.False(store.Add("mail", Mail("1")));
    }

    [Fact]
    public void Remove_OfAnUnknownItem_DoesNothing()
    {
        var store = Open();
        store.Add("mail", Mail("1"));

        Assert.False(store.Remove("mail", "2"));
        Assert.False(store.Remove("chat", "1"));
        Assert.False(store.Remove("mail", ""));

        Assert.Single(store.Items);
    }

    [Fact]
    public void HasReceived_FollowsTheSameRulesAsAdd()
    {
        var store = Open();
        var longId = new string('長', 300);
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.Add("mail", Mail(longId));
        store.MoveToTrash("mail", "1");
        store.Remove("mail", "2");

        Assert.True(store.HasReceived("mail", "1"));
        Assert.True(store.HasReceived("mail", "2"));
        Assert.True(store.HasReceived("mail", longId));
        Assert.False(store.HasReceived("mail", "3"));
        Assert.False(store.HasReceived("chat", "1"));

        store.ForgetConnection("mail");
        Assert.False(store.HasReceived("mail", "2"));
    }

    [Fact]
    public void ForgetConnection_AllowsItsItemsAgain()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.Remove("mail", "2");
        store.Add("chat", Mail("1"));
        store.Add("chat", Mail("2"));
        store.Remove("chat", "2");

        store.ForgetConnection("mail");
        Assert.Equal("chat", Assert.Single(store.Items).ConnectionId);

        var again = Open();
        Assert.True(again.Add("mail", Mail("1")));
        Assert.True(again.Add("mail", Mail("2")));
        Assert.False(again.Add("chat", Mail("1")));
        Assert.False(again.Add("chat", Mail("2")));
    }

    [Fact]
    public void Items_AreNewestFirst_ByTheTimeTheyWereReceived()
    {
        var store = Open();

        // 內容的時間和收到的順序相反
        store.Add("mail", Mail("1") with { Time = Start.AddDays(3) });
        _time.Advance(TimeSpan.FromSeconds(1));
        store.Add("mail", Mail("2") with { Time = Start.AddDays(2) });

        // 同一個時間收到的，後來的在前面。插件送的時候舊的在前
        store.Add("mail", Mail("3") with { Time = Start.AddDays(1) });

        Assert.Equal(["3", "2", "1"], Ids(store));
        Assert.Equal(["3", "2", "1"], Ids(Open()));
    }

    // 電腦的時間太快，校正之後往回跳。後收到的還是要在前面
    [Fact]
    public void Items_StayInOrder_WhenTheClockIsSetBack()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));

        _time.AdjustTime(Start.AddHours(-8));
        store.Add("mail", Mail("3"));
        Assert.Equal(["3", "2", "1"], Ids(store));
        Assert.All(store.Items, i => Assert.Equal(Start.AddHours(-8), i.VisibleAt));

        _time.AdjustTime(Start.AddHours(-16));
        var again = Open();
        Assert.Equal(["3", "2", "1"], Ids(again));
        Assert.All(again.Items, i => Assert.Equal(Start.AddHours(-16), i.VisibleAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Items_ReceivedWhileTheClockWasAhead_ExpireLikeTheOthers(bool isRestarted)
    {
        _time.AdjustTime(Start.AddDays(20));
        var store = Open();
        store.Add("mail", Mail("ahead"));

        // 時間校正之後的 30 天
        _time.AdjustTime(Start);
        if (isRestarted) store = Open();
        store.Add("mail", Mail("new"));
        Assert.Equal(["new", "ahead"], Ids(store));
        _time.Advance(TimeSpan.FromDays(30));
        Assert.Equal(["new", "ahead"], Ids(Open()));

        _time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, Open().Items.Count);
        Assert.All(Open().Items, i => Assert.True(i.IsInTrash));
    }

    // 等待的時間從校正之後重新算，不能藏到電腦以前以為的時間
    [Fact]
    public void HeldItem_IsVisibleSoon_AfterTheClockIsSetBack()
    {
        Open().Add("chat", Mail("1", TimeSpan.FromSeconds(3)));
        _time.AdjustTime(Start.AddHours(-8));

        Assert.Equal(Start.AddHours(-8).AddSeconds(3), Assert.Single(Open().Items).VisibleAt);
    }

    [Fact]
    public void VisibleAt_StopsAtTheEndOfTime()
    {
        _time.AdjustTime(DateTimeOffset.MaxValue.AddSeconds(-1));
        var store = Open();

        Assert.True(store.Add("chat", Mail("1", TimeSpan.FromSeconds(3))));

        Assert.Equal(DateTimeOffset.MaxValue, Assert.Single(store.Items).VisibleAt);
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void Items_OlderThan30Days_MoveToTrash()
    {
        // 內容的時間不影響，看的是什麼時候收到
        var store = Open();
        store.Add("mail", Mail("old") with { Time = Start.AddDays(-365) });

        _time.Advance(TimeSpan.FromDays(30));
        Assert.Equal([false], Open().Items.Select(i => i.IsInTrash));
        store.Add("mail", Mail("day-30"));
        Assert.Equal(["day-30", "old"], Ids(store));
        Assert.All(store.Items, i => Assert.False(i.IsInTrash));

        _time.Advance(TimeSpan.FromDays(1));
        Assert.Equal([("day-30", false), ("old", true)], Open().Items.Select(i => (i.Item.Id, i.IsInTrash)));
        store.Add("mail", Mail("day-31") with { Time = Start.AddDays(-365) });
        Assert.Equal([("day-31", false), ("day-30", false), ("old", true)], store.Items.Select(i => (i.Item.Id, i.IsInTrash)));

        // 在回收桶裡，不會再加進收件夾
        Assert.False(store.Add("mail", Mail("old")));
        Assert.False(Open().Add("mail", Mail("old")));
    }

    [Fact]
    public void VisibleAt_IncludesHoldFor()
    {
        var store = Open();

        Assert.Equal(TimeSpan.Zero, Wait(Mail("none")));
        Assert.Equal(TimeSpan.FromSeconds(3), Wait(Mail("3 seconds", TimeSpan.FromSeconds(3))));
        Assert.Equal(TimeSpan.FromMinutes(1), Wait(Mail("1 minute", TimeSpan.FromMinutes(1))));
        Assert.Equal(TimeSpan.FromMinutes(1), Wait(Mail("61 seconds", TimeSpan.FromSeconds(61))));
        Assert.Equal(TimeSpan.FromMinutes(1), Wait(Mail("forever", TimeSpan.MaxValue)));
        Assert.Equal(TimeSpan.Zero, Wait(Mail("negative", TimeSpan.FromSeconds(-3))));
        Assert.Equal(TimeSpan.Zero, Wait(Mail("very negative", TimeSpan.MinValue)));
        Assert.Equal(TimeSpan.Zero, Wait(Mail("catch-up", TimeSpan.FromSeconds(3), isCatchUp: true)));

        // 重開之後不能重新等一次
        var before = store.Items;
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(before, Open().Items);

        TimeSpan Wait(NotificationItem item)
        {
            Assert.True(store.Add("chat", item));
            return store.Items.Single(i => i.Item.Id == item.Id).VisibleAt - _time.GetUtcNow();
        }
    }

    public static TheoryData<DateTimeOffset> StrangeTimes =>
    [
        DateTimeOffset.MinValue, DateTimeOffset.MaxValue,
        DateTimeOffset.MinValue.ToOffset(TimeSpan.FromHours(14)), DateTimeOffset.MaxValue.ToOffset(TimeSpan.FromHours(-14)),
    ];

    [Theory]
    [MemberData(nameof(StrangeTimes))]
    public void ItemWithAStrangeTime_IsHandledLikeAnyOther(DateTimeOffset time)
    {
        var item = Mail("1", TimeSpan.FromSeconds(3)) with { Time = time };
        var store = Open();

        Assert.True(store.Add("mail", item));
        Assert.True(store.Add("mail", Mail("2")));

        Assert.Equal(Inbox("mail", item, Start, Start.AddSeconds(3)), store.Items[1]);
        Assert.Equal(store.Items, Open().Items);
    }

    // 插件可能給任何網址，要不要打開由別的地方決定。false 的那些寫得進檔案但讀不回來，收下的話，下次啟動所有連線的清單都不見了
    [Theory]
    [InlineData("", UriKind.RelativeOrAbsolute, true)]
    [InlineData("a b", UriKind.RelativeOrAbsolute, true)]
    [InlineData("file:///c:/x", UriKind.RelativeOrAbsolute, true)]
    [InlineData(@"c:\x", UriKind.RelativeOrAbsolute, true)]
    [InlineData("javascript:alert(1)", UriKind.RelativeOrAbsolute, true)]
    [InlineData("https://chat.example.com@evil.example/", UriKind.RelativeOrAbsolute, true)]
    [InlineData("/team/1", UriKind.Relative, true)]
    [InlineData(@"\\?", UriKind.Relative, false)]
    [InlineData(@"\\#channel", UriKind.Relative, false)]
    [InlineData(@"\\server name/share", UriKind.Relative, false)]
    // .NET 的 Uri 讀這一個，丟的是 IndexOutOfRangeException
    [InlineData("\\\\\u202E", UriKind.Relative, false)]
    public void ItemWithAStrangeAddress_DoesNotBreakTheFile(string address, UriKind kind, bool isKept)
    {
        var store = Open();
        store.Add("chat", Mail("other"));
        var item = Mail("1") with { OpenUri = new Uri(address, kind) };

        if (isKept)
            Assert.True(store.Add("mail", item));
        else
            Assert.DoesNotContain(address, Assert.Throws<ArgumentException>(() => store.Add("mail", item)).ToString());

        var other = Inbox("chat", Mail("other"), Start);
        Assert.Equal(isKept ? [Inbox("mail", item, Start), other] : [other], store.Items);
        Assert.Equal(store.Items, Open().Items);

        // 沒有收下的不能算收過，插件修好之後送來的要收
        Assert.Equal(!isKept, store.Add("mail", Mail("1")));
    }

    public static TheoryData<string, Func<string, NotificationItem>> HugeParts => new()
    {
        { "Id", text => Mail("1") with { Id = text } },
        { "Title", text => Mail("1") with { Title = text } },
        { "Body", text => Mail("1") with { Body = text } },
        { "OpenUri", text => Mail("1") with { OpenUri = new Uri("https://example.com/" + text) } },
        { "Unit", text => Mail("1") with { Kind = new(text, "新信") } },
        { "Name", text => Mail("1") with { Kind = new("封", text) } },
    };

    // 文字大到寫不成 JSON 的話，收進清單之後誰都存不了
    [Theory]
    [MemberData(nameof(HugeParts))]
    public void HugeItem_IsRejected_WithoutWritingItAll(string part, Func<string, NotificationItem> create)
    {
        var store = Open();
        Assert.True(store.Add("mail", create("fits")));
        var item = create(new string('x', 5_000_000));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<ArgumentException>(() => store.Add("mail", item));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1_000_000, $"{part} 太大時用掉了 {allocated:N0} bytes 的記憶體。");
        Assert.DoesNotContain("xxx", error.ToString());
        Assert.Single(store.Items);
    }

    // 上限是寫出來的大小。中文一個字是 3 bytes
    [Theory]
    [InlineData('x', 20_000, true)]
    [InlineData('x', 20_400, false)]
    [InlineData('中', 6_600, true)]
    [InlineData('中', 6_800, false)]
    public void Item_MayTakeUpTo20KB(char letter, int length, bool isKept)
    {
        var store = Open();
        var item = Mail("1") with { Body = new string(letter, length) };

        if (isKept)
            Assert.True(store.Add("mail", item));
        else
            Assert.Throws<ArgumentException>(() => store.Add("mail", item));

        Assert.Equal(isKept ? 1 : 0, store.Items.Count);
        Assert.Equal(store.Items, Open().Items);
    }

    // 這兩種字存成 JSON 最占空間，一個 char 要 6 bytes。每個部分都是最長的，還是要收得下
    [Theory]
    [InlineData("\U0001F600")]
    [InlineData("\u0001")]
    public void LongestItem_Fits(string letter)
    {
        const string server = "https://example.com/";
        var connectionId = new string('x', 64);
        var item = new NotificationItem(
            Fill(1000), Fill(200), Fill(1000), Start.AddTicks(1).ToOffset(TimeSpan.FromHours(8)), new Uri(server + Fill(1000 - server.Length)),
            new NotificationKind(Fill(10), Fill(30)), IsCatchUp: false)
        {
            HoldFor = TimeSpan.MinValue,
        };
        var store = Open();

        Assert.True(store.Add(connectionId, item));

        Assert.Equal([Inbox(connectionId, item, Start)], Open().Items);

        string Fill(int length) => string.Concat(Enumerable.Repeat(letter, length / letter.Length));
    }

    [Fact]
    public void LostKey_StartsOver_AndKeepsTheOldFile()
    {
        Open().Add("mail", Mail("1"));
        var old = File.ReadAllBytes(FilePath);

        var store = WhenNobodyHoldsTheFile(() => new NotificationStore(FilePath, new MemorySecretStore(), _time));

        Assert.True(store.WasBroken);
        Assert.Empty(store.Items);
        Assert.False(File.Exists(FilePath));
        Assert.Equal(old, File.ReadAllBytes(BrokenPath));
        Assert.True(store.Add("mail", Mail("1")));
    }

    [Fact]
    public void BrokenFile_ReplacesAnEarlierBrokenFile()
    {
        File.WriteAllText(BrokenPath, "from long ago");
        File.WriteAllText(FilePath, "not encrypted");

        Assert.True(WhenNobodyHoldsTheFile(Open).WasBroken);

        Assert.Equal("not encrypted", File.ReadAllText(BrokenPath));
        Assert.False(Open().WasBroken);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "Version": 1 }""")]
    [InlineData("""{ "Version": "1", "Items": [], "Received": {} }""")]
    [InlineData("""{ "Version": 1, "Items": null, "Received": {} }""")]
    [InlineData("""{ "Version": 1, "Items": [{ "ConnectionId": "mail" }], "Received": {} }""")]
    [InlineData("""{ "Version": 1, "Items": [null], "Received": {} }""")]
    [InlineData("""{ "Version": 1, "Items": [{ "ConnectionId": "mail", "Item": { "OpenUri": "\\\\\u202E" } }], "Received": {} }""")]
    [InlineData("""{ "Version": 1, "Items": [], "Received": { "mail": null } }""")]
    [InlineData("""{ "Version": 1, "Items": [], "Received": { "mail": ["1", null] } }""")]
    public void ContentThatMakesNoSense_CountsAsBroken(string content)
    {
        WriteEncrypted(content);

        var store = WhenNobodyHoldsTheFile(Open);

        Assert.True(store.WasBroken);
        Assert.Empty(store.Items);
        Assert.True(File.Exists(BrokenPath));
        Assert.True(store.Add("mail", Mail("1")));
    }

    // 使用者裝回舊版程式。當成壞掉的話，裝回新版之後清單就不見了
    [Theory]
    [InlineData("""{ "Version": 3, "Items": [], "Received": {} }""")]
    [InlineData("""{ "Version": 7, "Items": "整個換了一種存法" }""")]
    public void NewerFile_StillStopsTheProgram(string content)
    {
        WriteEncrypted(content);
        var before = File.ReadAllBytes(FilePath);

        var error = Assert.Throws<NotSupportedException>(Open);

        Assert.Equal("通知清單是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。", error.Message);
        Assert.IsType<NewerFileVersionException>(error.InnerException);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.False(File.Exists(BrokenPath));
    }

    // 手寫的第一版檔案，現在和以後的程式都要讀得進來。HoldFor 這種後來加的欄位可以沒有，看不懂的欄位略過
    [Fact]
    public void FileOfTheFirstVersion_StillLoads()
    {
        WriteEncrypted("""
            {
              "Version": 1,
              "Items": [
                {
                  "ConnectionId": "mail",
                  "Item": {
                    "Id": "2", "Title": "寄件人 2", "Body": "主旨 2", "Time": "2026-12-03T10:00:00+00:00",
                    "OpenUri": "https://mail.example.com/?id=2", "Kind": { "Unit": "封", "Name": "新信" }, "IsCatchUp": false
                  },
                  "ReceivedAt": "2026-12-03T09:00:00+00:00",
                  "AddedLater": 1
                }
              ],
              "Received": { "mail": [ "1", "2" ] },
              "AddedLater": {}
            }
            """);

        var store = Open();

        Assert.False(store.WasBroken);
        Assert.Equal([Inbox("mail", Mail("2"), Start.AddHours(-1))], store.Items);
        Assert.False(store.Add("mail", Mail("1")));
        Assert.True(store.Add("mail", Mail("3")));
        Assert.Equal(["3", "2"], Ids(Open()));
    }

    // 第二種只擋讀取，還改得了名，所以不能把「讀不到」當成「壞掉」
    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Delete)]
    public void LockedFile_IsNotTouched(FileShare allowed)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為別的程式開著檔案而讀不到。");
        Open().Add("mail", Mail("1"));

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, allowed))
            Assert.Throws<IOException>(Open);

        Assert.False(File.Exists(BrokenPath));
        Assert.Equal(["1"], Ids(Open()));
    }

    // 壞掉的檔案改不了名的話也一樣，不能當作沒事，不然下次存檔會蓋掉
    [Fact]
    public void BrokenFile_ThatCannotBeRenamed_Throws()
    {
        File.WriteAllText(FilePath, "not encrypted");
        Directory.CreateDirectory(BrokenPath);

        Assert.ThrowsAny<Exception>(Open);

        Assert.Equal("not encrypted", File.ReadAllText(FilePath));
    }

    // 這種狀況代表金鑰存不進去，用了的話下次就打不開清單
    [Fact]
    public void KeyThatCannotBeStored_Throws()
    {
        Assert.Throws<CryptographicException>(() => new NotificationStore(FilePath, new ForgetfulSecretStore(), _time));

        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void File_IsEncrypted_WithTheAgreedNames()
    {
        Open().Add("mail", Mail("1") with { Title = "Secret title" });

        // 金鑰的名稱和檔案的用途改掉的話，舊的清單會打不開
        var key = Convert.FromBase64String(_secrets.Read("store-key")!);
        var content = Encoding.UTF8.GetString(new EncryptedFile(FilePath, "notifications", key).Read()!);

        Assert.Contains("Secret title", content);
        Assert.DoesNotContain("Secret title", Encoding.Latin1.GetString(File.ReadAllBytes(FilePath)));
    }

    [Fact]
    public async Task ManyThreads_CanAddAtOnce()
    {
        const int threads = 8;
        const int each = 25;
        var store = Open();

        // 每一輪大家都加完，檔案要和清單一樣
        using var together = new Barrier(threads, _ => Assert.Equal(store.Items, Open().Items));

        // 每個執行緒有自己的 25 則，另外大家都送同樣的 25 則
        var added = await Task.WhenAll(Enumerable.Range(0, threads).Select(thread => Task.Factory.StartNew(
            () =>
            {
                var count = 0;
                for (var i = 0; i < each; i++)
                {
                    Assert.True(together.SignalAndWait(Patience, TestContext.Current.CancellationToken));
                    if (store.Add("mail", Mail($"{thread}-{i}"))) count++;
                    if (store.Add("mail", Mail($"shared-{i}"))) count++;

                    // 只讀一次，兩次之間別的執行緒可能又加了一則
                    var items = store.Items;
                    Assert.Equal(items.Count, items.Select(u => u.Item.Id).Distinct().Count());
                }

                return count;
            },
            TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        Assert.Equal((threads + 1) * each, added.Sum());
        Assert.Equal((threads + 1) * each, store.Items.Select(i => i.Item.Id).Distinct().Count());
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void MoreThan2000InboxItems_MoveTheOldestToTrash()
    {
        WriteItems(2000);
        var store = Open();
        Assert.Equal(2000, store.Items.Count);
        Assert.All(store.Items, i => Assert.False(i.IsInTrash));

        Assert.True(store.Add("chat", Mail("new")));

        // 1 是最舊的，移到回收桶之後還是收過
        Assert.Equal(2001, store.Items.Count);
        Assert.Equal("new", store.Items[0].Item.Id);
        Assert.Equal(["1"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
        Assert.Equal(store.Items, Open().Items);
        Assert.False(store.Add("mail", Mail(1)));
    }

    // 時間往回調之後收到的，不能被以前收到的擠掉
    [Fact]
    public void NewItems_AreKept_WhenTheInboxIsFullAndTheClockWasSetBack()
    {
        WriteItems(2000);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        Assert.True(store.Add("chat", Mail("new-1")));
        Assert.True(store.Add("chat", Mail("new-2")));

        Assert.Equal(2002, store.Items.Count);
        Assert.Equal(["new-2", "new-1", "2000"], Ids(store).Take(3));
        Assert.Equal(["2", "1"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
    }

    [Fact]
    public void Last4000Ids_AreRemembered_ForEachConnection()
    {
        WriteReceived("mail", Enumerable.Range(1, 4000).Select(i => $"{i}"));
        var store = Open();
        Assert.False(store.Add("mail", Mail(1)));

        // 1 剛剛又送了一次，所以現在最久沒有收到的是 2。別的連線收到的不影響
        Assert.True(store.Add("chat", Mail("new")));
        Assert.True(store.Add("mail", Mail("new")));
        RemoveAll(store);
        _background.Run();

        var again = Open();
        Assert.False(again.Add("mail", Mail(1)));
        Assert.False(again.Add("mail", Mail(3)));
        Assert.False(again.Add("mail", Mail("new")));
        Assert.True(again.Add("mail", Mail(2)));
    }

    // 很久沒看的那一則，Id 已經不在最近的 4000 個裡面，再送來還是不能變成兩則
    [Fact]
    public void ItemStillInTheList_IsNotAddedAgain_EvenIfItsIdWasForgotten()
    {
        var store = Open();
        store.Add("mail", Mail("unseen"));
        var waiting = store.Items;
        WriteReceived("mail", Enumerable.Range(1, 4000).Select(i => $"{i}"), keepItems: true);

        var again = Open();

        Assert.Equal(waiting, again.Items);
        Assert.False(again.Add("mail", Mail("unseen")));
        Assert.Equal(waiting, again.Items);
    }

    [Fact]
    public void VeryLongId_DoesNotMakeTheFileGrow()
    {
        var longId = new string('x', 20_000);
        var store = Open();
        Assert.True(store.Add("mail", Mail("1") with { Id = longId }));
        Assert.Equal(longId, Assert.Single(Open().Items).Item.Id);

        Assert.True(store.Remove("mail", longId));
        _background.Run();

        Assert.True(new FileInfo(FilePath).Length < 1000);
        Assert.False(Open().Add("mail", Mail("1") with { Id = longId }));
        Assert.True(Open().Add("mail", Mail("1") with { Id = longId + "y" }));
    }

    // 換了別的算法的話，更新程式之後，以前收過又刪掉的信會再跳一次
    [Fact]
    public void LongId_IsRememberedAsTheSameText_InEveryVersion()
    {
        Open().Add("mail", Mail("1") with { Id = LongMessageId });
        _background.Run();

        Assert.Equal("#daedeb8c7ecc19926b862002c6d45b3f94c43279bf96976bbc5ed75af10a53d4", Assert.Single(ReadReceived("mail")));
    }

    // 太長的 Id 記的是 SHA-256。別人知道是哪一封的話，不能先寄一封 Id 剛好是那個 SHA-256 的信，讓那一封不跳
    [Fact]
    public void Id_ThatLooksLikeARememberedLongId_IsDifferent()
    {
        var longId = new string('x', 201);
        var store = Open();
        store.Add("mail", Mail("1") with { Id = longId });
        RemoveAll(store);
        _background.Run();

        var remembered = Assert.Single(ReadReceived("mail"));

        Assert.NotEqual(longId, remembered);
        Assert.True(store.Add("mail", Mail(remembered)));
        Assert.False(store.Add("mail", Mail(remembered)));
    }

    // 切到一半的 emoji。直接存成 JSON 的話，兩個都會變成 U+FFFD
    [Fact]
    public void IdsWithBrokenCharacters_StayDifferent_AfterRestart()
    {
        var store = Open();
        Assert.True(store.Add("chat", Mail("1") with { Id = "a" + (char)0xD83D }));
        Assert.True(store.Add("chat", Mail("1") with { Id = "a" + (char)0xD83C }));

        var again = Open();

        Assert.False(again.WasBroken);
        Assert.Equal(2, again.Items.Count);
        Assert.False(again.Add("chat", Mail("1") with { Id = "a" + (char)0xD83D }));
        Assert.True(again.Add("chat", Mail("1") with { Id = "a" + (char)0xD83E }));
    }

    [Fact]
    public void SaveThatFails_KeepsTheItem_AndReportsIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為別的程式開著檔案而換不掉。");
        var store = Open();
        var errors = new List<Exception>();
        store.SaveFailed += errors.Add;
        AddUntilOneIsSaved("before");
        var saved = store.Items;
        errors.Clear();

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(store.Add("mail", Mail("locked")));
            Assert.Equal([Inbox("mail", Mail("locked"), Start), .. saved], store.Items);
            Assert.True(Assert.Single(errors) is IOException or UnauthorizedAccessException);
            Assert.DoesNotContain("主旨", errors[0].ToString());
            Assert.Equal(saved, Open().Items);
        }

        // 第一次成功的那一次，要把前面沒存到的一起存進去
        AddUntilOneIsSaved("after");
        Assert.Contains("locked", Ids(store));
        Assert.Equal(store.Items, Open().Items);

        // 防毒軟體可能正好在掃剛寫好的檔案，超過 AtomicFile 願意等的 0.2 秒。那一次失敗不是這裡要測的
        void AddUntilOneIsSaved(string name)
        {
            var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
            for (var i = 1; ; i++)
            {
                var failed = errors.Count;
                Assert.True(store.Add("mail", Mail($"{name}-{i}")));
                if (errors.Count == failed) return;
                Assert.True(Environment.TickCount64 < giveUp, $"一直存不進去：{errors[^1]}");
            }
        }
    }

    // 每一個方法都要試著寫，寫不進去都要說
    [Fact]
    public void EveryChange_ReportsASaveThatFails()
    {
        var store = Open();
        for (var i = 1; i <= 3; i++) store.Add("mail", Mail(i));
        var failed = 0;
        store.SaveFailed += _ => failed++;
        BlockTheFile();

        Assert.True(store.Remove("mail", "1"));
        _background.Run();
        Assert.Equal(1, failed);
        store.Remove(store.Items[0].ConnectionId, store.Items[0].Item.Id);
        _background.Run();
        Assert.Equal(2, failed);
        store.ForgetConnection("mail");
        Assert.Equal(3, failed);
        Assert.Empty(store.Items);
        Assert.True(store.Add("mail", Mail("1")));
        Assert.Equal(4, failed);
        store.SavePending();
        Assert.Equal(5, failed);
    }

    // 上次沒有寫成功的話，不能等到下一則新通知才再試，程式可能先關掉
    [Fact]
    public void SavePending_SavesWhatCouldNotBeSavedBefore()
    {
        var store = Open();
        var failed = 0;
        store.SaveFailed += _ => failed++;
        BlockTheFile();
        Assert.True(store.Add("mail", Mail("1")));
        store.SavePending();
        Assert.Equal(2, failed);

        UnblockTheFile();
        store.SavePending();
        Assert.Equal(2, failed);
        Assert.Equal(["1"], Ids(Open()));

        // 存好之後，什麼都沒變就不用再寫
        var written = File.ReadAllBytes(FilePath);
        store.SavePending();
        Assert.Equal(written, File.ReadAllBytes(FilePath));
    }

    // 主程式靠這個知道「存不進去」的說明可以拿掉了
    [Fact]
    public void Saved_FollowsEveryWriteThatWorks()
    {
        var store = Open();
        var saved = 0;
        store.Saved += () => saved++;

        Assert.True(store.Add("mail", Mail("1")));
        Assert.Equal(1, saved);

        BlockTheFile();
        Assert.True(store.Add("mail", Mail("2")));
        store.SavePending();
        Assert.Equal(1, saved);

        UnblockTheFile();
        store.SavePending();
        Assert.Equal(2, saved);

        // 沒有要寫的就不算
        store.SavePending();
        Assert.False(store.Remove("mail", "gone"));
        Assert.Equal(2, saved);
    }

    [Fact]
    public void NextChange_SavesWhatCouldNotBeSavedBefore()
    {
        var store = Open();
        store.Add("mail", Mail("seen"));
        BlockTheFile();
        Assert.True(store.Add("mail", Mail("1")));
        UnblockTheFile();

        Assert.True(store.Remove("mail", "seen"));
        _background.Run();

        Assert.Equal(["1"], Ids(Open()));
    }

    public static TheoryData<string, Action<NotificationStore>> CallsThatChangeNothing => new()
    {
        { "送過的", store => Assert.False(store.Add("mail", Mail("seen"))) },
        { "沒有的 Id", store => Assert.False(store.Remove("mail", "unknown")) },
        { "沒有的連線", store => store.ForgetConnection("unknown") },
        { "沒有的已讀", store => Assert.False(store.MarkRead("mail", "unknown")) },
        { "沒有的幾則已讀", store => Assert.False(store.MarkRead([Inbox("mail", Mail("unknown"), Start)])) },
        { "沒有的未讀", store => Assert.False(store.MarkUnread("mail", "unknown")) },
        { "沒有的刪除", store => Assert.False(store.MoveToTrash("mail", "unknown")) },
        { "沒有的還原", store => Assert.False(store.Restore("mail", "unknown")) },
        { "空的回收桶", store => Assert.Equal(0, store.EmptyTrash()) },
        { "沒有要整理的", store => Assert.False(store.Tidy()) },
    };

    // 別的程式一直開著檔案的話，每寫一次要等 0.2 秒。插件重送 50 則舊的，就會卡住 10 秒
    [Theory]
    [MemberData(nameof(CallsThatChangeNothing))]
    public void CallThatChangesNothing_DoesNotWrite_AfterAFailedSave(string name, Action<NotificationStore> call)
    {
        var store = Open();
        store.Add("mail", Mail("seen"));
        store.Remove("mail", "seen");
        _background.Run();
        var failed = 0;
        store.SaveFailed += _ => failed++;
        BlockTheFile();
        Assert.True(store.Add("mail", Mail("1")));

        call(store);
        _background.Run();
        Assert.True(failed == 1, $"{name} 又寫了一次。");
        UnblockTheFile();
        call(store);
        _background.Run();
        Assert.False(File.Exists(FilePath), $"{name} 又寫了一次。");

        // 還是記得有東西沒存到
        store.SavePending();
        Assert.Equal(["1"], Ids(Open()));
    }

    // 沒有存到的話，重開之後新帳號的通知會被當成收過的
    [Fact]
    public void ForgetConnection_ThatCouldNotBeSaved_IsSavedLater()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        BlockTheFile();
        store.ForgetConnection("mail");
        UnblockTheFile();

        store.SavePending();

        var again = Open();
        Assert.Empty(again.Items);
        Assert.True(again.Add("mail", Mail("1")));
    }

    // 處理的人可能會等畫面執行緒，畫面執行緒可能正在等清單
    [Fact]
    public void SaveFailed_IsRaisedOutsideTheLock()
    {
        var store = Open();
        Directory.CreateDirectory(FilePath);
        var finished = false;
        store.SaveFailed += _ =>
        {
            if (finished) return;
            finished = true;
            finished = Task.Run(() => store.Remove("mail", "unknown")).Wait(Patience);
        };

        store.Add("mail", Mail("1"));

        Assert.True(finished);
    }

    public static TheoryData<string, Action<NotificationStore, FakeTimeProvider>> ChangesSavedInTheBackground => new()
    {
        { "已讀", (store, _) => Assert.True(store.MarkRead("mail", "1")) },
        { "幾則已讀", (store, _) => Assert.True(store.MarkRead(store.Items)) },
        { "未讀", (store, _) => Assert.True(store.MarkUnread("mail", "2")) },
        { "刪除", (store, _) => Assert.True(store.MoveToTrash("mail", "1")) },
        { "移回收件夾", (store, _) => Assert.True(store.Restore("mail", "3")) },
        { "永久刪除", (store, _) => Assert.True(store.Remove("mail", "1")) },
        { "清空回收桶", (store, _) => Assert.Equal(1, store.EmptyTrash()) },
        {
            "整理", (store, time) =>
            {
                time.Advance(TimeSpan.FromDays(31));
                Assert.True(store.Tidy());
            }
        },
    };

    // 4000 則、每則 1000 字的檔案寫一次要 55 到 135 ms，畫面按下去不能等
    // 要等寫完的只有 Add 和 ForgetConnection，呼叫的人接著會存或刪掉插件「上次看到哪裡」的紀錄
    [Theory]
    [MemberData(nameof(ChangesSavedInTheBackground))]
    public void Change_ReturnsBeforeTheFileIsWritten_AndTheBackgroundWriteSavesIt(string name, Action<NotificationStore, FakeTimeProvider> change)
    {
        var store = Open();
        for (var i = 1; i <= 3; i++) store.Add("mail", Mail(i));
        store.MarkRead("mail", "2");
        store.MoveToTrash("mail", "3");
        _background.Run();
        var before = store.Items;
        var written = File.ReadAllBytes(FilePath);

        change(store, _time);

        Assert.NotEqual(before, store.Items);
        Assert.True(written.SequenceEqual(File.ReadAllBytes(FilePath)), $"{name} 等寫完檔案才返回。");
        Assert.Equal(1, _background.Waiting);

        _background.Run();

        Assert.Equal(store.Items, Open().Items);
    }

    // 大的清單寫一次要 0.1 秒，這段時間畫面還會一直按
    [Fact]
    public void MarkRead_WhileAWriteIsStuck_ReturnsAtOnce()
    {
        var store = Open();
        var writing = HoldTheNextBackgroundWrite(store);
        IReadOnlyList<StoredItem> items = [];

        var marking = new Aside(() =>
        {
            Assert.True(store.MarkRead("mail", "2"));
            items = store.Items;
        });

        // 寫檔還停著，所以做得完就是沒有等寫檔
        marking.Join();
        Assert.Equal(["2", "1"], items.Where(i => i.IsRead).Select(i => i.Item.Id));
        _held.Release();
        writing.Join();
    }

    // 寫到一半時的改變，這一次寫不到，要再寫一次。改了幾次都只再寫一次
    [Fact]
    public void ManyChanges_WhileAWriteIsRunning_AreMergedIntoOneMoreWrite()
    {
        var store = Open();
        var writing = HoldTheNextBackgroundWrite(store);
        var saved = 0;
        store.Saved += () => Interlocked.Increment(ref saved);

        Assert.True(store.MarkRead("mail", "2"));
        Assert.True(store.MarkRead("mail", "3"));
        Assert.True(store.MoveToTrash("mail", "4"));

        Assert.Equal(1, _background.Waiting);
        _held.Release();
        writing.Join();
        Assert.Equal(["1"], Open().Items.Where(i => i.IsRead).Select(i => i.Item.Id));

        _background.Run();

        Assert.Equal(2, saved);
        Assert.Equal(store.Items, Open().Items);
    }

    // 關掉程式時背景可能正在寫。SavePending 不等的話，停在一半的那一次寫完時，會用舊的清單蓋掉新的
    [Fact]
    public void SavePending_WaitsForTheRunningWrite_AndWritesTheRest()
    {
        var store = Open();
        var writing = HoldTheNextBackgroundWrite(store);
        Assert.True(store.MarkRead("mail", "2"));

        var saving = new Aside(store.SavePending);

        Assert.True(saving.IsStuck(), "SavePending 沒有等正在寫的那一次。");
        _held.Release();
        writing.Join();
        saving.Join();
        Assert.Equal(store.Items, Open().Items);
    }

    // 背景寫到一半時插件送來新通知。Add 不等的話，停在一半的那一次寫完時，會用沒有新通知的清單蓋掉
    [Fact]
    public void OlderBackgroundWrite_DoesNotOverwriteANewerFile()
    {
        var store = Open();
        var writing = HoldTheNextBackgroundWrite(store);

        var adding = new Aside(() => Assert.True(store.Add("mail", Mail("5"))));

        Assert.True(adding.IsStuck(), "Add 沒有等正在寫的那一次。");
        _held.Release();
        writing.Join();
        adding.Join();
        Assert.Equal(store.Items, Open().Items);
        Assert.Contains("5", Ids(Open()));
    }

    // 插件等 Add 返回才存「上次看到哪裡」，檔案裡要是整份最新的清單
    [Fact]
    public void Add_WritesPendingChangesToo_BeforeItReturns()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");

        Assert.True(store.Add("mail", Mail("2")));

        Assert.Equal([("2", false), ("1", true)], Open().Items.Select(i => (i.Item.Id, i.IsRead)));
    }

    // 背景要寫的內容，輪到它寫的時候才取。比 Add 早排、比 Add 晚跑的那一次，不能寫出沒有新通知的舊清單
    [Fact]
    public void BackgroundWrite_QueuedBeforeAnAdd_DoesNotWriteAnOlderList()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");
        store.Add("mail", Mail("2"));
        var written = File.ReadAllBytes(FilePath);

        _background.Run();

        Assert.Equal(written, File.ReadAllBytes(FilePath));
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void SavePending_AlsoWritesWhatIsWaitingForTheBackground()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        var saved = 0;
        store.Saved += () => saved++;
        store.MarkRead("mail", "1");

        store.SavePending();

        Assert.Equal(1, saved);
        Assert.Equal(store.Items, Open().Items);

        // 排在背景的那一次已經沒有東西要寫
        _background.Run();
        Assert.Equal(1, saved);
    }

    // 用真的 thread pool，讓 Add、背景寫檔和 SavePending 交錯，看會不會互等卡住或少寫
    // 會碰到哪些時機看運氣，固定的時機由上面停在一半的那幾個測試驗
    [Fact]
    public async Task ChangesFromManyThreads_AllReachTheFile()
    {
        const int threads = 4;
        const int each = 25;
        var store = new NotificationStore(FilePath, _secrets, _time);

        await Task.WhenAll(Enumerable.Range(0, threads).Select(thread => Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < each; i++)
                {
                    var id = $"{thread}-{i}";
                    Assert.True(store.Add("mail", Mail(id)));
                    Assert.True(store.MarkRead("mail", id));
                    Assert.True(store.MoveToTrash("mail", id));
                }
            },
            TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default))).WaitAsync(Patience, TestContext.Current.CancellationToken);

        store.SavePending();

        Assert.Equal(threads * each, store.Items.Count(i => i is { IsRead: true, IsInTrash: true }));
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void BackgroundWriteFails_ReportsIt_AndSavePendingRetries()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        var errors = new List<Exception>();
        store.SaveFailed += errors.Add;
        var saved = 0;
        store.Saved += () => saved++;
        BlockTheFile();

        Assert.True(store.MarkRead("mail", "1"));
        Assert.Empty(errors);
        _background.Run();

        Assert.True(Assert.Single(errors) is IOException or UnauthorizedAccessException);
        Assert.True(Assert.Single(store.Items).IsRead);

        UnblockTheFile();
        store.SavePending();

        Assert.Single(errors);
        Assert.Equal(1, saved);
        Assert.True(Assert.Single(Open().Items).IsRead);
    }

    // 背景存檔沒有呼叫的人可以接例外，丟出去的話整個程式會結束
    [Fact]
    public void BackgroundWrite_ThatThrowsSomethingUnexpected_IsReportedAsAFailedSave_AndRetried()
    {
        var fails = false;
        var store = new NotificationStore(FilePath, _secrets, _time, _background.Add, write =>
        {
            if (fails) throw new InvalidOperationException("意料外的錯誤");
            write();
        });
        store.Add("mail", Mail("1"));
        var errors = new List<Exception>();
        store.SaveFailed += errors.Add;
        fails = true;

        Assert.True(store.MarkRead("mail", "1"));
        _background.Run();

        Assert.IsType<InvalidOperationException>(Assert.Single(errors));
        Assert.False(Assert.Single(Open().Items).IsRead);

        fails = false;
        store.SavePending();
        Assert.True(Assert.Single(Open().Items).IsRead);
    }

    // 背景存檔沒有呼叫的人可以接 handler 丟的例外，丟出去的話整個程式會結束
    [Fact]
    public void ThrowingHandler_InABackgroundSave_IsTraced_AndTheOtherHandlersStillHearIt()
    {
        // Trace 是整個程式共用的，所以只找這次測試的文字
        var marker = $"{Guid.NewGuid()}";
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        var heard = new List<string>();
        store.Saved += () => throw new InvalidOperationException($"Saved {marker}");
        store.Saved += () => heard.Add("saved");
        store.SaveFailed += _ => throw new InvalidOperationException($"SaveFailed {marker}");
        store.SaveFailed += _ => heard.Add("failed");
        using var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(TextWriter.Synchronized(trace));
        Trace.Listeners.Add(listener);
        try
        {
            Assert.True(store.MarkRead("mail", "1"));
            _background.Run();
            BlockTheFile();
            Assert.True(store.MarkRead("mail", "2"));
            _background.Run();
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Equal(["saved", "failed"], heard);
        Assert.Contains($"Saved {marker}", trace.ToString());
        Assert.Contains($"SaveFailed {marker}", trace.ToString());
    }

    // 呼叫的人接著會刪掉插件「上次看到哪裡」的紀錄，從頭收新帳號的通知。還沒寫進檔案就當機的話，重開會讀回舊帳號收過的 Id
    [Fact]
    public void ForgetConnection_WritesTheFileBeforeItReturns()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("chat", Mail("2"));

        store.ForgetConnection("mail");

        Assert.Equal(0, _background.Waiting);
        var again = Open();
        Assert.Equal("chat", Assert.Single(again.Items).ConnectionId);
        Assert.True(again.Add("mail", Mail("1")));
    }

    [Fact]
    public void ItemThatCannotBeSaved_IsRejected()
    {
        var store = Open();
        var item = Mail("1");

        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Id = "" }));
        Assert.Throws<ArgumentException>(() => store.Add("", item));
        Assert.Throws<ArgumentNullException>(() => store.Add("mail", null!));

        // 收進清單的話，之後每一次都存不進去
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Id = null! }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Title = null! }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Body = null! }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { OpenUri = null! }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Kind = null! }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Kind = new(null!, "新信") }));
        Assert.Throws<ArgumentException>(() => store.Add("mail", item with { Kind = new("封", null!) }));

        Assert.Empty(store.Items);
        Assert.True(store.Add("mail", item));
        Assert.Equal(["1"], Ids(Open()));
    }

    [Fact]
    public void ToString_HasNoContent()
    {
        var store = Open();
        store.Add("mail", new NotificationItem(
            "mail-1", "secret title", "secret body", Start, new Uri("https://example.com/secret"), new NotificationKind("封", "新信"), IsCatchUp: false));

        Assert.Contains("mail-1", $"{store.Items[0]}");
        Assert.All([$"{store}", $"{store.Items}", $"{store.Items[0]}"], text => Assert.DoesNotContain("secret", text));
    }

    private StoredItem Find(NotificationStore store, string id) => store.Items.Single(i => i.Item.Id == id);

    [Fact]
    public void MarkRead_KeepsTheItem_AcrossRestart()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));

        Assert.True(store.MarkRead("mail", "1"));

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: null), Find(store, "1"));
        Assert.False(Find(store, "2").IsRead);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);

        // 已經是已讀，什麼都不會變
        Assert.False(store.MarkRead("mail", "1"));
        Assert.False(store.MarkRead("mail", "unknown"));
    }

    [Fact]
    public void MarkRead_WhileHeld_RemovesIt_AndItNeverComesBack()
    {
        var store = Open();
        store.Add("mail", Mail("1", TimeSpan.FromSeconds(3)));
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.True(store.MarkRead("mail", "1"));
        _background.Run();

        Assert.Empty(store.Items);
        Assert.Empty(Open().Items);
        Assert.False(store.Add("mail", Mail("1", TimeSpan.FromSeconds(3))));
        Assert.False(Open().Add("mail", Mail("1")));
    }

    [Fact]
    public void MarkRead_AfterHold_KeepsIt()
    {
        var store = Open();
        store.Add("mail", Mail("1", TimeSpan.FromSeconds(3)));
        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.True(store.MarkRead("mail", "1"));

        var item = Assert.Single(store.Items);
        Assert.True(item.IsRead);
        Assert.Equal(Start.AddSeconds(3), item.VisibleAt);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void MarkRead_InTrash_StaysInTrash()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MoveToTrash("mail", "1");

        Assert.True(store.MarkRead("mail", "1"));

        var item = Assert.Single(store.Items);
        Assert.True(item.IsRead);
        Assert.True(item.IsInTrash);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void MarkReadMany_WritesOnce()
    {
        var store = Open();
        for (var i = 1; i <= 5; i++) store.Add("mail", Mail(i));
        var saved = 0;
        store.Saved += () => saved++;

        // 沒有的那一則略過
        Assert.True(store.MarkRead([.. store.Items, Inbox("chat", Mail("unknown"), Start)]));
        _background.Run();

        Assert.Equal(1, saved);
        Assert.All(store.Items, i => Assert.True(i.IsRead));
        Assert.Equal(store.Items, Open().Items);

        Assert.False(store.MarkRead(store.Items));
        Assert.False(store.MarkRead([]));
        _background.Run();
        Assert.Equal(1, saved);
    }

    // 傳進來的清單可能要等畫面執行緒才數得完，畫面執行緒可能正在等這裡
    [Fact]
    public void MarkRead_OfManyItems_ReadsThemOutsideTheLock()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        var isFree = false;

        store.MarkRead(new SlowCollection(store.Items, () => isFree = Task.Run(() => store.Remove("mail", "unknown")).Wait(Patience)));

        Assert.True(isFree);
        Assert.True(Assert.Single(store.Items).IsRead);
    }

    [Fact]
    public void MarkUnread_OnlyWorksOnTheInbox()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.MarkRead("mail", "1");
        store.MarkRead("mail", "2");
        Assert.True(store.MarkUnread("mail", "1"));
        Assert.False(store.MarkUnread("mail", "1"));
        Assert.False(Find(store, "1").IsRead);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);

        store.MoveToTrash("mail", "2");
        Assert.False(store.MarkUnread("mail", "2"));
        Assert.False(store.MarkUnread("mail", "unknown"));
        Assert.True(Find(store, "2").IsRead);
    }

    [Fact]
    public void MarkUnread_InTrash_DoesNothing()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");
        store.MoveToTrash("mail", "1");
        _background.Run();
        var written = File.ReadAllBytes(FilePath);

        Assert.False(store.MarkUnread("mail", "1"));
        _background.Run();

        Assert.Equal(written, File.ReadAllBytes(FilePath));
        Assert.True(Find(store, "1").IsRead);
    }

    [Fact]
    public void MoveToTrash_KeepsTheReadState()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.MarkRead("mail", "1");
        _time.Advance(TimeSpan.FromHours(1));

        Assert.True(store.MoveToTrash("mail", "1"));
        Assert.True(store.MoveToTrash("mail", "2"));

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: Start.AddHours(1)), Find(store, "1"));
        Assert.Equal(new StoredItem("mail", Mail("2"), Start, IsRead: false, InboxSince: Start, TrashedAt: Start.AddHours(1)), Find(store, "2"));
        _background.Run();
        Assert.Equal(store.Items, Open().Items);

        Assert.False(store.MoveToTrash("mail", "1"));
        Assert.False(store.MoveToTrash("mail", "unknown"));
    }

    [Fact]
    public void Restore_StartsTheThirtyDaysAgain_AndKeepsTheReadState()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");
        _time.Advance(TimeSpan.FromDays(20));
        store.MoveToTrash("mail", "1");
        _time.Advance(TimeSpan.FromDays(5));

        Assert.True(store.Restore("mail", "1"));

        var restoredAt = Start.AddDays(25);
        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: restoredAt, TrashedAt: null), Find(store, "1"));
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
        Assert.False(store.Restore("mail", "1"));
        Assert.False(store.Restore("mail", "unknown"));

        // 從還原那天算起，不是從收到那天
        _time.AdjustTime(restoredAt.AddDays(30));
        Assert.False(Assert.Single(Open().Items).IsInTrash);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Assert.Single(Open().Items).IsInTrash);
    }

    [Fact]
    public void Remove_FromInboxOrTrash_AndItNeverComesBack()
    {
        var store = Open();
        for (var i = 1; i <= 4; i++) store.Add("mail", Mail(i));
        store.MoveToTrash("mail", "2");
        store.MoveToTrash("mail", "4");

        Assert.True(store.Remove("mail", "1"));
        Assert.True(store.Remove("mail", "2"));
        store.Remove("mail", "4");
        _background.Run();

        Assert.Equal(["3"], Ids(store));
        Assert.Equal(["3"], Ids(Open()));
        Assert.False(store.Remove("mail", "2"));
        var again = Open();
        Assert.All(new[] { 1, 2, 4 }, i => Assert.False(again.Add("mail", Mail(i))));
    }

    [Fact]
    public void EmptyTrash_RemovesOnlyTheTrash_AndCountsThem()
    {
        var store = Open();
        for (var i = 1; i <= 4; i++) store.Add("mail", Mail(i));
        store.MoveToTrash("mail", "1");
        store.MoveToTrash("mail", "2");
        store.MarkRead("mail", "3");

        Assert.Equal(2, store.EmptyTrash());
        _background.Run();

        Assert.Equal(["4", "3"], Ids(store));
        Assert.Equal(store.Items, Open().Items);
        Assert.False(Open().Add("mail", Mail(1)));

        var saved = 0;
        store.Saved += () => saved++;
        Assert.Equal(0, store.EmptyTrash());
        _background.Run();
        Assert.Equal(0, saved);
    }

    [Fact]
    public void EmptyTrash_OfItems_RemovesOnlyThoseStillInTheTrash()
    {
        var store = Open();
        for (var i = 1; i <= 5; i++) store.Add("mail", Mail(i));
        store.MoveToTrash("mail", "1");
        store.MoveToTrash("mail", "2");
        store.MoveToTrash("mail", "3");
        var asked = store.Items.Where(i => i.IsInTrash).ToList();

        // 問完之後才移進回收桶的不算，已經移回收件夾的也不算
        store.MoveToTrash("mail", "4");
        store.Restore("mail", "3");
        var saved = 0;
        store.Saved += () => saved++;

        Assert.Equal(2, store.EmptyTrash(asked));
        _background.Run();

        Assert.Equal([("5", false), ("4", true), ("3", false)], store.Items.Select(i => (i.Item.Id, i.IsInTrash)));
        Assert.Equal(store.Items, Open().Items);
        Assert.Equal(1, saved);
        Assert.False(Open().Add("mail", Mail(1)));
        Assert.False(Open().Add("mail", Mail(2)));

        Assert.Equal(0, store.EmptyTrash(asked));
        _background.Run();
        Assert.Equal(1, saved);
    }

    [Fact]
    public void MoveToTrashMany_WritesOnce_AndSkipsWhatIsNotInTheInbox()
    {
        var store = Open();
        for (var i = 1; i <= 5; i++) store.Add("mail", Mail(i));
        store.MoveToTrash("mail", "1");
        store.MarkRead("mail", "2");
        _background.Run();
        var saved = 0;
        store.Saved += () => saved++;
        _time.Advance(TimeSpan.FromHours(1));

        // 已經在回收桶的、沒有的都略過
        var moved = store.MoveToTrash([.. store.Items, Inbox("chat", Mail("unknown"), Start)]);
        _background.Run();

        Assert.Equal(["5", "4", "3", "2"], moved.Select(i => i.Item.Id));
        Assert.All(moved, i => Assert.Equal(Start.AddHours(1), i.TrashedAt));
        Assert.Equal(moved, store.Items.Where(i => i.Item.Id != "1"));
        Assert.True(Find(store, "2").IsRead);
        Assert.Equal(Start, Find(store, "1").TrashedAt);
        Assert.Equal(1, saved);
        Assert.Equal(store.Items, Open().Items);

        Assert.Empty(store.MoveToTrash(store.Items));
        Assert.Empty(store.MoveToTrash([]));
        _background.Run();
        Assert.Equal(1, saved);
    }

    [Fact]
    public void RestoreMany_OnlyRestoresTheBatchStillInTheTrash_AndKeepsTheReadState()
    {
        var store = Open();
        for (var i = 1; i <= 4; i++) store.Add("mail", Mail(i));
        store.MarkRead("mail", "1");
        var batch = store.MoveToTrash([.. store.Items.Where(i => i.Item.Id is "1" or "2" or "3")]);

        // 不是這一批的留在回收桶，已經永久刪除的略過
        store.MoveToTrash("mail", "4");
        store.Remove("mail", "3");
        _time.Advance(TimeSpan.FromDays(5));
        _background.Run();
        var saved = 0;
        store.Saved += () => saved++;

        Assert.Equal(2, store.Restore(batch));
        _background.Run();

        Assert.Equal([("4", true), ("2", false), ("1", false)], store.Items.Select(i => (i.Item.Id, i.IsInTrash)));
        Assert.True(Find(store, "1").IsRead);
        Assert.False(Find(store, "2").IsRead);
        Assert.Equal(Start.AddDays(5), Find(store, "1").InboxSince);
        Assert.Equal(1, saved);
        Assert.Equal(store.Items, Open().Items);

        Assert.Equal(0, store.Restore(batch));
        _background.Run();
        Assert.Equal(1, saved);
    }

    [Fact]
    public void ForgetConnection_RemovesItsInboxAndTrash()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.Add("chat", Mail("3"));
        store.Add("chat", Mail("4"));
        store.MoveToTrash("mail", "2");
        store.MoveToTrash("chat", "4");

        store.ForgetConnection("mail");

        Assert.Equal([("chat", "4", true), ("chat", "3", false)], store.Items.Select(i => (i.ConnectionId, i.Item.Id, i.IsInTrash)));
        Assert.Equal(store.Items, Open().Items);

        // 收過的 Id 也忘了，別的連線的不動
        var again = Open();
        Assert.True(again.Add("mail", Mail("1")));
        Assert.True(again.Add("mail", Mail("2")));
        Assert.False(again.Add("chat", Mail("3")));
        Assert.False(again.Add("chat", Mail("4")));
    }

    [Fact]
    public void RemovedContent_IsNotInTheFile()
    {
        var store = Open();
        store.Add("mail", Mail("removed-a"));
        store.Add("mail", Mail("removed-b"));
        store.Add("mail", Mail("kept"));
        store.Remove("mail", "removed-a");
        store.MoveToTrash("mail", "removed-b");
        Assert.Equal(1, store.EmptyTrash());
        _background.Run();

        var key = Convert.FromBase64String(_secrets.Read("store-key")!);
        var text = Encoding.UTF8.GetString(new EncryptedFile(FilePath, "notifications", key).Read()!);

        Assert.Contains("寄件人 kept", text);
        Assert.DoesNotContain("寄件人 removed-a", text);
        Assert.DoesNotContain("主旨 removed-a", text);
        Assert.DoesNotContain("寄件人 removed-b", text);
        Assert.DoesNotContain("主旨 removed-b", text);
    }

    [Fact]
    public void Items_KeepTheSameNotificationItem_WhenTheListChanges()
    {
        var first = Mail("1");
        var second = Mail("2");
        var store = Open();
        store.Add("mail", first);
        store.Add("mail", second);
        var before = store.Items;

        store.MarkRead("mail", "2");
        store.MoveToTrash("mail", "1");

        Assert.NotSame(before, store.Items);
        Assert.Same(first, Find(store, "1").Item);
        Assert.Same(second, Find(store, "2").Item);
    }

    [Fact]
    public void Tidy_MovesInboxOlderThan30DaysToTrash()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");

        _time.Advance(TimeSpan.FromDays(30));
        Assert.False(store.Tidy());
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(store.Tidy());

        var item = Assert.Single(store.Items);
        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: _time.GetUtcNow()), item);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
        Assert.False(store.Tidy());
    }

    [Fact]
    public void Tidy_DeletesTrashOlderThan30Days()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MoveToTrash("mail", "1");

        _time.Advance(TimeSpan.FromDays(30));
        Assert.False(store.Tidy());
        Assert.Single(store.Items);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(store.Tidy());
        _background.Run();

        Assert.Empty(store.Items);
        Assert.Empty(Open().Items);
        Assert.False(Open().Add("mail", Mail("1")));
    }

    [Fact]
    public void Tidy_InboxOverTheLimit_MovesTheOldestByInboxSince()
    {
        WriteItems(NotificationStore.MaxInbox);
        var store = Open();

        // 最舊的那一則先移走再還原，就變成最新的
        Assert.True(store.MoveToTrash("mail", "1"));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(store.Restore("mail", "1"));
        Assert.True(store.Add("chat", Mail("new")));

        Assert.Equal(["2"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
        Assert.Equal(NotificationStore.MaxInbox, store.Items.Count(i => !i.IsInTrash));
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void Tidy_TrashOverTheLimit_DeletesTheOldestByTrashedAt()
    {
        // 號碼大的比較早移進回收桶
        var ids = Enumerable.Range(1, NotificationStore.MaxTrash).Select(i => $"{i}").ToList();
        WriteVersion2(ids.Select(id => V2Entry(id, Start.AddDays(-5), trashedAt: Start.AddSeconds(-int.Parse(id)))), ids);
        var store = Open();
        Assert.Equal(NotificationStore.MaxTrash, store.Items.Count);
        store.Add("mail", Mail("new"));

        Assert.True(store.MoveToTrash("mail", "new"));
        _background.Run();

        Assert.Equal(NotificationStore.MaxTrash, store.Items.Count);
        Assert.DoesNotContain("2000", Ids(store));
        Assert.Contains("1999", Ids(store));
        Assert.Contains("new", Ids(store));
        Assert.False(Open().Add("mail", Mail("2000")));
    }

    [Fact]
    public void Tidy_TrashOverTheLimit_DeletesTheOlderInboxSinceFirst_WhenTrashedAtIsTheSame()
    {
        var ids = Enumerable.Range(1, NotificationStore.MaxTrash + 1).Select(i => $"{i}").ToList();

        // 號碼大的在收件夾的時間比較早
        WriteVersion2(ids.Select(id => V2Entry(id, Start.AddDays(-5), inboxSince: Start.AddSeconds(-int.Parse(id)), trashedAt: Start)), ids);
        var store = Open();

        Assert.Equal(NotificationStore.MaxTrash, store.Items.Count);
        Assert.DoesNotContain("2001", Ids(store));
        Assert.Contains("2000", Ids(store));
    }

    // 時間往回調之後，全部的 InboxSince 都變成現在。剛移回來的那一則不能因為是最早收到的，又被移走
    [Fact]
    public void Restore_WithAFullInbox_AfterTheClockMovedBack_KeepsTheRestoredItem()
    {
        var inbox = Enumerable.Range(1, NotificationStore.MaxInbox).Select(i => $"i{i}");
        var entries = inbox.Select(id => V2Entry(id, Start.AddHours(-1))).Append(V2Entry("restored", Start.AddHours(-1), trashedAt: Start.AddMinutes(-30)));
        WriteVersion2(entries, []);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        Assert.True(store.Restore("mail", "restored"));
        _background.Run();

        Assert.False(Find(store, "restored").IsInTrash);
        Assert.Equal(["i2000"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
        Assert.Equal(store.Items, Open().Items);
    }

    // 回收桶滿了，其他則的 TrashedAt 也變成現在。剛刪除的那則不能因為收件夾的時間最舊，直接被永久刪除
    [Fact]
    public void MoveToTrash_WithAFullTrash_AfterTheClockMovedBack_KeepsTheTrashedItem()
    {
        var trash = Enumerable.Range(1, NotificationStore.MaxTrash).Select(i => V2Entry($"t{i}", Start.AddHours(-1), trashedAt: Start));
        WriteVersion2([V2Entry("trashed", Start.AddDays(-2)), .. trash], []);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        Assert.True(store.MoveToTrash("mail", "trashed"));

        Assert.True(Find(store, "trashed").IsInTrash);
        Assert.DoesNotContain("t2000", Ids(store));
        Assert.Equal(NotificationStore.MaxTrash, store.Items.Count);
    }

    // 一次刪好幾則時，這一批都要留在回收桶，不能互相擠掉
    [Fact]
    public void MoveToTrashMany_WithAFullTrash_AfterTheClockMovedBack_KeepsTheWholeBatch()
    {
        var trash = Enumerable.Range(1, NotificationStore.MaxTrash).Select(i => V2Entry($"t{i}", Start.AddHours(-1), trashedAt: Start));
        WriteVersion2([V2Entry("a", Start.AddDays(-2)), V2Entry("b", Start.AddDays(-2)), V2Entry("c", Start.AddDays(-2)), .. trash], []);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        var moved = store.MoveToTrash([.. store.Items.Where(i => !i.IsInTrash)]);

        Assert.Equal(["a", "b", "c"], moved.Select(i => i.Item.Id));
        Assert.All(new[] { "a", "b", "c" }, id => Assert.True(Find(store, id).IsInTrash));
        Assert.Equal(NotificationStore.MaxTrash, store.Items.Count);
    }

    [Fact]
    public void RestoreMany_WithAFullInbox_AfterTheClockMovedBack_KeepsTheWholeBatch()
    {
        var inbox = Enumerable.Range(1, NotificationStore.MaxInbox).Select(i => V2Entry($"i{i}", Start.AddHours(-1)));
        var restored = new[] { "r1", "r2" }.Select(id => V2Entry(id, Start.AddHours(-1), trashedAt: Start.AddMinutes(-30)));
        WriteVersion2([.. inbox, .. restored], []);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        Assert.Equal(2, store.Restore([.. store.Items.Where(i => i.IsInTrash)]));

        Assert.False(Find(store, "r1").IsInTrash);
        Assert.False(Find(store, "r2").IsInTrash);
        Assert.Equal(["i1999", "i2000"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id).Order());
    }

    // 收件夾和回收桶都滿的時候，一次改好幾則只能動到給的那幾則，不能順便把別的擠走
    [Theory]
    [InlineData("標成未讀")]
    [InlineData("稍後提醒")]
    [InlineData("加星號")]
    public void ChangingSeveral_WithBothPlacesFull_TouchesOnlyThose(string action)
    {
        var inbox = Enumerable.Range(1, NotificationStore.MaxInbox).Select(i => V2Entry($"i{i}", Start.AddHours(-1), isRead: true));
        var trash = Enumerable.Range(1, NotificationStore.MaxTrash).Select(i => V2Entry($"t{i}", Start.AddHours(-2), isRead: true, trashedAt: Start.AddHours(-1)));
        WriteVersion2([.. inbox, .. trash], []);
        var store = Open();
        var before = store.Items;
        List<StoredItem> given = [Find(store, "i2"), Find(store, "i2000"), Find(store, "t1"), Find(store, "i3") with { ConnectionId = "chat" }];

        var changed = action switch
        {
            "標成未讀" => store.MarkUnread(given),
            "稍後提醒" => store.Snooze(given, Start.AddHours(1)),
            _ => store.SetStarred(given, starred: true),
        };

        Assert.True(changed);
        Assert.Equal(["i2", "i2000"], store.Items.Except(before).Select(i => i.Item.Id));
        Assert.Equal(before.Select(i => i.Item.Id), Ids(store));

        if (action != "稍後提醒") return;
        Assert.True(store.CancelSnooze(given));
        Assert.Equal(before, store.Items);
    }

    [Fact]
    public void TrashedAtInTheFuture_CountsFromNow()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MoveToTrash("mail", "1");
        _background.Run();
        _time.AdjustTime(Start.AddDays(-10));
        store = Open();

        _time.Advance(TimeSpan.FromDays(30));
        Assert.False(store.Tidy());
        Assert.Single(store.Items);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(store.Tidy());

        Assert.Empty(store.Items);
    }

    [Fact]
    public void RestoredItem_IsNotMovedAgainByTheNextTidy()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        _time.Advance(TimeSpan.FromDays(29));
        store.MoveToTrash("mail", "1");
        _time.Advance(TimeSpan.FromDays(2));
        store.Restore("mail", "1");

        Assert.False(store.Tidy());
        _background.Run();
        Assert.False(Assert.Single(store.Items).IsInTrash);
        Assert.False(Assert.Single(Open().Items).IsInTrash);
    }

    [Fact]
    public void Restart31DaysLater_MovesToTrash_And31MoreDaysEmptiesIt()
    {
        Open().Add("mail", Mail("1"));

        _time.Advance(TimeSpan.FromDays(31));
        var again = Open();
        Assert.True(Assert.Single(again.Items).IsInTrash);
        again.SavePending();

        _time.Advance(TimeSpan.FromDays(31));
        Assert.Empty(Open().Items);
    }

    [Fact]
    public void Version1File_BecomesUnreadInbox()
    {
        WriteVersion1(("chat", "2", Start.AddHours(-1)), ("mail", "1", Start.AddHours(-2)));
        var before = File.ReadAllBytes(FilePath);

        var store = Open();

        Assert.False(store.WasBroken);
        Assert.Equal([Inbox("chat", Mail("2"), Start.AddHours(-1)), Inbox("mail", Mail("1"), Start.AddHours(-2))], store.Items);

        // 只是轉換，沒有其他改變的話，等下一次存檔才寫成第 2 版
        store.SavePending();
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.False(store.Add("mail", Mail("1")));
        Assert.True(store.Add("mail", Mail("3")));
        Assert.StartsWith("""{"Version":2,""", Encoding.UTF8.GetString(EncryptedFile().Read()!));
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void Version1File_OlderThan30Days_GoesToTrash_NotLost()
    {
        WriteVersion1(("mail", "2", Start.AddDays(-1)), ("mail", "1", Start.AddDays(-40)));

        var store = Open();

        Assert.Equal(
            [new StoredItem("mail", Mail("2"), Start.AddDays(-1), false, Start.AddDays(-1), null), new StoredItem("mail", Mail("1"), Start.AddDays(-40), false, Start.AddDays(-40), Start)],
            store.Items);
        Assert.False(store.Add("mail", Mail("1")));

        // 轉換的同時有整理，所以要寫成第 2 版
        var before = File.ReadAllBytes(FilePath);
        store.SavePending();
        Assert.NotEqual(before, File.ReadAllBytes(FilePath));
        Assert.StartsWith("""{"Version":2,""", Encoding.UTF8.GetString(EncryptedFile().Read()!));
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void ClockMovedBack_CountsFromNow()
    {
        Open().Add("mail", Mail("1"));
        var movedBack = Start.AddDays(-10);
        _time.AdjustTime(movedBack);

        var store = Open();

        Assert.Equal(movedBack, Assert.Single(store.Items).InboxSince);

        // 從調回去的時間算起 30 天
        _time.Advance(TimeSpan.FromDays(30));
        Assert.False(store.Tidy());
        Assert.False(Assert.Single(store.Items).IsInTrash);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(store.Tidy());
        Assert.True(Assert.Single(store.Items).IsInTrash);
    }

    [Fact]
    public void Snooze_StoresUnread_RemembersWasRead_AndSurvivesReopen()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");
        var until = Start.AddHours(1);

        Assert.True(store.Snooze([Find(store, "1")], until));

        var item = Find(store, "1");
        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: false, InboxSince: Start, TrashedAt: null) { RemindAt = until, WasRead = true }, item);
        Assert.True(item.IsSnoozed);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void Snooze_Again_OnlyChangesTheTime()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MarkRead("mail", "1");
        store.Snooze([Find(store, "1")], Start.AddHours(1));

        Assert.True(store.Snooze([Find(store, "1")], Start.AddHours(2)));

        Assert.Equal((true, Start.AddHours(2)), (Find(store, "1").WasRead, Find(store, "1").RemindAt));
        Assert.False(store.Snooze([Find(store, "1")], Start.AddHours(2)));
    }

    [Fact]
    public void Snooze_TrashOrHeld_IsIgnored()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2", holdFor: TimeSpan.FromSeconds(30)));
        store.MoveToTrash("mail", "1");

        Assert.False(store.Snooze([.. store.Items], Start.AddHours(1)));
        Assert.All(store.Items, i => Assert.Null(i.RemindAt));
    }

    [Fact]
    public void CancelSnooze_RestoresRead()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.MarkRead("mail", "1");
        store.Snooze([.. store.Items], Start.AddHours(1));

        Assert.True(store.CancelSnooze([.. store.Items]));

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: null), Find(store, "1"));
        Assert.Equal(new StoredItem("mail", Mail("2"), Start, IsRead: false, InboxSince: Start, TrashedAt: null), Find(store, "2"));
        Assert.False(store.CancelSnooze([.. store.Items]));
    }

    [Fact]
    public void RemindDue_OnlyDueOnes_BecomeUnread_WithRemindedAt()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.MarkRead("mail", "1");
        store.Snooze([Find(store, "1")], Start.AddHours(1));
        store.Snooze([Find(store, "2")], Start.AddHours(2));

        Assert.Empty(store.RemindDue());
        _time.Advance(TimeSpan.FromHours(1));
        var reminded = Assert.Single(store.RemindDue());

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: false, InboxSince: Start.AddHours(1), TrashedAt: null) { RemindedAt = Start.AddHours(1) }, reminded);
        Assert.Equal(reminded, Find(store, "1"));
        Assert.True(Find(store, "2").IsSnoozed);
        Assert.Empty(store.RemindDue());
    }

    [Fact]
    public void MarkRead_WhileSnoozed_CancelsIt()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.Snooze([.. store.Items], Start.AddHours(1));

        Assert.True(store.MarkRead("mail", "1"));
        Assert.True(store.MarkRead([Find(store, "2")]));

        Assert.All(store.Items, i => Assert.Equal(new StoredItem("mail", i.Item, Start, IsRead: true, InboxSince: Start, TrashedAt: null), i));
    }

    [Fact]
    public void MoveToTrash_WhileSnoozed_CancelsIt_AndKeepsWasRead()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.MarkRead("mail", "1");
        store.Snooze([.. store.Items], Start.AddHours(1));

        Assert.True(store.MoveToTrash("mail", "1"));
        Assert.Single(store.MoveToTrash([Find(store, "2")]));

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: Start), Find(store, "1"));
        Assert.Equal(new StoredItem("mail", Mail("2"), Start, IsRead: false, InboxSince: Start, TrashedAt: Start), Find(store, "2"));
    }

    [Fact]
    public void Tidy_KeepsSnoozed_PastThirtyDays()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Snooze([Find(store, "1")], Start.AddDays(40));

        _time.Advance(TimeSpan.FromDays(31));

        Assert.False(store.Tidy());
        Assert.True(Find(store, "1") is { IsSnoozed: true, IsInTrash: false });
    }

    [Fact]
    public void Tidy_InboxOverTheLimit_KeepsSnoozed()
    {
        WriteItems(NotificationStore.MaxInbox);
        var store = Open();
        Assert.True(store.Snooze([Find(store, "1")], Start.AddDays(1)));

        Assert.True(store.Add("chat", Mail("new 1")));
        Assert.True(store.Add("chat", Mail("new 2")));

        Assert.Equal(["2"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
        Assert.True(Find(store, "1") is { IsSnoozed: true, IsInTrash: false });
    }

    [Fact]
    public void OldFile_WithoutTheNewFields_StillLoads()
    {
        WriteEncrypted("""
            { "Version": 2, "Items": [{
              "ConnectionId": "mail",
              "Item": {
                "Id": "1", "Title": "寄件人 1", "Body": "主旨 1", "Time": "2026-12-03T10:00:00+00:00",
                "OpenUri": "https://mail.example.com/?id=1", "Kind": { "Unit": "封", "Name": "新信" }, "IsCatchUp": false
              },
              "ReceivedAt": "2026-12-03T10:00:00+00:00", "IsRead": true, "InboxSince": "2026-12-03T10:00:00+00:00", "TrashedAt": null
            }], "Received": { "mail": ["1"] } }
            """);

        var item = Assert.Single(Open().Items);

        Assert.Equal(new StoredItem("mail", Mail("1"), Start, IsRead: true, InboxSince: Start, TrashedAt: null), item);
    }

    [Fact]
    public void Star_StoresIt_AndSurvivesReopen()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));

        Assert.True(store.SetStarred([Find(store, "1")], true));

        Assert.True(Find(store, "1").IsStarred);
        Assert.False(Find(store, "2").IsStarred);
        _background.Run();
        Assert.Equal(store.Items, Open().Items);
    }

    [Fact]
    public void Star_Same_IsNoChange()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.SetStarred([Find(store, "1")], true);

        Assert.False(store.SetStarred([Find(store, "1")], true));
    }

    [Fact]
    public void Star_TrashIsIgnored()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.MoveToTrash("mail", "1");

        Assert.False(store.SetStarred([Find(store, "1")], true));
        Assert.False(Find(store, "1").IsStarred);
    }

    [Fact]
    public void Star_KeptThroughTrashAndRestore()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.SetStarred([Find(store, "1")], true);

        store.MoveToTrash("mail", "1");
        Assert.True(Find(store, "1") is { IsInTrash: true, IsStarred: true });

        store.Restore("mail", "1");
        Assert.True(Find(store, "1") is { IsInTrash: false, IsStarred: true });
    }

    [Fact]
    public void Tidy_KeepsStarred_PastThirtyDays()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.SetStarred([Find(store, "1")], true);

        _time.Advance(TimeSpan.FromDays(31));

        Assert.False(store.Tidy());
        Assert.True(Find(store, "1") is { IsStarred: true, IsInTrash: false });
    }

    // 收到超過 30 天的，移除星號時不重新算的話，下一次整理就被移進回收桶
    [Fact]
    public void Unstar_RestartsThe30Days()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.SetStarred([Find(store, "1")], true);
        _time.Advance(TimeSpan.FromDays(40));

        Assert.True(store.SetStarred([Find(store, "1")], false));

        Assert.Equal(Start.AddDays(40), Find(store, "1").InboxSince);
        Assert.False(store.Tidy());
        Assert.True(Find(store, "1") is { IsStarred: false, IsInTrash: false });
    }

    [Fact]
    public void Tidy_InboxOverTheLimit_KeepsStarred()
    {
        WriteItems(NotificationStore.MaxInbox);
        var store = Open();
        Assert.True(store.SetStarred([Find(store, "1")], true));

        Assert.True(store.Add("chat", Mail("new 1")));
        Assert.True(store.Add("chat", Mail("new 2")));

        Assert.Equal(["2"], store.Items.Where(i => i.IsInTrash).Select(i => i.Item.Id));
        Assert.True(Find(store, "1") is { IsStarred: true, IsInTrash: false });
    }

    [Fact(Explicit = true)]
    public void MarkRead_With4000LongItems_TakesUnder100ms()
    {
        var body = new string('字', 1000);
        var inbox = Enumerable.Range(1, 2000).Select(i => V2Entry($"i{i}", Start.AddSeconds(-i), body: body));
        var trash = Enumerable.Range(1, 2000).Select(i => V2Entry($"t{i}", Start.AddSeconds(-i), trashedAt: Start.AddSeconds(-i), body: body));
        WriteVersion2(inbox.Concat(trash), []);

        // 和程式裡一樣真的在背景寫，量到的才包含背景寫檔搶 CPU 和鎖的時間
        var store = new NotificationStore(FilePath, _secrets, _time);
        Assert.Equal(4000, store.Items.Count);
        var watch = new System.Diagnostics.Stopwatch();

        var total = TimeSpan.Zero;
        for (var i = 1; i <= 10; i++)
        {
            watch.Restart();
            Assert.True(store.MarkRead("mail", $"i{i}"));
            total += watch.Elapsed;
        }

        // 不然背景寫檔可能在測試刪掉資料夾之後才寫，又把資料夾建回來
        store.SavePending();

        var average = total.TotalMilliseconds / 10;
        TestContext.Current.SendDiagnosticMessage($"MarkRead 平均 {average:F1} ms");
        Assert.True(average < 100, $"MarkRead 平均 {average:F1} ms。");
    }

    // 檔案的位置變成資料夾，寫檔會馬上失敗，不用等
    private void BlockTheFile() => WhenNobodyHoldsTheFile(() =>
    {
        File.Delete(FilePath);
        return Directory.CreateDirectory(FilePath);
    });

    private void UnblockTheFile() => Directory.Delete(FilePath);

    // 收件夾有 1 到 4，標 1 已讀，在另一個執行緒上背景寫這一次，停在寫檔的一半。回傳在寫的那個執行緒
    private Aside HoldTheNextBackgroundWrite(NotificationStore store)
    {
        for (var i = 1; i <= 4; i++) store.Add("mail", Mail(i));
        _held.Hold();
        Assert.True(store.MarkRead("mail", "1"));

        var writing = new Aside(_background.RunNext);
        _held.WaitUntilWriting();
        return writing;
    }

    // 第 2 版檔案的一則。號碼和時間都由呼叫的人給，才能直接寫出收件夾和回收桶各 2000 則的檔案
    private static string V2Entry(
        string id, DateTimeOffset receivedAt, bool isRead = false, DateTimeOffset? inboxSince = null, DateTimeOffset? trashedAt = null, string body = "主旨")
    {
        var trashed = trashedAt is { } time ? $"\"{time:O}\"" : "null";
        return $$"""
            {
              "ConnectionId": "mail",
              "Item": {
                "Id": "{{id}}", "Title": "寄件人", "Body": "{{body}}", "Time": "2026-12-03T09:00:00+00:00",
                "OpenUri": "https://mail.example.com/", "Kind": { "Unit": "封", "Name": "新信" }, "IsCatchUp": false, "HoldFor": "00:00:00"
              },
              "ReceivedAt": "{{receivedAt:O}}", "IsRead": {{(isRead ? "true" : "false")}}, "InboxSince": "{{inboxSince ?? receivedAt:O}}", "TrashedAt": {{trashed}}
            }
            """;
    }

    private void WriteVersion2(IEnumerable<string> entries, IEnumerable<string> receivedIds)
    {
        var ids = receivedIds.Select(id => $"\"{id}\"");
        WriteEncrypted($$"""{ "Version": 2, "Items": [{{string.Join(',', entries)}}], "Received": { "mail": [{{string.Join(',', ids)}}] } }""");
    }

    // 第 1 版檔案的內容，新的在前
    private void WriteVersion1(params (string ConnectionId, string Id, DateTimeOffset ReceivedAt)[] items)
    {
        var entries = items.Select(i => $$"""
            {
              "ConnectionId": "{{i.ConnectionId}}",
              "Item": {
                "Id": "{{i.Id}}", "Title": "寄件人 {{i.Id}}", "Body": "主旨 {{i.Id}}", "Time": "2026-12-03T10:00:00+00:00",
                "OpenUri": "https://mail.example.com/?id={{i.Id}}", "Kind": { "Unit": "封", "Name": "新信" }, "IsCatchUp": false
              },
              "ReceivedAt": "{{i.ReceivedAt:O}}"
            }
            """);
        var received = items.GroupBy(i => i.ConnectionId).Select(g => $"\"{g.Key}\": [{string.Join(',', g.Reverse().Select(i => $"\"{i.Id}\""))}]");
        WriteEncrypted($$"""{ "Version": 1, "Items": [{{string.Join(',', entries)}}], "Received": { {{string.Join(',', received)}} } }""");
    }

    private EncryptedFile EncryptedFile() => new(FilePath, "notifications", SecretKey.GetOrCreate(_secrets, "store-key"));

    private void WriteEncrypted(string content) => EncryptedFile().Write(Encoding.UTF8.GetBytes(content));

    // 一則一則加要寫 1000 次檔案，所以直接寫好。號碼小的比較早收到
    private void WriteItems(int count)
    {
        var items = Enumerable.Range(1, count).Reverse().Select(i => $$"""
            {
              "ConnectionId": "mail",
              "Item": {
                "Id": "{{i}}", "Title": "寄件人", "Body": "主旨", "Time": "2026-12-03T09:00:00+00:00",
                "OpenUri": "https://mail.example.com/", "Kind": { "Unit": "封", "Name": "新信" }, "IsCatchUp": false, "HoldFor": "00:00:00"
              },
              "ReceivedAt": "{{Start.AddSeconds(i - count):O}}"
            }
            """);
        var ids = Enumerable.Range(1, count).Select(i => $"\"{i}\"");
        WriteEncrypted($$"""{ "Version": 1, "Items": [{{string.Join(',', items)}}], "Received": { "mail": [{{string.Join(',', ids)}}] } }""");
    }

    private void WriteReceived(string connectionId, IEnumerable<string> ids, bool keepItems = false)
    {
        var content = keepItems
            ? JsonNode.Parse(EncryptedFile().Read())!
            : JsonNode.Parse("""{ "Version": 1, "Items": [], "Received": {} }""")!;
        content["Received"]![connectionId] = new JsonArray([.. ids.Select(id => (JsonNode)id)]);
        WriteEncrypted(content.ToJsonString());
    }

    private static string LongMessageId { get; } = $"<message-{new string('0', 200)}@mail.example.com>";

    private List<string> ReadReceived(string connectionId) =>
        [.. JsonNode.Parse(EncryptedFile().Read())!["Received"]![connectionId]!.AsArray().Select(id => (string)id!)];

    // 排進背景的工作先放著，由測試決定什麼時候做、在哪個執行緒上做
    private sealed class Background
    {
        private readonly ConcurrentQueue<Action> _work = new();

        public int Waiting => _work.Count;

        public void Add(Action work) => _work.Enqueue(work);

        // 做的時候又排進來的也一起做
        public void Run()
        {
            while (_work.TryDequeue(out var work)) work();
        }

        public void RunNext()
        {
            Assert.True(_work.TryDequeue(out var work), "沒有排進背景的工作。");
            work();
        }
    }

    // Hold 之後的下一次寫檔停在一半，等 Release 才寫。停著的時候還拿著寫檔的鎖，和寫一個很大的檔案一樣
    private sealed class HeldWrite
    {
        private readonly ManualResetEventSlim _writing = new();
        private readonly ManualResetEventSlim _released = new();
        private int _isHeld;

        public void Hold() => Volatile.Write(ref _isHeld, 1);

        public void Write(Action write)
        {
            if (Interlocked.Exchange(ref _isHeld, 0) == 1)
            {
                _writing.Set();

                // 比 Aside.Join 等得久。Join 等不到的時候寫檔一定還停著，才分得出是在等寫檔
                if (!_released.Wait(Patience * 2)) throw new TimeoutException("停在一半的寫檔一直沒有放行。");
            }

            write();
        }

        public void WaitUntilWriting() => Assert.True(_writing.Wait(Patience), "一直沒有開始寫檔。");

        public void Release() => _released.Set();
    }

    // 在另一個執行緒上做，測試的執行緒才能看它有沒有停下來等
    private sealed class Aside
    {
        private readonly Thread _thread;
        private ExceptionDispatchInfo? _error;

        public Aside(Action act)
        {
            _thread = new Thread(() =>
            {
                try
                {
                    act();
                }
                catch (Exception ex)
                {
                    _error = ExceptionDispatchInfo.Capture(ex);
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        // 鎖沒辦法問有誰在等，所以看執行緒：做完了就是沒有卡住，停下來等就是卡住了
        public bool IsStuck()
        {
            Assert.True(
                SpinWait.SpinUntil(() => !_thread.IsAlive || (_thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, Patience),
                "一直在跑，沒有做完，也沒有停下來等。");
            return _thread.IsAlive;
        }

        // 在那個執行緒上失敗的話，從這裡丟出來
        public void Join()
        {
            Assert.True(_thread.Join(Patience), "一直沒有做完。");
            _error?.Throw();
        }
    }

    private sealed class SlowCollection(IReadOnlyCollection<StoredItem> items, Action onRead) : IReadOnlyCollection<StoredItem>
    {
        public int Count => items.Count;

        public IEnumerator<StoredItem> GetEnumerator()
        {
            onRead();
            return items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ForgetfulSecretStore : ISecretStore
    {
        public string? Read(string name) => null;

        public void Write(string name, string value)
        {
        }

        public void Delete(string name)
        {
        }

        public void DeleteStartingWith(string prefix)
        {
        }
    }
}
