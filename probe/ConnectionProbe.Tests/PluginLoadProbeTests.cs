namespace DeskNotifier.Probe.Tests;

public class PluginLoadProbeTests
{
    [Fact]
    public void LoadsUnsignedPlugin_AndCleansUp()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var report = new ProbeReport();

        PluginLoadProbe.Run(report, folder);

        Assert.Equal(CheckOutcome.Passed, Assert.Single(report.Results).Outcome);
        Assert.Empty(Directory.GetFileSystemEntries(folder));
        Directory.Delete(folder);
    }

    [Fact]
    public void BlockedPluginFile_IsReportedWithTheErrorCode()
    {
        // 用一個檔案擋住資料夾的位置，模擬防護軟體不讓程式寫檔
        var blocked = Path.GetTempFileName();
        var report = new ProbeReport();

        PluginLoadProbe.Run(report, blocked);

        var result = Assert.Single(report.Results);
        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.Contains("錯誤碼 0x", result.Detail);
        File.Delete(blocked);
    }
}
