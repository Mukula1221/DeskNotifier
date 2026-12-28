using System.Text.Json;

namespace DeskNotifier.Core.Tests;

public class OutsideJsonTests
{
    [Fact]
    public void Parse_ReadsWhatIsFine()
    {
        using var document = OutsideJson.Parse("""{ "format": 1, "name": "示範" }""", Broken);

        OutsideJson.CheckFormat(document.RootElement, 1, Broken, Newer);

        Assert.Equal("示範", OutsideJson.Text(document.RootElement.GetProperty("name"), Broken));
    }

    [Theory]
    [InlineData("不是 JSON")]
    [InlineData("")]
    [InlineData("""{ "a": 1 """)]
    // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
    [InlineData("""{ "id": "mail", "id": "other" }""")]
    // 欄位名稱只剩一半的 surrogate
    [InlineData("""{ "\uD800": 1, "\uD800": 2 }""")]
    public void Parse_RefusesDamagedFiles(string json) => Assert.Throws<BrokenException>(() => OutsideJson.Parse(json, Broken));

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{ "format": "1" }""")]
    [InlineData("""{ "format": null }""")]
    [InlineData("""{ "format": 1.5 }""")]
    [InlineData("""{ "format": 0 }""")]
    [InlineData("""{ "format": -1 }""")]
    public void CheckFormat_RefusesFilesWithoutAUsableFormat(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Throws<BrokenException>(() => OutsideJson.CheckFormat(document.RootElement, 1, Broken, Newer));
    }

    [Fact]
    public void CheckFormat_TellsNewerFilesApart()
    {
        using var document = JsonDocument.Parse("""{ "format": 2 }""");

        Assert.Throws<NewerException>(() => OutsideJson.CheckFormat(document.RootElement, 1, Broken, Newer));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{}")]
    // 只剩一半的 surrogate 變不成文字
    [InlineData("\"\\uD800\"")]
    public void Text_RefusesWhatIsNotText(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Throws<BrokenException>(() => OutsideJson.Text(document.RootElement, Broken));
    }

    private static Exception Broken() => new BrokenException();

    private static Exception Newer() => new NewerException();

    private sealed class BrokenException : Exception;

    private sealed class NewerException : Exception;
}
