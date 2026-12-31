using System.Text;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class ContentStoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly MemorySecretStore _secrets = new();
    private readonly FakeTimeProvider _time = new(Start);

    // 背景工作先排著，測試決定什麼時候做
    private readonly List<Action> _background = [];

    private FileLog _log = null!;
    private NotificationStore _store = null!;
    private ContentStore _contents = null!;
    private NotificationCenter _center = null!;

    public ContentStoreTests()
    {
        Open();
        RunBackground();
    }

    public void Dispose()
    {
        _center.Dispose();
        FileRetry.WhenNobodyHoldsTheFile(() => _folder.Delete(recursive: true));
    }

    private string ContentsFolder => Path.Combine(_folder.FullName, "contents");

    private string LogFolder => Path.Combine(_folder.FullName, "logs");

    private string LogText => !Directory.Exists(LogFolder) ? "" : string.Join('\n', Directory.GetFiles(LogFolder, "*.log").Select(file =>
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }));

    private string[] ContentFiles(string connectionId) =>
        Directory.Exists(Path.Combine(ContentsFolder, connectionId)) ? Directory.GetFiles(Path.Combine(ContentsFolder, connectionId)) : [];

    private void Open()
    {
        _log = new FileLog(LogFolder, _time);
        _store = new NotificationStore(Path.Combine(_folder.FullName, "notifications.dat"), _secrets, _time, NotificationStoreTests.RunNow);
        _contents = new ContentStore(ContentsFolder, _secrets, _store, _log, _background.Add);
        _center = new NotificationCenter(_store, new FakeToastService(), _time, _contents);
    }

    private void Restart()
    {
        _center.Dispose();
        _store.SavePending();
        _background.Clear();
        Open();
    }

    private void RunBackground()
    {
        while (_background.Count > 0)
        {
            var work = _background[0];
            _background.RemoveAt(0);
            work();
        }
    }

    private static NotificationItem Mail(int number, MessageContent? content = null) => new(
        $"{number}", $"寄件人 {number}", $"主旨 {number}", Start, new Uri($"https://mail.example.com/{number}"), new NotificationKind("封", "新信"), IsCatchUp: false)
    {
        Content = content,
    };

    private static MessageContent Body(string text) => new(text, ContentFormat.Markdown) { Attachments = [new("週報.xlsx", 32_768)] };

    [Fact]
    public void PublishedContent_IsCleaned_AndCanBeLoaded_AfterARestart()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("各位好，\r\n\r\n**本週**進度\u202E")));
        Restart();

        var expected = new StoredContent("各位好，\n\n**本週**進度", ContentFormat.Markdown, [new("週報.xlsx", 32_768)], false, false);
        Assert.Equal(expected.Text, _center.LoadContent("mail", "1")!.Text);
        Assert.Equal(expected.Attachments, _center.LoadContent("mail", "1")!.Attachments);
        Assert.Null(Assert.Single(_center.Inbox).Item.Content);
        Assert.Single(ContentFiles("mail"));
    }

    [Fact]
    public void References_AreKept_AfterARestart()
    {
        ContentMedia[] media = [new("/a.png", "ref-a", "a.png", ContentMediaKind.Image), new("/v.mp4", "ref-v", "", ContentMediaKind.Video)];
        ContentAttachment[] attachments = [new("週報.xlsx", 32_768) { Reference = "ref-x", Checksum = new ContentChecksum("MD5", "9e107d9d372bb6826bd81d3542a419d6") }, new("舊的.txt", null)];
        _center.Publish("mail", "信箱", Mail(1, new MessageContent("![a](/a.png)", ContentFormat.Markdown) { Media = media, Attachments = attachments }));
        Restart();

        var content = _center.LoadContent("mail", "1")!;
        Assert.Equal(media, content.Media);
        Assert.Equal(attachments, content.Attachments);
    }

    [Fact]
    public void NotificationList_DoesNotKeepTheContent()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("秘密的內文")));
        _store.SavePending();

        var file = new EncryptedFile(Path.Combine(_folder.FullName, "notifications.dat"), "notifications", SecretKey.GetOrCreate(_secrets, "store-key"));
        var json = Encoding.UTF8.GetString(file.Read()!);
        Assert.DoesNotContain("Content", json);
        Assert.DoesNotContain("秘密", json);
        Assert.Contains("主旨 1", json);
    }

    [Fact]
    public void ItemsWithoutContent_HaveNoContentFile()
    {
        _center.Publish("mail", "信箱", Mail(1));
        _center.Publish("mail", "信箱", Mail(2, new MessageContent("\u200B", ContentFormat.PlainText)));

        Assert.Null(_center.LoadContent("mail", "1"));
        Assert.Null(_center.LoadContent("mail", "2"));
        Assert.Empty(ContentFiles("mail"));
    }

    [Fact]
    public void DeletedItem_SentAgain_DoesNotBringItsContentBack()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("第一次")));
        _center.Delete("mail", "1");
        RunBackground();
        Assert.Empty(ContentFiles("mail"));

        _center.Publish("mail", "信箱", Mail(1, Body("又送一次")));

        Assert.Empty(_center.Inbox);
        Assert.Empty(ContentFiles("mail"));
    }

    [Fact]
    public void ItemSentTwice_KeepsTheFirstContent()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("第一次")));
        _center.Publish("mail", "信箱", Mail(1, Body("第二次")));

        Assert.Equal("第一次", _center.LoadContent("mail", "1")!.Text);
    }

    [Fact]
    public void PermanentlyDeletedItems_LoseTheirContent_InTheBackground()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("一")));
        _center.Publish("mail", "信箱", Mail(2, Body("二")));
        _center.Publish("mail", "信箱", Mail(3, Body("三")));

        _center.MoveToTrash("mail", "1");
        _center.MoveToTrash("mail", "2");
        Assert.Empty(_background);
        Assert.Equal(3, ContentFiles("mail").Length);

        _center.EmptyTrash();
        Assert.Equal(3, ContentFiles("mail").Length);
        RunBackground();

        Assert.Single(ContentFiles("mail"));
        Assert.Equal("三", _center.LoadContent("mail", "3")!.Text);
    }

    [Fact]
    public void ReadWhileHeld_DeletesTheContent()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("一")) with { HoldFor = TimeSpan.FromSeconds(30) });
        _center.MarkRead("mail", "1");
        RunBackground();

        Assert.Empty(ContentFiles("mail"));
    }

    [Fact]
    public void BackgroundDelete_ChecksTheListAgain()
    {
        _center.Publish("chat", "聊天室", Mail(1, Body("舊帳號")));
        _center.Delete("chat", "1");

        // 背景還沒輪到時換了帳號，新帳號剛好也有一則 1
        _center.ForgetConnection("chat");
        _center.Publish("chat", "聊天室", Mail(1, Body("新帳號")));
        RunBackground();

        Assert.Equal("新帳號", _center.LoadContent("chat", "1")!.Text);
    }

    [Fact]
    public void ForgettingAConnection_DeletesItsContents_BeforeReturning()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("一")));
        _center.Publish("chat", "聊天室", Mail(1, Body("聊天")));

        _center.ForgetConnection("mail");

        Assert.False(Directory.Exists(Path.Combine(ContentsFolder, "mail")));
        Assert.Equal("聊天", _center.LoadContent("chat", "1")!.Text);
    }

    [Fact]
    public void Startup_DeletesContentThatIsNoLongerListed()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("一")));
        _center.Publish("mail", "信箱", Mail(2, Body("二")));
        _center.Delete("mail", "2");
        _background.Clear();

        // 當機留下的：沒有通知的連線、暫存檔、不是資料夾的東西
        var orphan = new EncryptedFolder(Path.Combine(ContentsFolder, "gone"), "content|gone", SecretKey.GetOrCreate(_secrets, "store-key"));
        orphan.Write("1", [1, 2, 3]);
        File.WriteAllText(Path.Combine(ContentsFolder, "mail", ".tmp1234.tmp"), "寫到一半");
        File.WriteAllText(Path.Combine(ContentsFolder, "stray.txt"), "不是資料夾");
        Assert.Equal(3, ContentFiles("mail").Length);

        Restart();
        Assert.Single(_background);
        RunBackground();

        Assert.Equal(["mail"], Directory.GetFileSystemEntries(ContentsFolder).Select(Path.GetFileName));
        Assert.Single(ContentFiles("mail"));
        Assert.Equal("一", _center.LoadContent("mail", "1")!.Text);
    }

    [Fact]
    public void ContentThatCannotBeWritten_DoesNotStopTheNotification()
    {
        Directory.CreateDirectory(ContentsFolder);
        File.WriteAllText(Path.Combine(ContentsFolder, "mail"), "擋住資料夾的檔案");

        _center.Publish("mail", "信箱", Mail(1, Body("秘密的內文")));

        Assert.Single(_center.Inbox);
        Assert.Null(_center.LoadContent("mail", "1"));
        Assert.Contains("內文檔寫不進去（IOException）", LogText);
        Assert.DoesNotContain("秘密", LogText);
    }

    // 例如防毒軟體正在掃。刪檔在背景做，例外沒有接住的話程式會直接結束
    [Fact]
    public void ContentHeldByAnotherProgram_IsDeletedAtTheNextStart()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而讀不到、刪不掉");
        _center.Publish("mail", "信箱", Mail(1, Body("一")));
        _center.Publish("mail", "信箱", Mail(2, Body("二")));

        using (new FileStream(ContentFiles("mail").Single(HasContentOf1), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(_center.LoadContent("mail", "1"));

            _center.Delete("mail", "1");
            RunBackground();
            Restart();
            RunBackground();
            Assert.Equal(2, ContentFiles("mail").Length);
            Assert.Equal(2, TimesLogged("1 個內文檔刪不掉，下次啟動再刪"));

            // 整組連線都移除了，資料夾還是刪不掉
            _center.ForgetConnection("mail");
            Assert.Equal(1, TimesLogged("內文資料夾刪不掉"));
            Restart();
            RunBackground();
            Assert.Equal(3, TimesLogged("1 個內文檔刪不掉，下次啟動再刪"));
        }

        Restart();
        RunBackground();
        Assert.Empty(ContentFiles("mail"));

        int TimesLogged(string text) => LogText.Split(text).Length - 1;

        // 檔名看不出是哪一則，只有拿走那一個會讀不到
        bool HasContentOf1(string file)
        {
            var moved = file + ".moved";
            File.Move(file, moved);
            var isMissing = _center.LoadContent("mail", "1") is null;
            File.Move(moved, file);
            return isMissing;
        }
    }

    [Fact]
    public void RejectedItem_LeavesNoContentBehind()
    {
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", "信箱", Mail(1, Body("內文")) with { Id = "" }));
        Assert.Throws<ArgumentException>(() => _center.Publish("mail", "信箱", Mail(2, Body("內文")) with { Title = null! }));

        Assert.Empty(ContentFiles("mail"));
        Assert.Empty(_center.Inbox);
    }

    [Fact]
    public void ContentOfAnotherItem_CannotBeSwappedIn()
    {
        _center.Publish("mail", "信箱", Mail(1, Body("一")));
        _center.Publish("mail", "信箱", Mail(2, Body("二")));

        var folder = Path.Combine(ContentsFolder, "mail");
        File.Copy(Path.Combine(folder, EncryptedFolder.FileNameOf("1")), Path.Combine(folder, EncryptedFolder.FileNameOf("2")), overwrite: true);

        Assert.Null(_center.LoadContent("mail", "2"));
        Assert.Equal("一", _center.LoadContent("mail", "1")!.Text);
    }

    [Fact]
    public void ContentFromANewerVersion_IsIgnored()
    {
        _center.Publish("mail", "信箱", Mail(1));
        var folder = new EncryptedFolder(Path.Combine(ContentsFolder, "mail"), "content|mail", SecretKey.GetOrCreate(_secrets, "store-key"));
        folder.Write("1", Encoding.UTF8.GetBytes("""{ "v": 2, "format": "plain", "text": "新版", "truncated": false, "attachmentsTruncated": false, "attachments": [] }"""));

        Assert.Null(_center.LoadContent("mail", "1"));

        folder.Write("1", Encoding.UTF8.GetBytes("""{ "v": 1, "format": "plain", "text": "舊版", "truncated": true, "attachmentsTruncated": false, "attachments": [] }"""));
        Assert.Equal(new StoredContent("舊版", ContentFormat.PlainText, [], true, false) with { Attachments = [] }, _center.LoadContent("mail", "1")! with { Attachments = [] });
    }

    [Fact]
    public void ConnectionIdsThatAreNotFolderNames_KeepNoContent()
    {
        _center.Publish("../mail", "信箱", Mail(1, Body("內文")));

        Assert.Single(_center.Inbox);
        Assert.Null(_center.LoadContent("../mail", "1"));
        Assert.False(Directory.Exists(ContentsFolder));
    }

    [Fact]
    public void CenterAndContents_MustShareTheList()
    {
        var other = new NotificationStore(Path.Combine(_folder.FullName, "other.dat"), _secrets, _time, NotificationStoreTests.RunNow);

        Assert.Throws<ArgumentException>(() => new NotificationCenter(other, new FakeToastService(), _time, _contents));
    }
}
