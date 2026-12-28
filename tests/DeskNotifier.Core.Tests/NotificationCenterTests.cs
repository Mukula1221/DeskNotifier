using DeskKit.Core.Secrets;
using DeskKit.Core.Toasts;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed partial class NotificationCenterTests : IDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly DateTimeOffset Start = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private static readonly PluginInfo MailPlugin = Plugin("mail", "信箱");
    private static readonly PluginInfo ChatPlugin = Plugin("chat", "聊天室");
    private static readonly PluginInfo WikiPlugin = Plugin("wiki", "文件");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly MemorySecretStore _secrets = new();
    private readonly FakeTimeProvider _time = new(Start);

    private readonly List<string> _opened = [];
    private readonly List<string> _read = [];
    private readonly List<string> _statusRequests = [];
    private int _listRequests;
    private int _changes;
    private int _published;

    private FakeToastService _toasts = null!;
    private NotificationStore _store = null!;
    private NotificationCenter _center = null!;

    public NotificationCenterTests() => Open();

    public void Dispose()
    {
        _center.Dispose();
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            _folder.Delete(recursive: true);
            return true;
        });
    }

    private string FilePath => Path.Combine(_folder.FullName, "notifications.dat");

    private void Open()
    {
        _toasts = new FakeToastService();
        _store = NotificationStoreTests.WhenNobodyHoldsTheFile(() => new NotificationStore(FilePath, _secrets, _time, NotificationStoreTests.RunNow));
        _center = new NotificationCenter(_store, _toasts, _time);
        _center.OpenRequested += address => _opened.Add(address.OriginalString);
        _center.ReadRequested += (connectionId, itemId) => _read.Add($"{connectionId} {itemId}");
        _center.ListRequested += () => _listRequests++;
        _center.StatusRequested += _statusRequests.Add;
        _center.Changed += () => _changes++;
    }

    // 重開程式。ToastService 不記得上次跳過哪些，所以也是新的
    private void Restart()
    {
        _center.Dispose();
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            Exception? error = null;
            _store.SaveFailed += ex => error = ex;
            _store.SavePending();
            return error is null ? true : throw error;
        });
        Open();
    }

    private static PluginInfo Plugin(string id, string name) => new(id, name, "說明", new Version(1, 0), new Version(1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");

    private static NotificationItem Mail(int number) => new(
        $"{number}", $"寄件人 {number}", $"主旨 {number}", Start, new Uri($"https://mail.example.com/{number}"), new NotificationKind("封", "新信"), IsCatchUp: false);

    private static NotificationItem Chat(int number) => new(
        $"{number}", $"同事 {number}", $"訊息 {number}", Start, new Uri($"https://chat.example.com/{number}"), new NotificationKind("則", "私訊"), IsCatchUp: false);

    private void PublishMail(params int[] numbers)
    {
        foreach (var number in numbers) _center.Publish("mail", MailPlugin.Name, Mail(number));
    }

    private void Publish(PluginInfo plugin, int count, bool isCatchUp)
    {
        for (var i = 0; i < count; i++)
        {
            var item = plugin == MailPlugin ? Mail(++_published) : Chat(++_published);
            _center.Publish(plugin.Id, plugin.Name, item with { IsCatchUp = isCatchUp });
        }
    }

    private void StartCatchUp(params PluginInfo[] plugins)
    {
        foreach (var plugin in plugins) _center.CatchUpStarted(plugin.Id, plugin.Name);
    }

    private void Advance(double seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

    private IEnumerable<string> VisibleIds => _toasts.Visible.Select(t => t.Id);

    private IEnumerable<string> UnseenIds => _center.Inbox.Where(i => !i.IsRead).Select(i => $"{i.ConnectionId} {i.Item.Id}");

    private static readonly ToastButton OpenButton = new("open", "打開網頁");
    private static readonly ToastButton ReadButton = new("read", "標成已讀");
    private static readonly ToastButton SnoozeButton = new("snooze", "稍後提醒");

    // 單則的通知都有這三個按鈕，網址不能安全打開的沒有「打開網頁」
    private static Toast ItemToast(string id, string title, string body) => new(id, title, body) { Buttons = [OpenButton, ReadButton, SnoozeButton] };

    [Fact]
    public void LiveItem_ShowsAtOnce()
    {
        PublishMail(1);

        Assert.Equal(ItemToast("item|mail|1", "信箱：寄件人 1", "主旨 1"), Assert.Single(_toasts.Visible));
        Assert.Equal(new StoredItem("mail", Mail(1), Start, false, Start, null), Assert.Single(_center.Inbox));
        Assert.Equal(1, _changes);
    }

    [Fact]
    public void SameItemTwice_ShowsOnce()
    {
        PublishMail(1);
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Title = "改過的標題" });
        _center.MarkRead("mail", "1");
        PublishMail(1);

        Assert.Equal(1, _toasts.ShownCount);
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(2, _changes);
    }

    // 用看不見的字元可以讓 photo + U+202E + gpj.exe 看起來像圖片
    [Fact]
    public void StrangeCharactersInTheTitle_AreRemoved()
    {
        _center.Publish("mail", "信\u200B箱\u0007", Mail(1) with
        {
            Title = "photo\u202Egpj.exe\u0000\r\n第二行", Body = "a\u2066b\u0001", Kind = new NotificationKind("\u202E封", "新\u0000信"),
        });

        var item = Assert.Single(_center.Inbox).Item;
        Assert.Equal(("photogpj.exe 第二行", "ab", new NotificationKind("封", "新信")), (item.Title, item.Body, item.Kind));
        Assert.Equal(ItemToast("item|mail|1", "信箱：photogpj.exe 第二行", "ab"), Assert.Single(_toasts.Visible));
    }

    // 插件可以讓內文分兩行，例如 Mail2000 的主旨和信件內文開頭
    [Fact]
    public void Body_KeepsTheFirstLineBreak()
    {
        _center.Publish("mail", "信箱", Mail(1) with { Body = "主旨\r\n\r\n內文第一行\n內文第二行" });

        Assert.Equal("主旨\n內文第一行 內文第二行", Assert.Single(_center.Inbox).Item.Body);
        Assert.Equal("主旨\n內文第一行 內文第二行", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void LongTexts_AreShortened()
    {
        var text = new string('字', 100_000);
        _center.Publish("mail", text, Mail(1) with { Title = text, Body = text, Kind = new NotificationKind(text, text) });

        var item = Assert.Single(_center.Inbox).Item;
        Assert.Equal((200, 1000, 10, 30), (item.Title.Length, item.Body.Length, item.Kind.Unit.Length, item.Kind.Name.Length));
        Assert.Equal($"{new string('字', 49)}…：{item.Title}", Assert.Single(_toasts.Visible).Title);
    }

    // 標題整段都是看不見的字元。空的通知看不出是什麼，清單裡的空白一行也是
    [Fact]
    public void TextWithNothingVisible_IsReplaced()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Title = "\u202E \u200B" });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { Title = "", Kind = new NotificationKind("\u200B", "\u202E") });

        Assert.Equal(["信箱：新信", "信箱：通知"], _toasts.Visible.Select(t => t.Title));
        Assert.Equal(["通知", "新信"], _center.Inbox.Select(i => i.Item.Title));
        Assert.Equal(new NotificationKind("則", "通知"), _center.Inbox[0].Item.Kind);
    }

    [Fact]
    public void PluginWithoutAName_StillShowsItsItems()
    {
        _center.Publish("mail", "\u202E", Mail(1));
        _center.HideContent = true;
        _center.Publish("mail", "\u202E", Mail(2));

        Assert.Equal(["show item|mail|1", "withdraw item|mail|1", "show item|mail|2"], _toasts.Calls);
        Assert.Equal(ItemToast("item|mail|2", "Desk Notifier", "1 封新信"), Assert.Single(_toasts.Visible));
    }

    [Fact]
    public void RejectedItem_ChangesNothing()
    {
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", MailPlugin.Name, Mail(1) with { Id = "" }));
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", MailPlugin.Name, Mail(1) with { Title = null! }));
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", MailPlugin.Name, Mail(1) with { Kind = null! }));
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", MailPlugin.Name, Mail(1) with { Kind = new(null!, "新信") }));
        var error = Assert.Throws<ArgumentException>(() => _center.Publish("mail", MailPlugin.Name, Mail(1) with
        {
            Title = "secret", Body = "secret", OpenUri = new Uri("https://example.com/secret" + new string('x', 50_000)),
        }));
        Assert.Throws<ArgumentNullException>(() => _center.Publish("mail", MailPlugin.Name, null!));
        Assert.Throws<ArgumentNullException>(() => _center.Publish("mail", null!, Mail(1)));

        Assert.DoesNotContain("secret", error.ToString());
        Assert.Equal(0, _center.UnreadCount);
        Assert.Empty(_toasts.Calls);
        Assert.Equal(0, _changes);

        PublishMail(1);
        Assert.Single(_toasts.Visible);
    }

    [Fact]
    public void ToString_HasNoContent()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Title = "secret", Body = "secret" });

        Assert.All([$"{_center}", $"{_center.Inbox}", $"{_center.Inbox[0]}"], text => Assert.DoesNotContain("secret", text));
    }

    [Fact]
    public void HeldItem_ShowsAfterTheHold()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(0, _changes);

        Advance(2.999);
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);

        Advance(0.001);
        Assert.Single(_toasts.Visible);
        Assert.Single(_center.Inbox);
        Assert.Equal(1, _changes);

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void HeldItem_ReadMeanwhile_NeverShows()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        Advance(2);
        _center.MarkRead("chat", "1");
        Advance(5);

        Assert.Equal(0, _toasts.ShownCount);
        Assert.Empty(_center.Inbox);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void HoldFor_IsAtMostOneMinute()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.MaxValue });
        Advance(59);
        Assert.Equal(0, _center.UnreadCount);

        Advance(1);
        Assert.Single(_center.Inbox);
        Assert.Single(_toasts.Visible);
    }

    // 停掉 timer 的瞬間時間剛好到了，callback 已經在路上，收不回來
    [Fact]
    public void TimersStoppedTooLate_DoNothing()
    {
        var time = new UnstoppableTimeProvider();
        var store = new NotificationStore(Path.Combine(_folder.FullName, "other.dat"), _secrets, time, NotificationStoreTests.RunNow);
        using var center = new NotificationCenter(store, _toasts, time);
        center.CatchUpStarted("mail", MailPlugin.Name);
        center.CatchUpStarted("chat", ChatPlugin.Name);

        center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        center.MarkRead("chat", "1");
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Empty(_toasts.Calls);
        Assert.Equal(0, center.UnreadCount);

        // 第一次補漏 20 秒就跳了。第二次從第 25 秒開始等，不能在第 30 秒被第一次的 timer 結束
        CatchUp(2, 3);
        time.Advance(TimeSpan.FromSeconds(20));
        center.CatchUpFinished("chat");
        Assert.Equal(1, _toasts.ShownCount);
        center.CatchUpStarted("wiki", WikiPlugin.Name);
        time.Advance(TimeSpan.FromSeconds(5));
        CatchUp(4, 5);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(1, _toasts.ShownCount);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, _toasts.ShownCount);

        center.Publish("chat", ChatPlugin.Name, Chat(6) with { HoldFor = TimeSpan.FromSeconds(3) });
        CatchUp(7, 8);
        center.Dispose();
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(2, _toasts.ShownCount);

        void CatchUp(params int[] numbers)
        {
            foreach (var number in numbers) center.Publish("mail", MailPlugin.Name, Mail(number) with { IsCatchUp = true });
            center.CatchUpFinished("mail");
        }
    }

    // 電腦的時間往回校正之後，VisibleAt 又在未來了
    [Fact]
    public void ClockSetBack_DoesNotHideOrRepeatAnything()
    {
        var held = TimeSpan.FromSeconds(3);
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = held });
        Advance(3);
        _center.Publish("chat", ChatPlugin.Name, Chat(2) with { HoldFor = held });
        Advance(1);

        _time.AdjustTime(Start.AddHours(-8));
        Assert.Equal(["chat 1"], UnseenIds);

        // 還在等的照原本的時間跳，不會等 8 小時
        Advance(2);
        Assert.Equal(["chat 2", "chat 1"], UnseenIds);
        Assert.Equal(["show item|chat|1", "show item|chat|2"], _toasts.Calls);

        // 新的一則會讓 NotificationStore 重新算每一則的 VisibleAt
        _center.Publish("mail", MailPlugin.Name, Mail(3));
        Assert.True(_store.Items[^1].VisibleAt > _time.GetUtcNow());
        Assert.Equal(["mail 3", "chat 2", "chat 1"], UnseenIds);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(3, _toasts.ShownCount);
    }

    [Fact]
    public void HeldItem_IsWaitedForAgain_AfterARestart()
    {
        PublishMail(1);
        _center.Publish("chat", ChatPlugin.Name, Chat(2) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.Publish("chat", ChatPlugin.Name, Chat(3) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.Publish("chat", ChatPlugin.Name, Chat(4) with { HoldFor = TimeSpan.FromSeconds(30) });
        Advance(10);

        Restart();
        Assert.Equal(["mail 1"], UnseenIds);
        _center.MarkRead("chat", "3");
        Advance(19);
        Assert.Equal(["mail 1"], UnseenIds);

        // 已經看得到的不會再跳一次。插件還沒送過東西，所以不知道名稱
        Advance(1);
        Assert.Equal(["chat 4", "chat 2", "mail 1"], UnseenIds);
        Assert.Equal([ItemToast("item|chat|2", "同事 2", "訊息 2"), ItemToast("item|chat|4", "同事 4", "訊息 4")], _toasts.Visible.OrderBy(t => t.Id));
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, _toasts.ShownCount);
    }

    [Theory]
    [InlineData(false, "聊天室：同事 1", "訊息 1")]
    [InlineData(true, "聊天室", "1 則私訊")]
    public void HeldItem_AfterARestart_ShowsThePluginName(bool isHidden, string title, string body)
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(30) });
        Restart();
        _center.HideContent = isHidden;

        _center.CatchUpStarted("chat", "聊\u200B天室\u202E");
        Assert.Empty(_toasts.Calls);
        Advance(30);

        Assert.Equal(ItemToast("item|chat|1", title, body), Assert.Single(_toasts.Visible));
    }

    // 關掉程式之後過了很久，或關掉的時候已經看得到，都不用再跳
    [Fact]
    public void ItemsThatAreAlreadyVisible_AreNotShownAgain_AfterARestart()
    {
        PublishMail(1, 2);
        _center.Publish("chat", ChatPlugin.Name, Chat(3) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.Publish("mail", MailPlugin.Name, Mail(4) with { IsCatchUp = true });
        _time.Advance(TimeSpan.FromHours(1));

        Restart();
        _time.Advance(TimeSpan.FromHours(1));
        _center.CatchUpFinished("mail");

        Assert.Equal(["mail 4", "chat 3", "mail 2", "mail 1"], UnseenIds);
        Assert.Empty(_toasts.Calls);
    }

    // 時間在讀完清單之後才往回校正。照 VisibleAt 等的話要等 8 小時
    [Fact]
    public void HeldItem_WaitsAtMostOneMinute_AfterARestart_EvenIfTheClockIsWrong()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.Dispose();
        _time.AdjustTime(Start.AddHours(-8));
        _toasts = new FakeToastService();
        _center = new NotificationCenter(_store, _toasts, _time);

        Advance(59);
        Assert.Equal(0, _center.UnreadCount);
        Advance(1);
        Assert.Single(_center.Inbox);
        Assert.Single(_toasts.Visible);
    }

    [Fact]
    public void FourthItemWithin10Seconds_ReplacesTheFirstThree()
    {
        PublishMail(1, 2, 3);
        Assert.Equal(["item|mail|1", "item|mail|2", "item|mail|3"], VisibleIds);

        PublishMail(4);
        Assert.Equal(new Toast("burst|mail", "信箱", "有 4 則新通知"), Assert.Single(_toasts.Visible));

        PublishMail(5);
        var toast = Assert.Single(_toasts.Visible);
        Assert.Equal(("burst|mail", "有 5 則新通知"), (toast.Id, toast.Body));
        Assert.Equal(5, _center.UnreadCount);
        Assert.Equal(5, _changes);
    }

    [Fact]
    public void FourItems_SpreadOver11Seconds_AreNotMerged()
    {
        PublishMail(1);
        Advance(4);
        PublishMail(2);
        Advance(4);
        PublishMail(3);
        Advance(3);
        PublishMail(4);

        Assert.Equal(["item|mail|1", "item|mail|2", "item|mail|3", "item|mail|4"], VisibleIds);

        // 2、3、4、5 在 7 秒內
        PublishMail(5);
        Assert.Equal(["item|mail|1", "burst|mail"], VisibleIds);
        Assert.Equal("有 4 則新通知", _toasts.Visible[^1].Body);
    }

    [Fact]
    public void BurstIsCountedPerPlugin()
    {
        for (var i = 1; i <= 3; i++)
        {
            _center.Publish("mail", MailPlugin.Name, Mail(i));
            _center.Publish("chat", ChatPlugin.Name, Chat(i));
        }

        Assert.Equal(6, _toasts.Visible.Count);
        Assert.All(VisibleIds, id => Assert.StartsWith("item|", id));
    }

    [Fact]
    public void AfterAQuiet10Seconds_ItemsShowSeparatelyAgain()
    {
        PublishMail(1, 2, 3, 4);

        // 每隔 9 秒來一則，還是同一陣
        Advance(9);
        PublishMail(5);
        Advance(9);
        PublishMail(6);
        Assert.Equal(("burst|mail", "有 6 則新通知"), (Assert.Single(_toasts.Visible).Id, _toasts.Visible[0].Body));

        Advance(10);
        PublishMail(7, 8, 9);
        Assert.Equal(["burst|mail", "item|mail|7", "item|mail|8", "item|mail|9"], VisibleIds);

        // 新的一陣只算自己的
        PublishMail(10);
        Assert.Equal(new Toast("burst|mail", "信箱", "有 4 則新通知"), Assert.Single(_toasts.Visible));
        Assert.Equal(10, _center.UnreadCount);
    }

    // 讀過的也算在 3 則裡面，不然邊讀邊來的話會一直跳。數字只算還沒讀的
    [Fact]
    public void ItemReadBeforeTheFourth_CountsForTheBurst_ButNotInTheNumber()
    {
        PublishMail(1, 2, 3);
        _center.MarkRead("mail", "2");

        PublishMail(4);

        Assert.Equal(new Toast("burst|mail", "信箱", "有 3 則新通知"), Assert.Single(_toasts.Visible));
        foreach (var id in (string[])["1", "3", "4"]) _center.MarkRead("mail", id);
        Assert.Empty(_toasts.Visible);
    }

    // 合併的那幾則都讀掉了，接著來的一則跳它自己，不跳「有 1 則新通知」
    [Fact]
    public void BurstAllRead_NextItemShowsItself()
    {
        PublishMail(1, 2, 3, 4);
        foreach (var id in (string[])["1", "2", "3", "4"]) _center.MarkRead("mail", id);
        Assert.Empty(_toasts.Visible);

        Advance(5);
        PublishMail(5);
        Assert.Equal(["item|mail|5"], VisibleIds);

        PublishMail(6);
        Assert.Equal(new Toast("burst|mail", "信箱", "有 2 則新通知"), Assert.Single(_toasts.Visible));
    }

    // 不能合併到電腦追上原本的時間為止
    [Fact]
    public void Burst_Ends_AfterTheClockIsSetBack()
    {
        PublishMail(1, 2, 3, 4);
        _time.AdjustTime(Start.AddHours(-8));
        Advance(10);

        PublishMail(5);

        Assert.Equal(["burst|mail", "item|mail|5"], VisibleIds);
    }

    [Fact]
    public void HeldItems_CountWhenTheyAppear()
    {
        for (var i = 1; i <= 4; i++) _center.Publish("chat", ChatPlugin.Name, Chat(i) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.MarkRead("chat", "2");
        Advance(30);

        // 等的時候讀過的那一則不算
        Assert.Equal(["item|chat|1", "item|chat|3", "item|chat|4"], VisibleIds);

        // 收到的時間差 30 秒，出現的時間只差 9 秒
        _center.Publish("chat", ChatPlugin.Name, Chat(5) with { HoldFor = TimeSpan.FromSeconds(9) });
        Advance(9);
        Assert.Equal("有 4 則新通知", Assert.Single(_toasts.Visible).Body);
    }

    // 換掉內容會再跳一次，別的地方在讀信的時候不能一直跳
    [Fact]
    public void BurstItemsReadElsewhere_DoNotShowTheToastAgain()
    {
        PublishMail(1, 2, 3, 4, 5);
        var shown = _toasts.ShownCount;

        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "5");
        _center.MarkRead("mail", "2");
        Assert.Equal("有 5 則新通知", Assert.Single(_toasts.Visible).Body);
        Assert.Equal(shown, _toasts.ShownCount);

        // 下一則來的時候，只算還沒看的
        PublishMail(6);
        Assert.Equal("有 3 則新通知", Assert.Single(_toasts.Visible).Body);

        foreach (var id in (string[])["3", "4", "6"]) _center.MarkRead("mail", id);
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(shown + 1, _toasts.ShownCount);

        // 還在同一陣裡，但前面的都看過了，跳這一則自己
        PublishMail(7);
        Assert.Equal("item|mail|7", Assert.Single(_toasts.Visible).Id);
    }

    [Fact]
    public void CatchUp_FromAllPlugins_BecomesOneToast()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 5, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Empty(_toasts.Visible);

        // 清單不用等
        Assert.Equal(5, _center.UnreadCount);
        Assert.Equal(5, _changes);

        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");
        Assert.Equal(new Toast("catch-up", "Desk Notifier", "你不在時有 5 封新信、2 則私訊"), Assert.Single(_toasts.Visible));

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void CatchUp_WaitsAtMost30Seconds_ForTheOthers()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 5, isCatchUp: true);
        _center.CatchUpFinished("mail");

        Advance(29);
        Assert.Empty(_toasts.Visible);
        Advance(1);
        Assert.Equal("你不在時有 5 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 規格寫的是從第一個插件恢復開始等，不是從第一個補完的開始
    [Fact]
    public void CatchUp_30Seconds_CountFromTheFirstMissedItem()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        Advance(20);
        Publish(MailPlugin, count: 1, isCatchUp: true);
        _center.CatchUpFinished("mail");

        Advance(9);
        Assert.Empty(_toasts.Visible);
        Advance(1);
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 信箱補到一半就斷線，可能很久才會再連上，已經送來的不能一直不跳
    [Fact]
    public void CatchUp_ThatStopsHalfway_ShowsWhatArrived_After30Seconds()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 3, isCatchUp: true);

        Advance(29);
        Assert.Empty(_toasts.Visible);
        Advance(1);
        Assert.Equal(new Toast("catch-up", "Desk Notifier", "你不在時有 3 封新信"), Assert.Single(_toasts.Visible));

        // 重新連上之後沒有新的，不用再跳
        StartCatchUp(MailPlugin);
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");
        Advance(60);
        Assert.Equal(1, _toasts.ShownCount);
    }

    // 又斷線又連上的連線，不能讓等待一直重新開始
    [Fact]
    public void CatchUp_FinishingAgain_DoesNotRestartThe30Seconds()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(20);
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 1, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Empty(_toasts.Visible);

        Advance(10);
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 連不上的連線每次重試都會再開始一次
    [Fact]
    public void CatchUp_StartingAgainWhileCatchingUp_ChangesNothing()
    {
        StartCatchUp(MailPlugin, ChatPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(20);
        StartCatchUp(ChatPlugin);
        Advance(9);
        Assert.Empty(_toasts.Visible);
        Advance(1);
        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);

        // 開始過 3 次，完成一次就夠了
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");
        Assert.Equal("你不在時有 2 則私訊", Assert.Single(_toasts.Visible).Body);
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 3, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void CatchUp_DoesNotWaitForAConnection_ThatFinishedJustBefore()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        _center.CatchUpFinished("chat");
        Advance(5);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");

        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 聊天室早就連上了，信箱等 VPN 連上才開始
    [Fact]
    public void CatchUp_OnlyWaitsForConnections_ThatAreCatchingUp()
    {
        StartCatchUp(ChatPlugin);
        _center.CatchUpFinished("chat");
        _time.Advance(TimeSpan.FromHours(8));
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        Assert.Empty(_toasts.Visible);
        _center.CatchUpFinished("mail");

        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 電腦醒來之後每一組都重新連線，所以上一次完成的不算
    [Fact]
    public void CatchUp_WaitsForAConnection_ThatStartedAgain()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");
        _time.Advance(TimeSpan.FromHours(8));
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Empty(_toasts.Visible);

        Advance(5);
        Publish(ChatPlugin, count: 1, isCatchUp: true);
        _center.CatchUpFinished("chat");
        Assert.Equal("你不在時有 2 封新信、1 則私訊", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void CatchUp_WaitsUntilTheLastOneFinished()
    {
        StartCatchUp(MailPlugin, ChatPlugin, WikiPlugin);
        _center.CatchUpFinished("chat");
        Advance(20);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(20);
        Assert.Empty(_toasts.Visible);

        _center.CatchUpFinished("wiki");
        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 停用、需要登入、出錯已停止的，也是呼叫 CatchUpFinished。在別人補完之前或之後放棄都一樣
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CatchUp_DoesNotWaitForAConnection_ThatGaveUp(bool isFirst)
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);

        _center.CatchUpFinished(isFirst ? "chat" : "mail");
        Advance(5);
        Assert.Empty(_toasts.Visible);
        _center.CatchUpFinished(isFirst ? "mail" : "chat");

        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
        Advance(60);
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void CatchUp_FinishedWithoutAStart_StillShowsWhatWasMissed()
    {
        _center.CatchUpFinished("unknown");
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);

        // 別人還在補的話一樣要等
        StartCatchUp(ChatPlugin);
        Publish(MailPlugin, count: 3, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(29);
        Assert.Equal(1, _toasts.ShownCount);
        Advance(1);
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void CatchUp_ReadElsewhereMeanwhile_IsNotCounted()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 4, isCatchUp: true);
        _center.CatchUpFinished("mail");
        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "2");
        _center.CatchUpFinished("chat");

        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 另一個執行緒已經從清單拿掉一則，還沒輪到它收回通知
    [Fact]
    public void CatchUp_LooksAtTheListBeforeDeciding()
    {
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _store.Remove("mail", "1");

        _center.CatchUpFinished("mail");

        Assert.Equal(["show item|mail|2"], _toasts.Calls);
    }

    [Fact]
    public void CatchUp_AllReadMeanwhile_ShowsNothing()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "2");
        Advance(60);

        Assert.Empty(_toasts.Calls);
    }

    [Fact]
    public void CatchUp_OfASingleItem_ShowsThatItem()
    {
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 1, isCatchUp: true);
        Assert.Empty(_toasts.Visible);
        _center.CatchUpFinished("mail");

        Assert.Equal(ItemToast("item|mail|1", "信箱：寄件人 1", "主旨 1"), Assert.Single(_toasts.Visible));
        _toasts.Click("item|mail|1");
        Assert.Equal(["mail 1"], _read);
    }

    [Fact]
    public void CatchUp_WithNothingMissed_ShowsNothing()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Empty(_toasts.Calls);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void CatchUp_LateByMoreThan30Seconds_ShowsItsOwnToast()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 5, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(30);
        Assert.Equal("你不在時有 5 封新信", Assert.Single(_toasts.Visible).Body);

        // 信箱已經補完了，不用再等它
        Advance(5);
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");

        Assert.Equal("你不在時有 2 則私訊", Assert.Single(_toasts.Visible).Body);
        Assert.Equal(2, _toasts.ShownCount);
        Assert.Equal(7, _center.UnreadCount);
    }

    [Fact]
    public void CatchUp_LateConnection_WaitsForTheOthersStillCatchingUp()
    {
        StartCatchUp(MailPlugin, ChatPlugin, WikiPlugin);
        Publish(MailPlugin, count: 5, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Advance(35);
        Assert.Equal(1, _toasts.ShownCount);

        // 30 秒從這一次第一則漏掉的送來開始算
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");
        Advance(29);
        Assert.Equal(1, _toasts.ShownCount);
        Advance(1);
        Assert.Equal("你不在時有 2 則私訊", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void CatchUp_AddsUpTheSameKind_InTheOrderThePluginsAppeared()
    {
        StartCatchUp(ChatPlugin, MailPlugin);
        _center.CatchUpStarted("mail2", MailPlugin.Name);
        var mention = new NotificationKind("則", "提到你的訊息");
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { IsCatchUp = true });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true });
        _center.Publish("chat", ChatPlugin.Name, Chat(3) with { IsCatchUp = true, Kind = mention });
        _center.Publish("mail2", MailPlugin.Name, Mail(4) with { IsCatchUp = true });
        _center.Publish("chat", ChatPlugin.Name, Chat(5) with { IsCatchUp = true });
        foreach (var id in (string[])["mail", "mail2", "chat"]) _center.CatchUpFinished(id);

        Assert.Equal("你不在時有 2 則私訊、1 則提到你的訊息、2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public void CatchUpItems_DoNotCountForBursts()
    {
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 5, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Publish(MailPlugin, count: 3, isCatchUp: false);

        Assert.Equal(["catch-up", "item|mail|6", "item|mail|7", "item|mail|8"], VisibleIds);
    }

    [Fact]
    public void CatchUpToast_IsWithdrawn_WhenNothingInItIsUnread()
    {
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 3, isCatchUp: true);
        _center.CatchUpFinished("mail");

        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "2");
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
        _center.MarkRead("mail", "3");

        Assert.Equal(["show catch-up", "withdraw catch-up"], _toasts.Calls);
    }

    [Fact]
    public void ClickingAnItem_AsksToReadIt_AndRemovesIt()
    {
        PublishMail(1, 2);

        _toasts.Click("item|mail|1");

        Assert.Equal(["mail 1"], _read);
        Assert.Empty(_opened);
        Assert.Equal(["mail 2"], UnseenIds);
        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Equal(0, _listRequests);
        Assert.Equal(3, _changes);
    }

    [Fact]
    public void ItemToast_HasButtons_ToOpen_MarkRead_AndSnooze()
    {
        PublishMail(1);

        Assert.Equal([OpenButton, ReadButton, SnoozeButton], Assert.Single(_toasts.Visible).Buttons);
    }

    // 三顆按鈕平分通知的寬度，超過五個字會擠成兩行（toast-buttons 設計）
    [Fact]
    public void ItemToast_ButtonTexts_AreAtMostFiveCharacters()
    {
        PublishMail(1);

        Assert.All(Assert.Single(_toasts.Visible).Buttons, button => Assert.InRange(button.Text.Length, 1, 5));
    }

    [Fact]
    public void ItemWithAnUnsafeAddress_HasNoOpenButton()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { OpenUri = new Uri("http://mail.example.com/1") });

        Assert.Equal([ReadButton, SnoozeButton], Assert.Single(_toasts.Visible).Buttons);
    }

    [Fact]
    public void MergedCatchUpAndStatusToasts_HaveNoButtons()
    {
        StartCatchUp(ChatPlugin);
        Publish(MailPlugin, count: 4, isCatchUp: false);
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");
        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");

        Assert.Equal(["burst|mail", "catch-up", "status|mail"], VisibleIds);
        Assert.All(_toasts.Visible, t => Assert.Empty(t.Buttons));
    }

    [Fact]
    public void OpenButton_OpensTheItemInTheBrowser()
    {
        PublishMail(1, 2);

        _toasts.ClickButton("item|mail|1", "open");

        Assert.Equal(["https://mail.example.com/1"], _opened);
        Assert.Empty(_read);
        Assert.Equal(["mail 2"], UnseenIds);
        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Equal(0, _listRequests);
    }

    [Fact]
    public void ReadButton_MarksItRead_WithoutOpeningAnything()
    {
        PublishMail(1, 2);

        _toasts.ClickButton("item|mail|1", "read");

        Assert.Equal(["mail 2"], UnseenIds);
        Assert.Equal(2, _center.Inbox.Count);
        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Empty(_opened);
        Assert.Empty(_read);
        Assert.Equal(0, _listRequests);
    }

    [Fact]
    public void ButtonsOnAGoneItem_OrUnknownButtons()
    {
        PublishMail(1);

        // 那一則已經不在清單裡，「標成已讀」沒有東西可以標，不用打開清單
        _toasts.ClickButton("item|mail|gone", "read");
        Assert.Equal(0, _listRequests);
        _toasts.ClickButton("item|mail|gone", "open");
        Assert.Equal(1, _listRequests);
        _toasts.ClickButton("item|mail|1", "later");
        _toasts.ClickButton("status|mail", "read");

        Assert.Equal(1, _listRequests);
        Assert.Equal(["mail 1"], UnseenIds);
        Assert.Empty(_opened);
        Assert.Empty(_read);
        Assert.Empty(_statusRequests);
    }

    [Fact]
    public void ButtonOnAToastFromThePreviousRun_StillWorks()
    {
        PublishMail(1);
        Restart();

        _toasts.ClickButton("item|mail|1", "read");

        Assert.Empty(UnseenIds);
        Assert.Single(_center.Inbox);
    }

    [Fact]
    public void AfterDispose_ButtonsDoNothing()
    {
        PublishMail(1, 2);
        _center.Dispose();

        _toasts.ClickButton("item|mail|1", "open");
        _toasts.ClickButton("item|mail|2", "read");
        _toasts.ClickButton("item|mail|gone", "open");

        Assert.Empty(_opened);
        Assert.Equal(0, _listRequests);
        Assert.All(_store.Items, i => Assert.False(i.IsRead));
    }

    [Fact]
    public void ClickingAMergedToast_OpensTheList()
    {
        StartCatchUp(ChatPlugin);
        Publish(MailPlugin, count: 4, isCatchUp: false);
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("chat");
        Assert.Equal(["burst|mail", "catch-up"], VisibleIds);

        _toasts.Click("burst|mail");
        Assert.Equal(1, _listRequests);
        _toasts.Click("catch-up");
        Assert.Equal(2, _listRequests);

        Assert.Empty(_opened);
        Assert.Equal(6, _center.UnreadCount);
    }

    [Theory]
    [InlineData("item|mail|gone")]
    [InlineData("item|mail|")]
    [InlineData("nonsense")]
    [InlineData("status|")]
    [InlineData("")]
    public void ClickingAnOldToast_OpensTheList(string id)
    {
        PublishMail(1);

        _toasts.Click(id);

        Assert.Equal(1, _listRequests);
        Assert.Empty(_statusRequests);
        Assert.Empty(_opened);
        Assert.Single(_center.Inbox);
    }

    [Fact]
    public void ItemWithAVeryLongId_CanBeClicked_AfterARestart()
    {
        var longId = new string('x', 1000);
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Id = longId + "1" });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { Id = longId + "2" });

        // 超過 200 個字的話，ToastService 重開之後就認不出來
        Assert.Equal(2, VisibleIds.Distinct().Count());
        Assert.All(VisibleIds, id => Assert.Matches("^item\\|mail\\|#[0-9a-f]{64}$", id));
        var old = _toasts.Visible[0].Id;
        Restart();
        _toasts.Click(old);

        Assert.Equal(["mail " + longId + "1"], _read);
        Assert.Equal(["mail " + longId + "2"], UnseenIds);
    }

    // 換了別的算法的話，更新程式之後，還留在通知中心的舊通知按了會找不到是哪一則
    [Fact]
    public void ToastOfALongId_KeepsTheSameId_InEveryVersion()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Id = $"<message-{new string('0', 200)}@mail.example.com>" });

        Assert.Equal(["item|mail|#daedeb8c7ecc19926b862002c6d45b3f94c43279bf96976bbc5ed75af10a53d4"], VisibleIds);
    }

    [Fact]
    public void ToastId_IsShortened_OnlyWhenItIsLongerThan200()
    {
        var fits = new string('x', 200 - "item|mail|".Length);
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Id = fits });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { Id = fits + "x" });

        Assert.Equal($"item|mail|{fits}", _toasts.Visible[0].Id);
        Assert.StartsWith("item|mail|#", _toasts.Visible[1].Id);
    }

    // 別人知道某一封信的 Id 的話，不能寄一封 Id 剛好是那個 SHA-256 的信，換掉那一封的通知
    [Fact]
    public void ItemWhoseIdLooksLikeAShortenedId_HasItsOwnToast()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { Id = new string('x', 1000) });
        var shortened = _toasts.Visible[0].Id["item|mail|".Length..];
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { Id = shortened });

        Assert.Equal(2, _toasts.Visible.Count);
        _toasts.Click(_toasts.Visible[1].Id);
        Assert.Equal([$"mail {shortened}"], _read);
    }

    [Theory]
    [InlineData("http://example.com/", UriKind.Absolute)]
    [InlineData("file:///c:/x", UriKind.Absolute)]
    [InlineData("https://chat.example.com@evil.example/", UriKind.Absolute)]
    [InlineData("https://@evil.example/", UriKind.Absolute)]
    [InlineData("javascript:alert(1)", UriKind.Absolute)]
    [InlineData("/messages/1", UriKind.Relative)]
    [InlineData("", UriKind.Relative)]
    public void ItemWithAnUnsafeAddress_OpensTheList_InsteadOfTheBrowser(string address, UriKind kind)
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { OpenUri = new Uri(address, kind) });

        // 系統通知打開的是閱讀畫面，那裡不顯示「打開網頁」
        _toasts.Click("item|mail|1");
        Assert.Equal(["mail 1"], _read);
        _center.Open("mail", "1");
        Assert.Equal(1, _listRequests);

        Assert.Empty(_opened);
        Assert.Empty(UnseenIds);
        Assert.True(Assert.Single(_center.Inbox).IsRead);
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void Open_OpensTheItem_AndWithdrawsItsToast()
    {
        PublishMail(1);

        _center.Open("mail", "1");
        Assert.Equal(["https://mail.example.com/1"], _opened);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Empty(_toasts.Visible);

        // 讀過的還在收件夾，使用者可以再打開
        _center.Open("mail", "1");
        Assert.Equal(2, _opened.Count);
        Assert.Equal(0, _listRequests);

        // 已經永久刪除了
        _center.Delete("mail", "1");
        _center.Open("mail", "1");
        Assert.Equal(2, _opened.Count);
        Assert.Equal(1, _listRequests);
    }

    [Fact]
    public void HiddenContent_ShowsOnlyTheSourceAndTheKind()
    {
        _center.HideContent = true;
        PublishMail(1);

        Assert.Equal(ItemToast("item|mail|1", "信箱", "1 封新信"), Assert.Single(_toasts.Visible));
        Assert.Equal(("寄件人 1", "主旨 1"), (_center.Inbox[0].Item.Title, _center.Inbox[0].Item.Body));

        _toasts.Click("item|mail|1");
        Assert.Equal(["mail 1"], _read);
    }

    [Fact]
    public void HiddenContent_AppliesToCatchUpAndHeldItems()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true });
        _center.HideContent = true;
        _center.CatchUpFinished("mail");
        Advance(3);

        Assert.Equal([ItemToast("item|mail|2", "信箱", "1 封新信"), ItemToast("item|chat|1", "聊天室", "1 則私訊")], _toasts.Visible);
    }

    [Fact]
    public void TurningOnHiddenContent_WithdrawsWhatIsShown()
    {
        Publish(MailPlugin, count: 4, isCatchUp: false);
        Publish(ChatPlugin, count: 2, isCatchUp: false);
        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");
        var (shown, changes, unseen) = (_toasts.ShownCount, _changes, _center.Inbox);

        _center.HideContent = true;

        // 沒有內容的留著
        Assert.Equal(["burst|mail", "status|mail"], VisibleIds);
        Assert.Equal((shown, changes), (_toasts.ShownCount, _changes));
        Assert.Equal(unseen, _center.Inbox);

        // 已經收回的不用再收一次，也不會因為關掉選項又跳出來
        var calls = _toasts.Calls;
        _center.MarkRead("chat", "5");
        _center.HideContent = false;
        Assert.Equal(calls, _toasts.Calls);
        Assert.False(_center.HideContent);
    }

    [Fact]
    public void MarkRead_WithdrawsItsToast_AndKeepsItInTheInbox()
    {
        PublishMail(1, 2);

        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "unknown");
        _center.MarkRead("chat", "2");

        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Equal(["mail 2"], UnseenIds);
        Assert.Equal(3, _changes);
    }

    [Fact]
    public void MarkAllRead_WithdrawsWhatWasShown()
    {
        _center.CatchUpStarted("mail2", MailPlugin.Name);
        Publish(MailPlugin, count: 4, isCatchUp: false);
        Publish(ChatPlugin, count: 2, isCatchUp: false);
        _center.Publish("mail2", MailPlugin.Name, Mail(7) with { IsCatchUp = true });
        _center.Publish("mail2", MailPlugin.Name, Mail(8) with { IsCatchUp = true });
        _center.CatchUpFinished("mail2");
        Assert.Equal(["burst|mail", "item|chat|5", "item|chat|6", "catch-up"], VisibleIds);
        var changes = _changes;

        _center.MarkAllRead(_center.Inbox);

        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public void MarkAllRead_KeepsHeldAndNewItems()
    {
        PublishMail(1, 2, 3, 4);
        _center.Publish("chat", ChatPlugin.Name, Chat(5) with { HoldFor = TimeSpan.FromSeconds(3) });
        var shown = _center.Inbox;
        PublishMail(6);
        Assert.Equal("有 5 則新通知", Assert.Single(_toasts.Visible).Body);

        _center.MarkAllRead(shown);

        // 合併的通知裡還有一則沒看過
        Assert.Equal(["mail 6"], UnseenIds);
        Assert.Equal(["burst|mail"], VisibleIds);
        Advance(3);
        Assert.Equal(["mail 6", "chat 5"], UnseenIds);
        Assert.Equal(["burst|mail", "item|chat|5"], VisibleIds);
    }

    [Fact]
    public void MarkAllRead_WritesOnce()
    {
        PublishMail(1, 2, 3);
        var writes = 0;
        _store.SaveFailed += _ => writes++;

        // 檔案的位置變成資料夾，每寫一次就失敗一次
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            File.Delete(FilePath);
            return Directory.CreateDirectory(FilePath);
        });
        _center.MarkAllRead(_center.Inbox);

        Assert.Equal(1, writes);
    }

    [Fact]
    public void ForgetConnection_WithdrawsItsToasts()
    {
        PublishMail(1, 2, 3, 4);
        _center.Publish("chat", ChatPlugin.Name, Chat(1));
        _center.Publish("chat", ChatPlugin.Name, Chat(2));
        Assert.Equal(["burst|mail", "item|chat|1", "item|chat|2"], VisibleIds);
        var changes = _changes;

        _center.ForgetConnection("mail");
        Assert.Equal(["item|chat|1", "item|chat|2"], VisibleIds);
        Assert.Equal(["chat 2", "chat 1"], UnseenIds);
        Assert.Equal(changes + 1, _changes);

        _center.ForgetConnection("chat");
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(changes + 2, _changes);

        // 新帳號可能有一樣的 Id，而且和舊帳號的不是同一陣，所以單獨跳
        PublishMail(1);
        Assert.Equal([ItemToast("item|mail|1", "信箱：寄件人 1", "主旨 1")], _toasts.Visible);
        Assert.Equal(["mail 1"], UnseenIds);
    }

    [Fact]
    public void ForgetConnection_DropsWhatIsStillWaiting()
    {
        StartCatchUp(MailPlugin, ChatPlugin, WikiPlugin);
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true });
        _center.Publish("mail", MailPlugin.Name, Mail(3) with { IsCatchUp = true });
        _center.Publish("chat", ChatPlugin.Name, Chat(4) with { IsCatchUp = true });
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");

        _center.ForgetConnection("mail");
        Assert.Equal(["chat 4"], UnseenIds);
        Advance(10);
        Assert.Empty(_toasts.Calls);

        _center.CatchUpFinished("wiki");
        Assert.Equal(["show item|chat|4"], _toasts.Calls);
    }

    // 忘記的連線補到一半就停了，不會再有完成的通知
    [Fact]
    public void ForgetConnection_EndsTheWaitForIt()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        Assert.Empty(_toasts.Visible);

        _center.ForgetConnection("chat");
        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);

        // 還沒有人補完的話，不能因為忘記一組就先跳
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 3, isCatchUp: true);
        _center.CatchUpStarted("chat", ChatPlugin.Name);
        _center.ForgetConnection("chat");
        Advance(29);
        Assert.Equal(1, _toasts.ShownCount);
        _center.CatchUpFinished("mail");
        Assert.Equal("你不在時有 3 封新信", Assert.Single(_toasts.Visible).Body);
    }

    // 補漏的通知裡還有別的連線沒看過的，要留著
    [Fact]
    public void ForgetConnection_KeepsTheCatchUpToast_WhileOthersAreUnread()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        Publish(ChatPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");

        _center.ForgetConnection("mail");
        Assert.Equal(["show catch-up"], _toasts.Calls);
        _center.ForgetConnection("chat");
        Assert.Equal(["show catch-up", "withdraw catch-up"], _toasts.Calls);
    }

    [Fact]
    public void ForgetConnection_WithNothingVisible_RaisesNothing()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });

        _center.ForgetConnection("chat");
        _center.ForgetConnection("unknown");
        Advance(60);

        Assert.Equal(0, _changes);
        Assert.Empty(_toasts.Calls);
    }

    [Fact]
    public void ItemsForgottenByTheStore_AreWithdrawnWithTheNextCall()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        PublishMail(1);
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { HoldFor = TimeSpan.FromSeconds(3) });
        _center.Publish("mail", MailPlugin.Name, Mail(3) with { IsCatchUp = true });

        _store.ForgetConnection("mail");
        Assert.Equal(0, _center.UnreadCount);
        _center.CatchUpStarted("mail", MailPlugin.Name);
        Assert.Empty(_toasts.Visible);
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");
        Advance(60);
        Assert.Equal(1, _toasts.ShownCount);

        // 新帳號的通知可能有一樣的 Id
        PublishMail(1);
        Assert.Equal(["item|mail|1"], VisibleIds);
        Assert.Equal(["mail 1"], UnseenIds);
    }

    [Fact]
    public void Status_IsShownAsIs_AndOpensItsConnection()
    {
        _center.HideContent = true;
        _center.ShowStatus("mail", "信箱 已經 10 分鐘連不上", "連不到主機");
        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");

        Assert.Equal(new Toast("status|mail", "信箱 需要重新登入", "帳號或密碼錯誤"), Assert.Single(_toasts.Visible));
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(0, _changes);

        _toasts.Click("status|mail");
        Assert.Equal(["mail"], _statusRequests);
        Assert.Equal(0, _listRequests);
        Assert.Empty(_opened);

        // 程式當掉重開之後，點的是上次跳的
        Restart();
        _toasts.Click("status|chat");
        Assert.Equal(["mail", "chat"], _statusRequests);
        Assert.Equal(0, _listRequests);
    }

    [Fact]
    public void WithdrawStatus_TakesItOffTheScreen()
    {
        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");
        PublishMail(1);

        _center.WithdrawStatus("mail");

        Assert.Equal(["item|mail|1"], VisibleIds);
        Assert.Throws<ArgumentException>(() => _center.WithdrawStatus(""));
        Assert.Throws<ArgumentNullException>(() => _center.WithdrawStatus(null!));
    }

    [Fact]
    public void InvalidArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new NotificationCenter(null!, _toasts, _time));
        Assert.Throws<ArgumentNullException>(() => new NotificationCenter(_store, null!, _time));
        Assert.Throws<ArgumentNullException>(() => new NotificationCenter(_store, _toasts, null!));
        Assert.Throws<ArgumentNullException>(() => _center.CatchUpStarted(null!, MailPlugin.Name));
        Assert.Throws<ArgumentNullException>(() => _center.CatchUpStarted("mail", null!));
        Assert.Throws<ArgumentNullException>(() => _center.ForgetConnection(null!));
        Assert.Throws<ArgumentNullException>(() => _center.CatchUpFinished(null!));
        Assert.Throws<ArgumentNullException>(() => _center.MarkRead("mail", null!));
        Assert.Throws<ArgumentNullException>(() => _center.MarkRead(null!, "1"));
        Assert.Throws<ArgumentNullException>(() => _center.MarkAllRead(null!));
        Assert.Throws<ArgumentNullException>(() => _center.MarkUnread(null!));
        Assert.Throws<ArgumentNullException>(() => _center.Open(null!, "1"));
        Assert.Throws<ArgumentException>(() => _center.ShowStatus("", "標題", "內文"));
        Assert.Throws<ArgumentNullException>(() => _center.ShowStatus("mail", null!, "內文"));
        Assert.Throws<ArgumentNullException>(() => _center.ShowStatus("mail", "標題", null!));
        Assert.Empty(_toasts.Calls);
    }

    // 「收回」排到「跳出」前面的話，會留下一則沒有人收得掉的通知
    [Fact]
    public async Task ToastCalls_KeepTheOrderOfTheDecisions()
    {
        const int pairs = 4;
        const int rounds = 25;
        _toasts.BeforeCall = call =>
        {
            // 拖一下，讓另一個執行緒有機會插進來
            if (call.StartsWith("show", StringComparison.Ordinal)) Thread.Sleep(5);
        };

        // 兩個執行緒一組：一個送出去，另一個一看到就標成讀過。每組每 5 則留 1 則沒讀。
        // 一半的連線每 3 則換一個，所以不會合併，另一半全部送到同一個連線，一定會合併
        using var together = new Barrier(pairs * 2);
        var token = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, pairs * 2).Select(worker => Task.Factory.StartNew(
            () =>
            {
                var pair = worker / 2;
                for (var round = 0; round < rounds; round++)
                {
                    Assert.True(together.SignalAndWait(Patience, token));
                    var connectionId = pair % 2 == 0 ? $"c-{pair}-{round / 3}" : "busy";
                    var item = Mail((pair * rounds) + round);
                    if (worker % 2 == 0)
                    {
                        _center.Publish(connectionId, MailPlugin.Name, item);
                    }
                    else if (round % 5 != 0)
                    {
                        Assert.True(SpinWait.SpinUntil(() => _store.Items.Any(i => i.Item.Id == item.Id), Patience));
                        _center.MarkRead(connectionId, item.Id);
                    }
                }
            },
            token, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        var unseen = _center.Inbox.Where(i => !i.IsRead).ToList();
        Assert.Equal(pairs * rounds / 5, unseen.Count);
        Assert.Contains(unseen, i => i.ConnectionId == "busy");
        var expected = unseen.Where(i => i.ConnectionId != "busy").Select(i => $"item|{i.ConnectionId}|{i.Item.Id}").Append("burst|busy");
        Assert.Equal(expected.Order(), VisibleIds.Order());
    }

    // SaveFailed 剛好在加進清單之後、決定要不要跳之前觸發。別的執行緒也可能在這時候標成讀過
    [Fact]
    public void ItemReadBeforeTheDecision_NeverShows()
    {
        Directory.CreateDirectory(FilePath);
        var isFirst = true;
        _store.SaveFailed += _ =>
        {
            if (!isFirst) return;
            isFirst = false;
            _center.MarkRead("mail", "1");
        };

        PublishMail(1);

        Assert.Empty(_toasts.Calls);
        Assert.Equal(0, _center.UnreadCount);
        Assert.True(Assert.Single(_center.Inbox).IsRead);
        Assert.Equal(1, _changes);
    }

    // 在 Show 裡面又呼叫回來。馬上執行的話，「收回」會在「跳出」完成之前
    [Fact]
    public void CallsFromInsideTheToastService_AreCarriedOutLater()
    {
        _toasts.BeforeCall = call =>
        {
            if (call == "show item|mail|1") _center.MarkRead("mail", "1");
        };

        PublishMail(1);

        Assert.Equal(["show item|mail|1", "withdraw item|mail|1"], _toasts.Calls);
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
    }

    [Fact]
    public void ForgetConnection_FromInsideTheToastService_IsCarriedOutLater()
    {
        _toasts.BeforeCall = call =>
        {
            if (call == "show item|mail|1") _center.ForgetConnection("mail");
        };

        PublishMail(1);

        Assert.Equal(["show item|mail|1", "withdraw item|mail|1"], _toasts.Calls);
        Assert.Empty(_toasts.Visible);
    }

    // 每個執行緒有自己的連線，自己送完才忘記，和真的程式一樣。別的連線同時也在送
    [Fact]
    public async Task ForgetConnection_LeavesNothingBehind_WhileOthersPublish()
    {
        const int threads = 6;
        _toasts.BeforeCall = call =>
        {
            if (call.StartsWith("show", StringComparison.Ordinal)) Thread.Sleep(2);
        };

        using var together = new Barrier(threads);
        var token = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, threads).Select(thread => Task.Factory.StartNew(
            () =>
            {
                var connectionId = $"c-{thread}";
                for (var round = 0; round < 8; round++)
                {
                    Assert.True(together.SignalAndWait(Patience, token));
                    _center.CatchUpStarted(connectionId, MailPlugin.Name);
                    _center.Publish(connectionId, MailPlugin.Name, Mail(1));
                    _center.Publish(connectionId, MailPlugin.Name, Mail(2) with { IsCatchUp = true });
                    _center.Publish(connectionId, MailPlugin.Name, Mail(3) with { IsCatchUp = true });
                    if (thread % 2 == 0) _center.CatchUpFinished(connectionId);
                    _center.ForgetConnection(connectionId);
                }
            },
            token, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void HandlerThatCallsBack_KeepsTheOrder()
    {
        var depth = 0;
        var seen = new List<string>();
        _center.Changed += () =>
        {
            Assert.Equal(1, ++depth);
            seen.Add(string.Join(',', UnseenIds));
            if (seen.Count == 1) PublishMail(2);
            if (seen.Count == 2) _center.Open("mail", "1");
            depth--;
        };

        PublishMail(1);

        Assert.Equal(["mail 1", "mail 2,mail 1", "mail 2"], seen);
        Assert.Equal(["show item|mail|1", "show item|mail|2", "withdraw item|mail|1"], _toasts.Calls);
        Assert.Equal(["https://mail.example.com/1"], _opened);
    }

    // 處理的人可能在等畫面執行緒，畫面執行緒可能正在用這裡
    [Fact]
    public void Handlers_AreCalledOutsideTheLock()
    {
        var finished = false;
        _center.Changed += () =>
        {
            if (finished) return;
            finished = true;
            finished = Task.Run(UseEverything).Wait(Patience);
        };

        PublishMail(1);

        Assert.True(finished);
        Assert.Equal(["status|mail"], VisibleIds);
    }

    // 存不進去的時候也一樣，這個事件是 NotificationStore 觸發的
    [Fact]
    public void SaveFailed_IsRaisedOutsideTheLock()
    {
        Directory.CreateDirectory(FilePath);
        var finished = false;
        var isFirst = true;
        _store.SaveFailed += _ =>
        {
            if (!isFirst) return;
            isFirst = false;
            finished = Task.Run(UseEverything).Wait(Patience);
        };

        PublishMail(1);

        Assert.True(finished);
    }

    private void UseEverything()
    {
        Assert.NotNull(_center.Inbox);
        _center.HideContent = !_center.HideContent;
        _center.ShowStatus("mail", "標題", "內文");
        StartCatchUp(MailPlugin, ChatPlugin);
        _center.CatchUpFinished("mail");
        _center.ForgetConnection("chat");
        _center.MarkRead("mail", "1");
        PublishMail(2);
        _center.MarkAllRead(_center.Inbox);
    }

    [Fact]
    public void ThrowingHandler_IsReported_AndDoesNotStopTheRest()
    {
        var errors = new List<Exception>();
        _center.Failed += errors.Add;
        var other = 0;
        var isBroken = true;
        _center.Changed += () =>
        {
            if (isBroken) throw new InvalidOperationException("broken handler");
        };
        _center.Changed += () => other++;

        PublishMail(1);
        Assert.Equal("broken handler", Assert.Single(errors).Message);
        Assert.Equal((1, 1), (_changes, other));
        Assert.Equal(["item|mail|1"], VisibleIds);
        Assert.Equal(["mail 1"], UnseenIds);

        // 點了也一樣：開得了，也從清單拿掉
        _toasts.Click("item|mail|1");
        Assert.Equal(2, errors.Count);
        Assert.Single(_read);
        Assert.Equal(0, _center.UnreadCount);

        isBroken = false;
        PublishMail(2);
        Assert.Equal((3, 2), (other, errors.Count));
    }

    // 點擊是在畫面執行緒上觸發，例外丟出去的話程式會結束
    [Fact]
    public void ThrowingClickHandlers_AreReported()
    {
        var errors = new List<Exception>();
        _center.Failed += errors.Add;
        _center.ReadRequested += (_, _) => throw new InvalidOperationException("read");
        _center.ListRequested += () => throw new InvalidOperationException("list");
        PublishMail(1);

        _toasts.Click("item|mail|1");
        _toasts.Click("nonsense");

        Assert.Equal(["read", "list"], errors.Select(e => e.Message));
        Assert.Equal(["mail 1"], _read);
        Assert.Equal(1, _listRequests);
    }

    [Fact]
    public void ThrowingToastService_IsReported_AndDoesNotStopTheRest()
    {
        var errors = new List<Exception>();
        _center.Failed += errors.Add;
        PublishMail(1, 2, 3);
        _toasts.BeforeCall = call => throw new InvalidOperationException(call);

        // 收回三則，再跳出合併的一則，四個都失敗
        PublishMail(4);
        Assert.Equal(["withdraw item|mail|1", "withdraw item|mail|2", "withdraw item|mail|3", "show burst|mail"], errors.Select(e => e.Message));
        Assert.Equal(4, _center.UnreadCount);
        Assert.Equal(4, _changes);

        _toasts.BeforeCall = null;
        PublishMail(5);
        Assert.Equal("有 5 則新通知", _toasts.Visible[^1].Body);
    }

    // 等待結束時是 timer 在執行，沒有呼叫的人可以接住例外
    [Fact]
    public void FailuresWhenAWaitEnds_AreReported()
    {
        var errors = new List<Exception>();
        _center.Failed += errors.Add;
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        StartCatchUp(MailPlugin, WikiPlugin);
        Publish(MailPlugin, count: 2, isCatchUp: true);
        _center.CatchUpFinished("mail");
        _center.Changed += () => throw new InvalidOperationException("broken handler");
        _toasts.BeforeCall = call =>
        {
            if (call == "show catch-up") throw new InvalidOperationException("broken toast");
        };

        Advance(3);
        Assert.Equal(["broken handler"], errors.Select(e => e.Message));
        Assert.Equal(["item|chat|1"], VisibleIds);
        Assert.Equal(3, _center.UnreadCount);

        Advance(27);
        Assert.Equal(["broken handler", "broken toast"], errors.Select(e => e.Message));
    }

    // 沒有人訂閱 Failed 的話寫到 Trace。Trace 是共用的，這裡只檢查例外沒有丟出去
    [Fact]
    public void ThrowingHandler_WithoutAFailedHandler_DoesNotThrow()
    {
        _center.Changed += () => throw new InvalidOperationException("broken handler");

        PublishMail(1);
        _center.Publish("chat", ChatPlugin.Name, Chat(2) with { HoldFor = TimeSpan.FromSeconds(3) });
        Advance(3);

        Assert.Equal(["item|mail|1", "item|chat|2"], VisibleIds);
    }

    // Failed 的 handler 丟的例外不能再交給 Failed，不然會一直繞下去
    [Fact]
    public void ThrowingFailedHandler_IsNotReportedAgain_AndDoesNotStopTheRest()
    {
        var errors = new List<Exception>();
        _center.Failed += _ => throw new InvalidOperationException("broken failed handler");
        _center.Failed += errors.Add;
        _center.Changed += () => throw new InvalidOperationException("broken handler");

        PublishMail(1);
        _center.Publish("chat", ChatPlugin.Name, Chat(2) with { HoldFor = TimeSpan.FromSeconds(3) });
        Advance(3);
        PublishMail(3);

        Assert.Equal(["broken handler", "broken handler", "broken handler"], errors.Select(e => e.Message));
        Assert.Equal(["item|mail|1", "item|chat|2", "item|mail|3"], VisibleIds);
    }

    // 收到 Failed 的人可能會跳一則狀態通知，告訴使用者出了問題
    [Fact]
    public void FailedHandler_CanCallBack()
    {
        _center.Failed += _ => _center.ShowStatus("error", "Desk Notifier 出了問題", "詳細內容在 log");
        _center.Changed += () => throw new InvalidOperationException("broken handler");

        PublishMail(1);

        Assert.Equal(["show item|mail|1", "show status|error"], _toasts.Calls);
    }

    // SaveFailed 的 handler 不應該丟例外，但是丟了也不能少跳一則
    [Fact]
    public void ThrowingSaveFailedHandler_DoesNotLoseTheToast()
    {
        Directory.CreateDirectory(FilePath);
        _store.SaveFailed += _ => throw new InvalidOperationException("broken handler");

        Assert.Throws<InvalidOperationException>(() => PublishMail(1));
        Assert.Single(_toasts.Visible);
        Assert.Single(_center.Inbox);

        // 標成已讀是背景存檔，handler 的例外寫進 Trace，不會從這裡丟出來
        _center.MarkRead("mail", "1");
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);

        Assert.Throws<InvalidOperationException>(() => PublishMail(2));
        Assert.Throws<InvalidOperationException>(() => _center.ForgetConnection("mail"));
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);
    }

    [Fact]
    public void AfterDispose_NothingHappens()
    {
        StartCatchUp(MailPlugin, ChatPlugin);
        PublishMail(1);
        _center.Publish("chat", ChatPlugin.Name, Chat(2) with { HoldFor = TimeSpan.FromSeconds(3) });
        _center.Publish("mail", MailPlugin.Name, Mail(3) with { IsCatchUp = true });
        _center.CatchUpFinished("mail");
        var (calls, changes) = (_toasts.Calls.Count, _changes);

        _center.Dispose();
        _center.Dispose();
        _time.Advance(TimeSpan.FromHours(1));
        _center.CatchUpFinished("chat");
        _center.ShowStatus("mail", "標題", "內文");
        _center.HideContent = true;
        _toasts.Click("item|mail|1");
        _center.Open("mail", "1");
        _center.MarkRead("mail", "3");

        Assert.Equal((calls, changes), (_toasts.Calls.Count, _changes));
        Assert.Empty(_opened);
        Assert.Equal(0, _listRequests);

        // 沒有打開的不能算看過
        Assert.Contains(_store.Items, i => i.Item.Id == "1");
    }

    // 插件可能比較晚停。不收下的話，它已經記住看到哪裡，那一則就不見了
    [Fact]
    public void ItemPublishedAfterDispose_IsInTheListNextTime()
    {
        _center.Dispose();
        PublishMail(1);
        Assert.Empty(_toasts.Calls);

        Restart();

        Assert.Equal(["mail 1"], UnseenIds);
    }

    [Fact]
    public void Dispose_DropsWhatIsStillWaiting()
    {
        PublishMail(1, 2, 3);
        _toasts.BeforeCall = call =>
        {
            if (call == "withdraw item|mail|1") _center.Dispose();
        };
        var changes = _changes;

        PublishMail(4);

        Assert.Equal("withdraw item|mail|1", _toasts.Calls[^1]);
        Assert.Equal(changes, _changes);
    }

    [Fact]
    public async Task Dispose_DoesNotWaitForHandlers()
    {
        using var started = new ManualResetEventSlim();
        using var mayEnd = new ManualResetEventSlim();
        _center.Changed += () =>
        {
            started.Set();
            mayEnd.Wait(Patience);
        };
        var token = TestContext.Current.CancellationToken;
        var publishing = Task.Run(() => PublishMail(1), token);
        Assert.True(started.Wait(Patience, token));

        var disposing = Task.Run(_center.Dispose, token);
        Assert.Same(disposing, await Task.WhenAny(disposing, Task.Delay(Patience, token)));

        mayEnd.Set();
        await publishing;
    }

    [Fact]
    public void MarkRead_KeepsItInTheInbox_AndWithdrawsTheToast()
    {
        PublishMail(1);

        _center.MarkRead("mail", "1");

        Assert.Empty(_toasts.Visible);
        Assert.Equal(["show item|mail|1", "withdraw item|mail|1"], _toasts.Calls);
        Assert.True(Assert.Single(_center.Inbox).IsRead);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Empty(_center.Trash);
    }

    [Fact]
    public void Delete_WhileHeld_NeverShows()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        Advance(2);

        _center.Delete("chat", "1");
        Advance(5);

        Assert.Equal(0, _toasts.ShownCount);
        Assert.Empty(_center.Inbox);
        Assert.Empty(_center.Trash);
        Assert.Equal(0, _changes);

        // 永久刪除的，插件再送來也不會回來
        _center.Publish("chat", ChatPlugin.Name, Chat(1));
        Assert.Empty(_center.Inbox);
        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void Delete_WithdrawsTheToast_AndRemovesItEverywhere()
    {
        PublishMail(1, 2, 3);
        _center.MoveToTrash("mail", "3");

        _center.Delete("mail", "1");
        _center.Delete("mail", "3");

        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Equal(["mail 2"], _center.Inbox.Select(i => $"{i.ConnectionId} {i.Item.Id}"));
        Assert.Empty(_center.Trash);

        PublishMail(1, 3);
        Assert.Equal(["mail 2"], _center.Inbox.Select(i => $"{i.ConnectionId} {i.Item.Id}"));
        Assert.Equal(3, _toasts.ShownCount);
    }

    [Fact]
    public void MoveToTrash_WithdrawsTheToast()
    {
        PublishMail(1);

        _center.MoveToTrash("mail", "1");

        Assert.Empty(_toasts.Visible);
        Assert.Equal(["show item|mail|1", "withdraw item|mail|1"], _toasts.Calls);
        Assert.Empty(_center.Inbox);
        Assert.Equal("1", Assert.Single(_center.Trash).Item.Id);
        Assert.Equal(0, _center.UnreadCount);
    }

    // 畫面靠這個決定要不要說「已移到回收桶」
    [Fact]
    public void MoveToTrash_SaysWhetherItMoved()
    {
        PublishMail(1);

        Assert.True(_center.MoveToTrash("mail", "1"));
        Assert.False(_center.MoveToTrash("mail", "1"));
        Assert.False(_center.MoveToTrash("mail", "沒有這一則"));
        Assert.Equal("1", Assert.Single(_center.Trash).Item.Id);
    }

    // 清單勾選好幾則一起刪除
    [Fact]
    public void MoveToTrashMany_WithdrawsTheToasts_AndChangesOnce()
    {
        PublishMail(1, 2, 3);
        _center.MoveToTrash("mail", "3");
        var changes = _changes;

        var moved = _center.MoveToTrash([.. _store.Items]);

        Assert.Equal(["1", "2"], moved.Select(i => i.Item.Id).Order());
        Assert.All(moved, i => Assert.True(i.IsInTrash));
        Assert.Empty(_toasts.Visible);
        Assert.Empty(_center.Inbox);
        Assert.Equal(3, _center.Trash.Count);
        Assert.Equal(changes + 1, _changes);
    }

    // 「復原」只移回這一批，回收桶裡原本的不動，也不會再跳通知
    [Fact]
    public void RestoreMany_OnlyRestoresTheBatch_AndDoesNotShowTheToastsAgain()
    {
        PublishMail(1, 2, 3);
        _center.MoveToTrash("mail", "3");
        var batch = _center.MoveToTrash([.. _center.Inbox]);
        var calls = _toasts.Calls;
        var changes = _changes;

        Assert.Equal(2, _center.Restore(batch));

        Assert.Equal(["1", "2"], _center.Inbox.Select(i => i.Item.Id).Order());
        Assert.Equal("3", Assert.Single(_center.Trash).Item.Id);
        Assert.Equal(calls, _toasts.Calls);
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public void MoveToTrashManyOrRestoreMany_NeedsItems()
    {
        Assert.Throws<ArgumentNullException>(() => _center.MoveToTrash(null!));
        Assert.Throws<ArgumentNullException>(() => _center.Restore(null!));
    }

    [Fact]
    public void MarkUnreadOrRestore_DoesNotShowTheToastAgain()
    {
        PublishMail(1, 2);
        _center.MarkRead("mail", "1");
        _center.MoveToTrash("mail", "2");
        var calls = _toasts.Calls;
        var changes = _changes;

        _center.MarkUnread("mail", "1");
        _center.Restore("mail", "2");

        Assert.Equal(calls, _toasts.Calls);
        Assert.Equal(2, _toasts.ShownCount);
        Assert.Equal(2, _center.UnreadCount);
        Assert.Equal(changes + 2, _changes);

        // 回到未讀之後再讀，一樣沒有東西可收
        _center.MarkRead("mail", "1");
        Assert.Equal(calls, _toasts.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_MarksRead_AndKeepsItWhereItIs(bool isInTrash)
    {
        PublishMail(1);
        if (isInTrash) _center.MoveToTrash("mail", "1");

        _center.Open("mail", "1");

        Assert.Equal(["https://mail.example.com/1"], _opened);
        Assert.Equal(0, _listRequests);
        var item = Assert.Single(_store.Items);
        Assert.True(item.IsRead);
        Assert.Equal(isInTrash, item.IsInTrash);
        Assert.Equal(isInTrash ? 0 : 1, _center.Inbox.Count);
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void Open_UnsafeAddress_MarksRead_AndRequestsTheList()
    {
        _center.Publish("mail", MailPlugin.Name, Mail(1) with { OpenUri = new Uri("http://mail.example.com/1") });

        _center.Open("mail", "1");

        Assert.Empty(_opened);
        Assert.Equal(1, _listRequests);
        Assert.True(Assert.Single(_center.Inbox).IsRead);
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void CatchUp_ReadOrTrashedMeanwhile_IsNotCounted()
    {
        StartCatchUp(MailPlugin);
        Publish(MailPlugin, count: 4, isCatchUp: true);
        _center.MarkRead("mail", "1");
        _center.MoveToTrash("mail", "2");

        _center.CatchUpFinished("mail");

        Assert.Equal(new Toast("catch-up", "Desk Notifier", "你不在時有 2 封新信"), Assert.Single(_toasts.Visible));
    }

    [Fact]
    public void MergedToast_StaysUntilEveryItemInItIsReadOrGone()
    {
        Publish(MailPlugin, count: 4, isCatchUp: false);
        Assert.Equal(["burst|mail"], VisibleIds);
        var shown = _toasts.ShownCount;

        _center.MarkRead("mail", "1");
        _center.MoveToTrash("mail", "2");
        _center.Delete("mail", "3");

        Assert.Equal(["burst|mail"], VisibleIds);
        Assert.Equal(shown, _toasts.ShownCount);

        _center.MarkRead("mail", "4");

        Assert.Empty(_toasts.Visible);
        Assert.Equal(shown, _toasts.ShownCount);
    }

    [Fact]
    public void EveryHour_OldItemsMoveToTrash()
    {
        PublishMail(1);
        var changes = _changes;

        _time.Advance(TimeSpan.FromDays(30) + TimeSpan.FromHours(1));

        Assert.Empty(_center.Inbox);
        Assert.Equal("1", Assert.Single(_center.Trash).Item.Id);
        Assert.True(_changes > changes);
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void UnreadCount_LeavesOutHeldReadAndTrash()
    {
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(3) });
        PublishMail(1, 2, 3);
        _center.MarkRead("mail", "1");
        _center.MoveToTrash("mail", "2");

        Assert.Equal(1, _center.UnreadCount);

        Advance(3);
        Assert.Equal(2, _center.UnreadCount);
    }

    // 「通知」畫面勾了幾則之後按「標成未讀」
    [Fact]
    public void MarkUnread_Many_OnlyTheGivenInboxItems_AndWritesOnce()
    {
        PublishMail(1, 2, 3, 4);
        _center.MarkAllRead(_center.Inbox);
        _center.MoveToTrash("mail", "4");
        var chosen = _center.Inbox.Where(i => i.Item.Id is "1" or "3").Concat(_center.Trash).ToList();
        var calls = _toasts.Calls;
        var writes = 0;
        _store.SaveFailed += _ => writes++;

        // 檔案的位置變成資料夾，每寫一次就失敗一次
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            File.Delete(FilePath);
            return Directory.CreateDirectory(FilePath);
        });
        _center.MarkUnread(chosen);

        Assert.Equal(1, writes);
        Assert.Equal(["1", "3"], _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());
        Assert.True(Assert.Single(_center.Trash).IsRead);
        Assert.Equal(2, _center.UnreadCount);
        Assert.Equal(calls, _toasts.Calls);
    }

    [Fact]
    public void MarkAllRead_OnlyTheGivenItems()
    {
        PublishMail(1, 2);
        var shown = _center.Inbox;
        PublishMail(3);

        _center.MarkAllRead(shown);

        Assert.Equal(["mail 3"], UnseenIds);
        Assert.Equal(3, _center.Inbox.Count);
        Assert.Equal(["item|mail|3"], VisibleIds);
    }

    [Fact]
    public void Start_SavesWhatTheStoreTidied()
    {
        var time = new FakeTimeProvider(Start);
        var path = Path.Combine(_folder.FullName, "tidied.dat");
        NotificationStoreTests.WhenNobodyHoldsTheFile(() => new NotificationStore(path, _secrets, time)).Add("mail", Mail(1));
        time.Advance(TimeSpan.FromDays(31));

        var store = NotificationStoreTests.WhenNobodyHoldsTheFile(() => new NotificationStore(path, _secrets, time));
        var saved = 0;
        store.Saved += () => saved++;
        using var center = new NotificationCenter(store, new FakeToastService(), time);

        Assert.Equal(1, saved);

        // 用比較早的時間讀回來：檔案裡沒有記回收桶的話，會是在收件夾
        var reopened = NotificationStoreTests.WhenNobodyHoldsTheFile(() => new NotificationStore(path, _secrets, new FakeTimeProvider(Start)));
        Assert.True(Assert.Single(reopened.Items).IsInTrash);
    }

    private sealed class UnstoppableTimeProvider() : FakeTimeProvider(NotificationCenterTests.Start)
    {
        // 留著，不然 GC 會幫忙停掉
        private readonly List<ITimer> _timers = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _timers.Add(timer);
            return new Unstoppable(timer);
        }

        private sealed class Unstoppable(ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
