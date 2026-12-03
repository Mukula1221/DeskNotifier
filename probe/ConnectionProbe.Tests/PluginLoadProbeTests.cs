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
}
