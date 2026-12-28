namespace DeskNotifier.Core.Tests;

public class CleanTextTests
{
    [Fact]
    public void Text_IsCleaned() => Assert.Equal("會議 改期", CleanText.Or(" 會議\t改期 ", 10, "通知"));

    [Fact]
    public void LongText_IsCut() => Assert.Equal(5, CleanText.Or(new string('x', 6), 5, "通知").Length);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n ")]
    [InlineData("\u0000\u0007")]
    public void NothingLeft_IsTheFallback(string? text) => Assert.Equal("通知", CleanText.Or(text, 10, "通知"));
}
