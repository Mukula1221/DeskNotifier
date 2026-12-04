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

    public void Dispose() => _folder.Delete(recursive: true);

    private string FilePath => Path.Combine(_folder.FullName, "notifications.dat");

    private string BrokenPath => Path.Combine(_folder.FullName, "notifications.broken.dat");

    // 每呼叫一次就是重開一次程式
    private NotificationStore Open() => new(FilePath, _secrets, _time);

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
        store.RemoveAll();
        Assert.Empty(store.Items);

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

    // 電腦的時間錯了，校正之後往回跳
    [Fact]
    public void Items_StayInOrder_WhenTheClockIsSetBack()
    {
        var store = Open();
        store.Add("mail", Mail("1"));

        var earlier = new NotificationStore(FilePath, _secrets, new FakeTimeProvider(Start.AddHours(-8)));
        earlier.Add("mail", Mail("2"));

        Assert.Equal(["1", "2"], Ids(earlier));
        Assert.Equal(["1", "2"], Ids(Open()));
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

    // 插件可能給任何網址，要不要打開由別的地方決定。存得進去但讀不回來的話，整份清單會被當成壞掉
    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("file:///c:/x")]
    [InlineData(@"c:\x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://chat.example.com@evil.example/")]
    public void ItemWithAStrangeAddress_DoesNotBreakTheFile(string address)
    {
        var item = Mail("1") with { OpenUri = new Uri(address, UriKind.RelativeOrAbsolute) };
        Open().Add("mail", item);

        var again = Open();

        Assert.False(again.WasBroken);
        Assert.Equal([new("mail", item, Start)], again.Items);
    }

    [Fact]
    public void LostKey_StartsOver_AndKeepsTheOldFile()
    {
        Open().Add("mail", Mail("1"));
        var old = File.ReadAllBytes(FilePath);

        var store = new NotificationStore(FilePath, new MemorySecretStore(), _time);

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

        Assert.True(Open().WasBroken);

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
    public void ContentThatMakesNoSense_CountsAsBroken(string content)
    {
        WriteEncrypted(content);

        var store = Open();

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

    // 時間往回調之後收到的，收到的時間比清單裡的都早，但是使用者還沒有看過
    [Fact]
    public void NewItem_IsKept_WhenTheListIsFullAndTheClockWasSetBack()
    {
        WriteItems(1000);
        var store = new NotificationStore(FilePath, _secrets, new FakeTimeProvider(Start.AddDays(-1)));

        Assert.True(store.Add("chat", Mail("new")));

        Assert.Equal(1000, store.Items.Count);
        Assert.Contains("new", Ids(store));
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
        store.RemoveAll();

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
        var longId = new string('x', 100_000);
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
        store.RemoveAll();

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
        store.Add("mail", Mail("1"));
        Assert.Empty(errors);

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(store.Add("mail", Mail("2")));
            Assert.Equal(["2", "1"], Ids(store));
            Assert.True(Assert.Single(errors) is IOException or UnauthorizedAccessException);
            Assert.DoesNotContain("主旨", errors[0].ToString());
            Assert.Equal(["1"], Ids(Open()));
        }

        Assert.True(store.Add("mail", Mail("3")));

        Assert.Single(errors);
        Assert.Equal(["3", "2", "1"], Ids(Open()));
    }

    // 資料夾的位置變成檔案，每一個方法都存不進去
    [Fact]
    public void EveryChange_ReportsASaveThatFails()
    {
        var store = Open();
        store.Add("mail", Mail("1"));
        store.Add("mail", Mail("2"));
        var failed = 0;
        store.SaveFailed += _ => failed++;
        File.Delete(FilePath);
        Directory.CreateDirectory(FilePath);

        Assert.True(store.Remove("mail", "1"));
        Assert.Equal(1, failed);
        store.RemoveAll();
        Assert.Equal(2, failed);
        store.ForgetConnection("mail");
        Assert.Equal(3, failed);

        Assert.Empty(store.Items);
        Assert.True(store.Add("mail", Mail("1")));
        Assert.Equal(4, failed);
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

    private sealed class ForgetfulSecretStore : ISecretStore
    {
        public string? Read(string name) => null;

        public void Write(string name, string value)
        {
        }

        public void Delete(string name)
        {
        }
    }
}
