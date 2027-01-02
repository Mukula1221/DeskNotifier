using System.Diagnostics;
using System.Runtime.Versioning;
using DeskKit.Platform;
using DeskNotifier.App.Removal;
using Microsoft.Win32;

namespace DeskNotifier.App.Tests;

public sealed class ManualStepsTests : IDisposable
{
    // 路徑有單引號和空白時，指令也要能用
    private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"desk notifier's {Guid.NewGuid():N}"));

    private AppFolders Folders => new(Path.Combine(_root.FullName, "資料"), Path.Combine(_root.FullName, "資料", "plugins"));

    public void Dispose()
    {
        if (_root.Exists) _root.Delete(recursive: true);
    }

    // 使用者會照著貼上執行，所以真的執行一次。密碼和登錄檔用只有這個測試會用的名稱
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task OnWindows_TheCommandsReallyRemoveEverything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "指令是 PowerShell 的");
        Directory.CreateDirectory(Path.Combine(Folders.Data, "logs"));
        var secrets = new WindowsSecretStore(Folders.InstanceName);
        var others = new WindowsSecretStore($"{Folders.InstanceName}0");
        var toasts = $@"Software\DeskKitTests-{Guid.NewGuid():N}";
        try
        {
            secrets.Write("connection/demo/password@abc", "x");
            secrets.Write("store-key", "x");
            others.Write("store-key", "x");
            using (Registry.CurrentUser.CreateSubKey($@"{toasts}\{Folders.InstanceName}\child"))
            {
            }

            foreach (var step in ManualSteps.For(Folders, toasts)) await RunAsync(step.Command);

            Assert.False(Directory.Exists(Folders.Data));
            Assert.Null(secrets.Read("connection/demo/password@abc"));
            Assert.Null(secrets.Read("store-key"));
            Assert.Equal("x", others.Read("store-key"));
            Assert.Null(Registry.CurrentUser.OpenSubKey($@"{toasts}\{Folders.InstanceName}"));
        }
        finally
        {
            foreach (var store in new[] { secrets, others })
            {
                store.Delete("connection/demo/password@abc");
                store.Delete("store-key");
            }

            Registry.CurrentUser.DeleteSubKeyTree(toasts, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Text_HasEveryStep_AndWhereTheManualIs()
    {
        var steps = ManualSteps.For(Folders, "Toasts");
        var text = ManualSteps.ToText(steps);

        Assert.NotEmpty(steps);
        Assert.All(steps, step => Assert.Contains($"{step.Text}\n\n    {step.Command}", text.ReplaceLineEndings("\n"), StringComparison.Ordinal));
        Assert.Contains(ManualSteps.Manual.AbsoluteUri, text, StringComparison.Ordinal);
    }

    // 自己選的資料夾可能還有別的檔案，指令會刪掉整個資料夾
    [Fact]
    public void DataFolderTheUserChose_RemindsToMoveOwnFilesFirst()
    {
        const string reminder = "先移走";

        Assert.Contains(reminder, ManualSteps.For(Folders, "Toasts")[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(reminder, ManualSteps.For(AppFolders.FromArguments([]), "Toasts")[0].Text, StringComparison.Ordinal);
    }

    private static async Task RunAsync(string command)
    {
        using var shell = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = shell.StandardOutput.ReadToEndAsync();
        var error = await shell.StandardError.ReadToEndAsync();
        await output;
        await shell.WaitForExitAsync();
        Assert.Equal("", error);
    }
}
