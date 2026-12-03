namespace DeskNotifier.Probe.Tests;

public class InputAddressTests
{
    [Theory]
    [InlineData("mail.example.com", "mail.example.com")]
    [InlineData(" https://mail.example.com/ ", "mail.example.com")]
    [InlineData("https://mail.example.com/cgi-bin/login?a=1", "mail.example.com")]
    [InlineData("mail.example.com:993", "mail.example.com")]
    [InlineData("", null)]
    [InlineData("not a host", null)]
    public void MailHost_AcceptsWhatPeoplePaste(string input, string? expected) =>
        Assert.Equal(expected, InputAddress.MailHost(input));

    [Theory]
    [InlineData("chat.example.com/team-a", "https://chat.example.com/team-a")]
    [InlineData("https://chat.example.com", "https://chat.example.com/")]
    [InlineData("http://chat.example.com", "http://chat.example.com/")]
    [InlineData("", null)]
    public void Web_AddsHttpsWhenMissing(string input, string? expected) =>
        Assert.Equal(expected, InputAddress.Web(input)?.AbsoluteUri);
}
