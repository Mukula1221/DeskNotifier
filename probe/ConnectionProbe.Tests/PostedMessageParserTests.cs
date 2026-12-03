using DeskNotifier.Probe.Mattermost;

namespace DeskNotifier.Probe.Tests;

public class PostedMessageParserTests
{
    // post 和 mentions 是字串裡再包一層 JSON，這是 Mattermost 真實的格式
    private const string Direct = """
        {"event":"posted","data":{"channel_type":"D","post":"{\"user_id\":\"bob\",\"channel_id\":\"c1\"}"}}
        """;

    private const string Mention = """
        {"event":"posted","data":{"channel_type":"O","mentions":"[\"me\"]","post":"{\"user_id\":\"bob\",\"channel_id\":\"c2\"}"}}
        """;

    private const string MentionOfSomeoneElse = """
        {"event":"posted","data":{"channel_type":"O","mentions":"[\"carol\"]","post":"{\"user_id\":\"bob\",\"channel_id\":\"c2\"}"}}
        """;

    [Fact]
    public void DirectMessage() =>
        Assert.Equal(new PostedMessage("c1", "D", "bob", false), PostedMessageParser.Parse(Direct, "me"));

    [Fact]
    public void MentionInChannel() =>
        Assert.Equal(new PostedMessage("c2", "O", "bob", true), PostedMessageParser.Parse(Mention, "me"));

    [Fact]
    public void MentionOfOthers_IsNotMine() =>
        Assert.Equal(new PostedMessage("c2", "O", "bob", false), PostedMessageParser.Parse(MentionOfSomeoneElse, "me"));

    [Fact]
    public void OtherEvent_IsNull() =>
        Assert.Null(PostedMessageParser.Parse("""{"event":"hello","data":{}}""", "me"));

    [Fact]
    public void ReplyToOurRequest_IsNull() =>
        Assert.Null(PostedMessageParser.Parse("""{"status":"OK","seq_reply":1}""", "me"));
}
