using System.Diagnostics;

namespace Architecture.Tests;

/// <summary>開發的人旁邊一定有 deskkit，所以少了 deskkit 時的說明壞掉了也不會發現，要另外找一個沒有 deskkit 的地方編譯。</summary>
public sealed class MissingDeskKitTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("DeskNotifier.slnx", false)]
    [InlineData("DeskNotifier.slnx", true)]
    [InlineData("src/DeskNotifier.PluginSdk/DeskNotifier.PluginSdk.csproj", false)]
    public async Task Build_StopsWithOneError_ThatSaysWhatToDownload(string target, bool hasOldDeskKit)
    {
        var copy = Path.Combine(_folder.FullName, "desk-notifier");
        CopyProjectsTo(copy);
        if (hasOldDeskKit)
        {
            // 停在還沒有任何函式庫的舊分支
            File.WriteAllText(Path.Combine(_folder.CreateSubdirectory("deskkit").FullName, "DeskKit.slnx"), "<Solution />");
        }

        var (exitCode, output) = await BuildAsync(copy, target);

        // 最後的總結會把錯誤再列一次，所以只算不一樣的
        var errors = output.Split('\n').Select(line => line.Trim()).Where(line => line.Contains("error")).Distinct().ToList();
        Assert.NotEqual(0, exitCode);
        var error = Assert.Single(errors);
        Assert.Contains("https://github.com/Mukula1221/deskkit", error);
        Assert.Contains("DeskKit.Core", error);
        Assert.Contains("DeskKit.Forms", error);
    }

    private static void CopyProjectsTo(string copy)
    {
        var root = DependencyTests.RepoRoot();
        var files = Directory.GetFiles(root).Concat(new[] { "src", "tests", "samples", "probe" }.SelectMany(DependencyTests.FilesIn))
            .Where(f => Path.GetExtension(f) is ".slnx" or ".csproj" or ".props" or ".targets" or ".config" or ".json");
        foreach (var file in files)
        {
            var to = Path.Combine(copy, Path.GetRelativePath(root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
    }

    private static async Task<(int ExitCode, string Output)> BuildAsync(string folder, string target)
    {
        // 留著 MSBuild 的背景程式的話，會占住暫存資料夾，刪不掉
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", ["build", target, "-nodeReuse:false"])
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };

        // 測試是 dotnet test 啟動的，它給自己用的設定不能帶到另一個編譯
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        using var build = Process.Start(start)!;
        try
        {
            var output = await build.StandardOutput.ReadToEndAsync(limit.Token);
            await build.WaitForExitAsync(limit.Token);
            return (build.ExitCode, output);
        }
        finally
        {
            if (!build.HasExited) build.Kill(entireProcessTree: true);
        }
    }
}
