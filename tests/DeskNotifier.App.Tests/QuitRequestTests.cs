using System.Diagnostics;
using DeskNotifier.App.Removal;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

public sealed class QuitRequestTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly string _name = $"DeskNotifier-test-{Guid.NewGuid():N}";
    private readonly List<Process> _started = [];

    public QuitRequestTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 用真的程式試，看 packaging/macos/try.sh");

    public void Dispose()
    {
        foreach (var process in _started)
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit();
            process.Dispose();
        }

        FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));
    }

    [Fact]
    public void Ask_ReachesTheRunningCopy_ByItsName()
    {
        using var asked = new ManualResetEventSlim();
        using (QuitRequest.Listen(_name, _root.FullName, asked.Set))
        {
            QuitRequest.Ask($"{_name}-other");
            Assert.False(asked.Wait(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));

            QuitRequest.Ask(_name);
            Assert.True(asked.Wait(Patience, TestContext.Current.CancellationToken));
        }

        // 沒有人在聽也不會出錯
        QuitRequest.Ask(_name);
    }

    // 安裝版和免安裝版的名稱一樣，只移除其中一份時，另一份不能跟著關掉
    [Fact]
    public void CloseAll_OnlyAsksTheCopyInThatFolder()
    {
        using var mine = new ManualResetEventSlim();
        using var other = new ManualResetEventSlim();
        var running = Start(Path.Combine(_root.FullName, "current"));
        using var first = QuitRequest.Listen(_name, _root.FullName, () =>
        {
            mine.Set();
            running.Kill();
        });
        using var second = QuitRequest.Listen(_name, Path.Combine(_root.FullName, "別的資料夾"), other.Set);

        Assert.True(QuitRequest.CloseAll(Place(_root.FullName), Patience));

        Assert.True(mine.IsSet);
        Assert.False(other.IsSet);
        Assert.True(running.HasExited);
    }

    // 沒有回應的程式，時間到了就強制結束，不然檔案刪不掉
    [Fact]
    public void CloseAll_StopsWhatDoesNotAnswer_AndLeavesOtherFoldersAlone()
    {
        var stuck = Start(Path.Combine(_root.FullName, "app", "current"));
        var outside = Start(Path.Combine(_root.FullName, "app2"));

        Assert.True(QuitRequest.CloseAll(Place(Path.Combine(_root.FullName, "app")), TimeSpan.FromMilliseconds(300)));

        Assert.True(stuck.HasExited);
        Assert.False(outside.HasExited);
    }

    // 免安裝版可能直接解壓縮到放了別的工具的資料夾，別的工具有沒存檔的東西
    [Fact]
    public void CloseAll_LeavesOtherProgramsInTheSameFolderAlone()
    {
        var ours = new[] { Start(Path.Combine(_root.FullName, "current", "host")), Start(_root.FullName, "Update.exe"), Start(_root.FullName, "Desk Notifier.exe"), Start(_root.FullName, "uninstall.exe") };
        var others = new[] { Start(Path.Combine(_root.FullName, "別的工具")), Start(Path.Combine(_root.FullName, "current2")), Start(_root.FullName, "別的工具.exe") };

        Assert.True(QuitRequest.CloseAll(Place(_root.FullName), TimeSpan.FromMilliseconds(300)));

        Assert.All(ours, process => Assert.True(process.HasExited));
        Assert.All(others, process => Assert.False(process.HasExited));
    }

    [Fact]
    public void CloseAll_NobodyRunning_DoesNotWait()
    {
        var watch = Stopwatch.StartNew();

        Assert.True(QuitRequest.CloseAll(Place(_root.FullName), Patience));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"等了 {watch.Elapsed}");
    }

    private static RemovalPlace Place(string root) => new(root, RemovalKind.Portable);

    // ping 一直跑到被結束，放在哪個資料夾都能執行
    private Process Start(string folder, string name = "running.exe")
    {
        Directory.CreateDirectory(folder);
        var program = Path.Combine(folder, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), program);
        var process = Process.Start(new ProcessStartInfo(program, "-t 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true, UseShellExecute = false })!;
        _started.Add(process);
        return process;
    }
}
