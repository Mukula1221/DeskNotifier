using System.Diagnostics;
using DeskNotifier.App.Removal;

namespace DeskNotifier.App.Tests;

public sealed class RemovalProgramTests : IDisposable
{
    private readonly DirectoryInfo _temporary = Directory.CreateTempSubdirectory("desk-notifier-");

    public RemovalProgramTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 用真的程式試，看 packaging/macos/try.sh");

    public void Dispose() => _temporary.Delete(recursive: true);

    // 刪自己的指令在暫存資料夾執行，cmd 會先找目前的資料夾，那裡誰都能放檔案
    [Fact]
    public async Task DeletingTheCopy_NeverRunsWhatSomeonePutInTheTemporaryFolder()
    {
        var copy = _temporary.CreateSubdirectory("copy").FullName;
        var ran = Path.Combine(_temporary.FullName, "ran.txt");
        foreach (var name in new[] { "ping", "cmd", "rmdir" }) await File.WriteAllTextAsync(Path.Combine(_temporary.FullName, $"{name}.bat"), $"@echo {name}>> \"{ran}\"\r\n", TestContext.Current.CancellationToken);

        var start = RemovalProgram.DeleteLater(copy, []);
        start.WorkingDirectory = _temporary.FullName;

        // 有些開發工具會設這個，設了就不會找目前的資料夾，一般的電腦沒有
        start.Environment.Remove("NoDefaultCurrentDirectoryInExePath");

        Process deleting;
        using (new FileStream(Path.Combine(copy, "held.txt"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            deleting = Process.Start(start)!;

            // 第一次刪不掉，才會走到要等的那一段
            await Task.Delay(TimeSpan.FromMilliseconds(700), TestContext.Current.CancellationToken);
        }

        using (deleting) await deleting.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.False(File.Exists(ran), "執行了別人放的程式");
        Assert.False(Directory.Exists(copy), "暫存的那一份沒有刪掉");
        Assert.True(Path.IsPathFullyQualified(start.FileName), start.FileName);
    }
}
