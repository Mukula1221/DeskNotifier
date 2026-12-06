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

    public void Dispose() => WhenNobodyHoldsTheFile(() =>
    {
        _folder.Delete(recursive: true);
        return true;
    });

    private string FilePath => Path.Combine(_folder.FullName, "notifications.dat");

    private string BrokenPath => Path.Combine(_folder.FullName, "notifications.broken.dat");

    // 每呼叫一次就是重開一次程式
    private NotificationStore Open() => new(FilePath, _secrets, _time);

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

    private static NotificationItem Mail(string id, TimeSpan holdFor = default, bool isCatchUp = false) => new(
        id, $"寄件人 {id}", $"主旨 {id}", Start, new Uri($"https://mail.example.com/?id={Uri.EscapeDataString(id)}"), new NotificationKind("封", "新信"), isCatchUp)
    {
        HoldFor = holdFor,
    };

    private static NotificationItem Mail(int number) => Mail($"{number}");

    private static IEnumerable<string> Ids(NotificationStore store) => store.Items.Select(i => i.Item.Id);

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
        Assert.Equal([new("chat", Mail("chat-1"), Start.AddHours(1)), new("mail", item, Start)], again.Items);
        Assert.True(item.Time.EqualsExact(again.Items[1].Item.Time));
    }

    [Fact]
    public void SameItem_IsAddedOnce()
    {
        var store = Open();

        Assert.True(store.Add("mail", Mail("1")));
        Assert.False(store.Add("mail", Mail("1") with { Title = "改過的標題" }));

        Assert.Equal([new("mail", Mail("1"), Start)], store.Items);
    }

    [Fact]
    public void SeenItem_IsNotAddedAgain_AfterRestart()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        Assert.True(store.Remove("mail", "1"));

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
        store.Remove(store.Items);
        Assert.Empty(store.Items);

        var again = Open();

        Assert.Empty(again.Items);
        Assert.False(again.Add("mail", Mail("1")));
        Assert.False(again.Add("chat", Mail("2")));
    }

    // 使用者按「全部看過了」的瞬間剛到的，畫面上還沒有，不能跟著不見
    [Fact]
    public void Remove_OfManyItems_KeepsTheOthers()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        store.Add("chat", Mail("3"));
        var shown = store.Items;
        store.Add("mail", Mail("3"));
        store.Add("chat", Mail("1"));

        store.Remove(shown);

        Assert.Equal([("chat", "1"), ("mail", "3")], store.Items.Select(i => (i.ConnectionId, i.Item.Id)));
        Assert.Equal(store.Items, Open().Items);
    }

    // 畫面上的那一份可能是早一點拿到的。時鐘調過之後，清單裡同一則的 VisibleAt 已經不一樣
    [Fact]
    public void Remove_OfManyItems_FindsThemByTheirIds()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        var shown = store.Items[0] with { VisibleAt = Start.AddDays(1), Item = Mail("1") with { Title = "別的標題" } };

        store.Remove([shown]);

        Assert.Empty(store.Items);
    }

    [Fact]
    public void Remove_OfManyItems_WritesOnce()
    {
        var store = Open();
        for (var i = 1; i <= 5; i++) store.Add("mail", Mail(i));
        var written = File.ReadAllBytes(FilePath);

        // 每次寫檔的內容都不一樣，因為加密的 nonce 會換
        store.Remove([]);
        store.Remove([new UnseenItem("chat", Mail(1), Start), new UnseenItem("mail", Mail(6), Start)]);
        Assert.Equal(written, File.ReadAllBytes(FilePath));
        Assert.Equal(5, store.Items.Count);

        // 寫不進去的次數就是寫的次數
        var writes = 0;
        store.SaveFailed += _ => writes++;
        BlockTheFile();
        store.Remove(store.Items);
        Assert.Equal(1, writes);
    }

    // 傳進來的清單可能要等畫面執行緒才數得完，畫面執行緒可能正在等這裡
    [Fact]
    public void Remove_OfManyItems_ReadsThemOutsideTheLock()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        var isFree = false;

        store.Remove(new SlowCollection(store.Items, () => isFree = Task.Run(() => store.Remove("mail", "unknown")).Wait(Patience)));

        Assert.True(isFree);
        Assert.Empty(store.Items);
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
        Assert.Empty(Open().Items);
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
    public void Items_OlderThan30Days_AreDropped()
    {
        // 內容的時間不影響，看的是什麼時候收到
        var store = Open();
        store.Add("mail", Mail("old") with { Time = Start.AddDays(-365) });

        _time.Advance(TimeSpan.FromDays(30));
        Assert.Equal(["old"], Ids(Open()));
        store.Add("mail", Mail("day-30"));
        Assert.Equal(["day-30", "old"], Ids(store));

        _time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(["day-30"], Ids(Open()));
        store.Add("mail", Mail("day-31") with { Time = Start.AddDays(-365) });
        Assert.Equal(["day-31", "day-30"], Ids(store));

        // 只是不再列出來，還是收過了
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

        Assert.Equal(new UnseenItem("mail", item, Start.AddSeconds(3)), store.Items[1]);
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

        UnseenItem other = new("chat", Mail("other"), Start);
        Assert.Equal(isKept ? [new("mail", item, Start), other] : [other], store.Items);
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

        Assert.Equal([new(connectionId, item, Start)], Open().Items);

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
    [InlineData("""{ "Version": 2, "Items": [], "Received": {} }""")]
    [InlineData("""{ "Version": 7, "Items": "整個換了一種存法" }""")]
    public void FileFromANewerVersion_IsNotTouched(string content)
    {
        WriteEncrypted(content);
        var before = File.ReadAllBytes(FilePath);

        var error = Assert.Throws<NotSupportedException>(Open);

        Assert.Contains("請更新 Desk Notifier", error.Message);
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
        Assert.Equal([new("mail", Mail("2"), Start.AddHours(-1))], store.Items);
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
    public void MoreThan1000Items_DropTheOldest()
    {
        WriteItems(1000);
        var store = Open();
        Assert.Equal(1000, store.Items.Count);

        Assert.True(store.Add("chat", Mail("new")));

        // 1 是最舊的，拿掉之後還是收過
        Assert.Equal(1000, store.Items.Count);
        Assert.Equal("new", store.Items[0].Item.Id);
        Assert.Equal("2", store.Items[^1].Item.Id);
        Assert.Equal(store.Items, Open().Items);
        Assert.False(store.Add("mail", Mail(1)));
    }

    // 時間往回調之後收到的，不能被以前收到的擠掉
    [Fact]
    public void NewItems_AreKept_WhenTheListIsFullAndTheClockWasSetBack()
    {
        WriteItems(1000);
        _time.AdjustTime(Start.AddDays(-1));
        var store = Open();

        Assert.True(store.Add("chat", Mail("new-1")));
        Assert.True(store.Add("chat", Mail("new-2")));

        Assert.Equal(1000, store.Items.Count);
        Assert.Equal(["new-2", "new-1", "1000"], Ids(store).Take(3));
        Assert.Equal("3", store.Items[^1].Item.Id);
    }

    [Fact]
    public void Last2000Ids_AreRemembered_ForEachConnection()
    {
        WriteReceived("mail", Enumerable.Range(1, 2000).Select(i => $"{i}"));
        var store = Open();
        Assert.False(store.Add("mail", Mail(1)));

        // 1 剛剛又送了一次，所以現在最久沒有收到的是 2。別的連線收到的不影響
        Assert.True(store.Add("chat", Mail("new")));
        Assert.True(store.Add("mail", Mail("new")));
        store.Remove(store.Items);

        var again = Open();
        Assert.False(again.Add("mail", Mail(1)));
        Assert.False(again.Add("mail", Mail(3)));
        Assert.False(again.Add("mail", Mail("new")));
        Assert.True(again.Add("mail", Mail(2)));
    }

    // 很久沒看的那一則，Id 已經不在最近的 2000 個裡面，再送來還是不能變成兩則
    [Fact]
    public void ItemStillInTheList_IsNotAddedAgain_EvenIfItsIdWasForgotten()
    {
        var store = Open();
        store.Add("mail", Mail("unseen"));
        var waiting = store.Items;
        WriteReceived("mail", Enumerable.Range(1, 2000).Select(i => $"{i}"), keepItems: true);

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

        Assert.True(new FileInfo(FilePath).Length < 1000);
        Assert.False(Open().Add("mail", Mail("1") with { Id = longId }));
        Assert.True(Open().Add("mail", Mail("1") with { Id = longId + "y" }));
    }

    // 太長的 Id 記的是 SHA-256。別人知道是哪一封的話，不能先寄一封 Id 剛好是那個 SHA-256 的信，讓那一封不跳
    [Fact]
    public void Id_ThatLooksLikeARememberedLongId_IsDifferent()
    {
        var longId = new string('x', 201);
        var store = Open();
        store.Add("mail", Mail("1") with { Id = longId });
        store.Remove(store.Items);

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
            Assert.Equal([new("mail", Mail("locked"), Start), .. saved], store.Items);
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
        Assert.Equal(1, failed);
        store.Remove([store.Items[0]]);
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

        Assert.Equal(["1"], Ids(Open()));
    }

    public static TheoryData<string, Action<NotificationStore>> CallsThatChangeNothing => new()
    {
        { "送過的", store => Assert.False(store.Add("mail", Mail("seen"))) },
        { "沒有的 Id", store => Assert.False(store.Remove("mail", "unknown")) },
        { "沒有的幾則", store => store.Remove([new UnseenItem("mail", Mail("unknown"), Start)]) },
        { "沒有的連線", store => store.ForgetConnection("unknown") },
    };

    // 別的程式一直開著檔案的話，每寫一次要等 0.2 秒。插件重送 50 則舊的，就會卡住 10 秒
    [Theory]
    [MemberData(nameof(CallsThatChangeNothing))]
    public void CallThatChangesNothing_DoesNotWrite_AfterAFailedSave(string name, Action<NotificationStore> call)
    {
        var store = Open();
        store.Add("mail", Mail("seen"));
        store.Remove("mail", "seen");
        var failed = 0;
        store.SaveFailed += _ => failed++;
        BlockTheFile();
        Assert.True(store.Add("mail", Mail("1")));

        call(store);
        Assert.True(failed == 1, $"{name} 又寫了一次。");
        UnblockTheFile();
        call(store);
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

    // 檔案的位置變成資料夾，寫檔會馬上失敗，不用等
    private void BlockTheFile() => WhenNobodyHoldsTheFile(() =>
    {
        File.Delete(FilePath);
        return Directory.CreateDirectory(FilePath);
    });

    private void UnblockTheFile() => Directory.Delete(FilePath);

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

    private List<string> ReadReceived(string connectionId) =>
        [.. JsonNode.Parse(EncryptedFile().Read())!["Received"]![connectionId]!.AsArray().Select(id => (string)id!)];

    private sealed class SlowCollection(IReadOnlyCollection<UnseenItem> items, Action onRead) : IReadOnlyCollection<UnseenItem>
    {
        public int Count => items.Count;

        public IEnumerator<UnseenItem> GetEnumerator()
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
