using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

public class LinkCheckTests
{
    [Theory]
    [InlineData("驗收清單", "https://example.com/checklist")]
    [InlineData("https://example.com/checklist", "https://example.com/checklist")]
    [InlineData("example.com/checklist", "https://example.com/checklist")]
    [InlineData("  EXAMPLE.com  ", "https://www.example.com/")]
    [InlineData("www.example.com", "https://example.com/")]
    [InlineData("版本 1.5", "https://example.com/")]
    [InlineData("1.5", "https://example.com/")]
    public void Https_ThatShowsTheSameHostOrNoHost_OpensDirectly(string text, string target)
    {
        var decision = LinkCheck.Check(text, new Uri(target))!;

        Assert.False(decision.NeedsConfirmation);
        Assert.Equal(new Uri(target), decision.Target);
    }

    [Theory]
    [InlineData("https://bank.example/login", "https://evil.example/login")]
    [InlineData("bank.example", "https://evil.example/")]
    [InlineData("bank.example/login", "https://bank.example.evil.example/login")]
    public void Https_ThatShowsAnotherHost_AsksFirst(string text, string target)
    {
        var decision = LinkCheck.Check(text, new Uri(target))!;

        Assert.Equal("要打開這個連結嗎？", decision.Title);
        Assert.StartsWith("連結上寫的是 bank.example，實際會打開 ", decision.Details);
        Assert.EndsWith($"{new Uri(target).Host}。", decision.Details);
    }

    [Fact]
    public void Http_AlwaysAsks()
    {
        var decision = LinkCheck.Check("說明", new Uri("http://example.com/docs"))!;

        Assert.Equal("要打開沒有加密的網址嗎？", decision.Title);
        Assert.Equal("會打開 example.com。這個網址沒有加密，傳送的內容可能被別人看到或改掉。", decision.Details);
    }

    [Fact]
    public void Http_ThatShowsAnotherHost_SaysBoth()
    {
        var decision = LinkCheck.Check("bank.example", new Uri("http://evil.example/"))!;

        Assert.Equal("要打開這個連結嗎？", decision.Title);
        Assert.Equal("連結上寫的是 bank.example，實際會打開 evil.example。這個網址沒有加密，傳送的內容可能被別人看到或改掉。", decision.Details);
    }

    [Fact]
    public void LookAlikeHosts_AreShownInPunycode()
    {
        var decision = LinkCheck.Check("例子.example", new Uri("https://xn--fsqu00a.example/"))!;
        Assert.False(decision.NeedsConfirmation);

        var other = LinkCheck.Check("bank.example", new Uri("https://例子.example/"))!;
        Assert.Equal("連結上寫的是 bank.example，實際會打開 xn--fsqu00a.example。", other.Details);
    }

    [Theory]
    [InlineData("https://chat.example.com@evil.example/")]
    [InlineData("mailto:ming@example.com")]
    [InlineData("file:///c:/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/")]
    public void OtherAddresses_CannotBeOpened(string target) => Assert.Null(LinkCheck.Check("連結", new Uri(target)));
}
