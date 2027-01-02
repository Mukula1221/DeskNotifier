using DeskNotifier.Core.Transfer;

namespace DeskNotifier.Core.Tests;

public sealed class PendingImportFileTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");

    private string FilePath => Path.Combine(_data.FullName, "pending-import.json");

    public void Dispose() => _data.Delete(recursive: true);

    // 裡面有公司的網址，匯入過就不能留著，也不能每次啟動都匯入一次
    [Fact]
    public void Take_GivesBackWhatWasSaved_Once()
    {
        const string json = """{"format":1,"note":"中文、\"引號\"、😀"}""";
        new PendingImportFile(_data.FullName).Save(new(json, new Dictionary<string, IReadOnlyList<string>> { ["mail"] = ["https://mail.example.com/", "https://b.example/"], ["demo"] = [] }));

        var pending = new PendingImportFile(_data.FullName).Take();

        Assert.NotNull(pending);
        Assert.Equal(json, pending.Json);
        Assert.Equal(["https://mail.example.com/", "https://b.example/"], pending.SeenAddresses["mail"]);
        Assert.Empty(pending.SeenAddresses["demo"]);
        Assert.False(File.Exists(FilePath));
        Assert.Null(new PendingImportFile(_data.FullName).Take());
    }

    [Fact]
    public void Take_WithoutAFile_IsNull()
    {
        Assert.Null(new PendingImportFile(_data.FullName).Take());
        Assert.Null(new PendingImportFile(Path.Combine(_data.FullName, "沒有這個資料夾")).Take());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"json":null,"seenAddresses":{}}""")]
    [InlineData("""{"json":"{}"}""")]
    [InlineData("""{"json":"{}","seenAddresses":{"mail":null}}""")]
    [InlineData("""{"json":"{}","seenAddresses":{"mail":[null]}}""")]
    public void Take_BrokenFile_IsDeleted(string content)
    {
        File.WriteAllText(FilePath, content);

        Assert.Null(new PendingImportFile(_data.FullName).Take());
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Take_FileThatCannotBeDeleted_IsNotImported()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而刪不掉");
        new PendingImportFile(_data.FullName).Save(new("{}", new Dictionary<string, IReadOnlyList<string>>()));

        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.IsType<IOException>(Record.Exception(() => new PendingImportFile(_data.FullName).Take()));
    }

    // 換版本之前的備份會留著，裡面不能有匯入檔
    [Fact]
    public void PendingImport_IsNotBackedUp() => Assert.DoesNotContain(DataFiles.PendingImport, Updates.BackedUpData.Files);
}
