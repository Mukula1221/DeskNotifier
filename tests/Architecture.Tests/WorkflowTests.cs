namespace Architecture.Tests;

/// <summary>GitHub Actions 的流程檔少了步驟或寫錯檔名時，GitHub 不會報錯，所以在這裡檢查。</summary>
public class WorkflowTests
{
    // 這兩個檢查平常都會過，不見了也沒有人會發現，要等到該收到警告的時候沒有收到
    [Theory]
    [InlineData("check-advisories src")]
    [InlineData("check-runtime")]
    public void DailyRun_LooksForMissingSecurityUpdates(string command)
    {
        var step = Assert.Single(Read("ci.yml").Split("\n      - "), step => step.Contains($"-- {command}"));

        Assert.DoesNotContain("github.event_name != 'schedule'", step);
    }

    // 寫錯其中一個檔名的話，維護者發布時才會發現少了檔案
    [Theory]
    [InlineData("DeskNotifierApp-*-osx-full.nupkg")]
    [InlineData("DeskNotifierApp-macOS-Setup.pkg")]
    [InlineData("DeskNotifierApp-macOS-Portable.zip")]
    public void MacPackages_AreProvedAndUploaded(string file)
    {
        // 來源證明一次，上傳一次
        Assert.Equal(2, Read("package-macos.yml").Split($"packed/{file}").Length - 1);
    }

    private static string Read(string workflow) =>
        File.ReadAllText(Path.Combine(DependencyTests.RepoRoot(), ".github", "workflows", workflow));
}
