using System.Text;
using System.Text.Json;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

public class ProtocolTests
{
    private static readonly Dictionary<string, string> Values = new() { ["server"] = "https://mail.example.com", ["scenario"] = "burst" };
    private static readonly Dictionary<string, string> Secrets = new() { ["password"] = "p@ss" };

    public static TheoryData<MainMessage> MainMessages =>
    [
        new TestRequest(1, Values, Secrets),
        new ChoicesRequest(2, "team", Values, Secrets),
        new RunRequest(3, Values, Secrets, "position-42"),
        new RunRequest(4, Values, Secrets, null),
        new ImageRequest(5, "upload|11|a.png", Values, Secrets),
        new FileRequest(6, "attachment|77", Values, Secrets),
        new CancelRequest(3),
        new RefreshNowRequest(3),
    ];

    public static TheoryData<HostMessage> HostMessages()
    {
        var demo = new DemoPlugin(TimeProvider.System);
        var error = RemoteError.From(new PluginSignInException("密碼錯了"));
        return
        [
            new Loaded(demo.Info, demo.Fields),
            new LoadFailed(new LoadError(LoadErrorKind.PluginLoad, "DemoPlugin", "找不到 plugin.dll", "細節", true, "訊息", "完整內容", false)),
            new InfoFailed(error),
            new Done(1, null, null),
            new Done(2, [new FieldChoice("a", "甲") { Parent = "p" }, new FieldChoice("b", "乙")], null),
            new Done(3, null, error),
            new CheckpointSaved(3, "position-43"),
            new Connected(3),
            new Published(3, FullItem()),
            new ImageLoaded(5, new ImagePixels(1, 1, [1, 2, 3]), "png"),
            new FileChunk(6, [1, 2, 3]),
            new Done(6, null, null) { IsMissing = true },
            new MarkedRead(3, "mail-1"),
            new MarkedDeleted(3, "mail-2"),
            new CaughtUp(3),
            new Refreshed(3),
            new Logged(3, "連上了"),
        ];
    }

    [Theory]
    [MemberData(nameof(MainMessages))]
    public void MainMessage_RoundTrips(MainMessage message)
    {
        var bytes = Protocol.Write(message);
        var read = Protocol.ReadMain(bytes);

        Assert.IsType(message.GetType(), read);
        Assert.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(Protocol.Write(read)));
    }

    [Theory]
    [MemberData(nameof(HostMessages))]
    public void HostMessage_RoundTrips(HostMessage message)
    {
        var bytes = Protocol.Write(message);
        var read = Protocol.ReadHost(bytes);

        Assert.IsType(message.GetType(), read);
        Assert.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(Protocol.Write(read)));
    }

    [Fact]
    public void Read_UnknownType_Throws()
    {
        Assert.Throws<JsonException>(() => Protocol.ReadMain("""{"type":"nope"}"""u8));
        Assert.Throws<JsonException>(() => Protocol.ReadHost("""{"type":"nope"}"""u8));
    }

    [Fact]
    public void Read_NoType_Throws()
    {
        Assert.Throws<JsonException>(() => Protocol.ReadMain("""{"Id":1}"""u8));
        Assert.Throws<JsonException>(() => Protocol.ReadHost("null"u8));
    }

    [Fact]
    public void Read_MissingRequiredField_Throws()
    {
        Assert.Throws<JsonException>(() => Protocol.ReadMain("""{"type":"test","Values":{},"Secrets":{}}"""u8));
    }

    [Fact]
    public void Read_NullWhereNotAllowed_Throws()
    {
        Assert.Throws<JsonException>(() => Protocol.ReadMain("""{"type":"run","Id":1,"Values":null,"Secrets":{},"Checkpoint":null}"""u8));
        Assert.Throws<JsonException>(() => Protocol.ReadHost("""{"type":"loaded","Info":null,"Fields":null}"""u8));
    }

    [Fact]
    public void Shortened_LongText_IsCut()
    {
        var item = FullItem() with
        {
            Title = new string('t', 150_000),
            Body = new string('b', 150_000),
            Content = new MessageContent(new string('c', 150_000), ContentFormat.PlainText),
        };

        var shortened = Protocol.Shortened(item);

        Assert.Equal(Protocol.MaxTextLength, shortened.Title.Length);
        Assert.Equal(Protocol.MaxTextLength, shortened.Body.Length);
        Assert.Equal(Protocol.MaxTextLength, shortened.Content!.Text.Length);
        Assert.True(shortened.Content.IsTruncated);
        Assert.Equal(item.Id, shortened.Id);
        Assert.Equal(item.OpenUri, shortened.OpenUri);
    }

    [Fact]
    public void Shortened_ShortText_IsSameObject()
    {
        var item = FullItem();

        Assert.Same(item, Protocol.Shortened(item));
    }

    [Fact]
    public void RemoteError_From_MapsKinds()
    {
        var unreachable = RemoteError.From(new PluginUnreachableException("連不上"));
        var signIn = RemoteError.From(new PluginSignInException("密碼錯了"));
        var other = RemoteError.From(new InvalidOperationException("壞了"));

        Assert.Equal(ErrorKind.Unreachable, unreachable.Kind);
        Assert.Equal(ErrorKind.SignIn, signIn.Kind);
        Assert.Equal(ErrorKind.Other, other.Kind);
        Assert.Equal(typeof(InvalidOperationException).FullName, other.TypeName);
        Assert.Equal("壞了", other.Message);
        Assert.Contains("InvalidOperationException", other.Details);
        Assert.False(other.UsesNewerContract);
    }

    [Fact]
    public void RemoteError_From_MissingMember_IsNewerContract()
    {
        Assert.True(RemoteError.From(new MissingMethodException("新的成員")).UsesNewerContract);
    }

    // 插件寫壞時給的 null 要原樣送到主程式，主程式原本的檢查才會給一樣的狀態文字和 log
    public static TheoryData<HostMessage> MessagesWithNullsFromPlugin() =>
    [
        new Loaded(null, []),
        new Loaded(new PluginInfo("demo", null!, null!, null!, null!, null!, null!), [new SettingField("url", null!, FieldKind.Text) { Default = null!, Choices = null! }]),
        new Published(3, null),
        new Published(3, new NotificationItem("mail-1", null!, null!, default, null!, null!, false)),
        new CheckpointSaved(3, null),
        new MarkedRead(3, null),
        new MarkedDeleted(3, null),
        new Logged(3, null),
    ];

    [Theory]
    [MemberData(nameof(MessagesWithNullsFromPlugin))]
    public void NullsFromPlugin_RoundTrip(HostMessage message)
    {
        var bytes = Protocol.Write(message);

        Assert.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(Protocol.Write(Protocol.ReadHost(bytes))));
    }

    [Fact]
    public void RemoteError_From_MessageThrows_StillGivesError()
    {
        var error = RemoteError.From(new ThrowingException());

        Assert.Equal(ErrorKind.Other, error.Kind);
        Assert.Equal(typeof(ThrowingException).FullName, error.TypeName);
        Assert.NotNull(error.Message);
        Assert.NotNull(error.Details);
    }

    private sealed class ThrowingException : Exception
    {
        public override string Message => throw new InvalidOperationException("讀訊息也丟例外");

        public override string ToString() => throw new InvalidOperationException("讀內容也丟例外");
    }
    private static NotificationItem FullItem() =>
        new("mail-1", "王小明", "明天開會", new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(8)),
            new Uri("https://mail.example.com/read/1"), new NotificationKind("封", "新信"), IsCatchUp: true)
        {
            HoldFor = TimeSpan.FromSeconds(30),
            Content = new MessageContent("# 會議\n明天十點", ContentFormat.Markdown)
            {
                Attachments = [new ContentAttachment("議程.pdf", 2048), new ContentAttachment("照片", null)],
                IsTruncated = false,
            },
        };
}
