using System.Diagnostics;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Updates;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class DataBackupTests : IDisposable
{
    private static readonly Version Target = new(0, 5, 1);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly FileLog _log;

    public DataBackupTests()
    {
        _log = new FileLog(Path.Combine(_data.FullName, "logs"), _time);
    }

    public void Dispose()
    {
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            _data.Delete(recursive: true);
            return true;
        });
    }

    private string Data => _data.FullName;

    private string Backups => Path.Combine(Data, DataBackup.FolderName);

    private void Write(string relative, string text = "x")
    {
        var path = Path.Combine(Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string[] FilesUnder(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private void WriteEverything()
    {
        Write("settings.json", "{\"a\":1}");
        Write("plugins.json", "{}");
        Write("notifications.dat", "加密的通知");
        Write("checkpoints/mattermost.txt", "42");
        Write("contents/mattermost/3f9ae1.dat", "加密的內文");
        Write("contents/mail/0001.dat", "加密的內文 2");
        Write("plugins/x/plugin.dll", "插件");
        Write("downloads/mattermost-0.2.0.dnplugin", "下載");
        Write("host-downloads/DeskNotifierApp-0.5.1-full.nupkg", "下載");
        Write("plugin-index.json", "{}");
        Write("host-update.json", "{}");
    }

    [Fact]
    public void Create_CopiesTheFiveThings_WithTheSameNames()
    {
        WriteEverything();

        var folder = DataBackup.Create(Data, Target, _log);

        Assert.Equal(Path.Combine(Backups, "before-0.5.1"), folder);
        Assert.Equal(
            ["checkpoints/mattermost.txt", "contents/mail/0001.dat", "contents/mattermost/3f9ae1.dat", "notifications.dat", "plugins.json", "settings.json"],
            FilesUnder(folder));
        Assert.Equal("加密的內文", File.ReadAllText(Path.Combine(folder, "contents", "mattermost", "3f9ae1.dat")));
        Assert.False(Directory.Exists(Path.Combine(Backups, ".partial")));
    }

    [Fact]
    public void Create_WorksWithoutContentsOrCheckpoints()
    {
        Write("settings.json");

        var folder = DataBackup.Create(Data, Target, _log);

        Assert.Equal(["settings.json"], FilesUnder(folder));
    }

    [Fact]
    public void Create_KeepsOnlyTheNewestBackup()
    {
        WriteEverything();
        DataBackup.Create(Data, new Version(0, 5, 0), _log);

        DataBackup.Create(Data, Target, _log);

        Assert.Equal(["before-0.5.1"], Directory.EnumerateDirectories(Backups).Select(Path.GetFileName));
    }

    [Fact]
    public void Create_ReplacesABackupForTheSameVersion()
    {
        Write("settings.json", "舊的");
        DataBackup.Create(Data, Target, _log);
        Write("settings.json", "新的");

        var folder = DataBackup.Create(Data, Target, _log);

        Assert.Equal("新的", File.ReadAllText(Path.Combine(folder, "settings.json")));
    }

    [Fact]
    public void Create_DeletesAPartialCopyLeftBehind()
    {
        Write("settings.json");
        Write("backups/.partial/notifications.dat", "上次複製到一半");

        var folder = DataBackup.Create(Data, Target, _log);

        Assert.Equal(["settings.json"], FilesUnder(folder));
        Assert.False(Directory.Exists(Path.Combine(Backups, ".partial")));
    }

    [Fact]
    public void DeletePartial_RemovesOnlyThePartialCopy()
    {
        Write("backups/.partial/settings.json");
        Write("backups/before-0.5.0/settings.json");

        DataBackup.DeletePartial(Data);

        Assert.Equal(["before-0.5.0"], Directory.EnumerateDirectories(Backups).Select(Path.GetFileName));
    }

    [Fact]
    public void DeletePartial_AcceptsNoBackupsFolder()
    {
        DataBackup.DeletePartial(Data);

        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public void Create_Throws_AndKeepsTheOldBackup_WhenAFileIsLocked()
    {
        WriteEverything();
        DataBackup.Create(Data, new Version(0, 5, 0), _log);

        using (new FileStream(Path.Combine(Data, "notifications.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => DataBackup.Create(Data, Target, _log));
        }

        Assert.Equal(["before-0.5.0"], Directory.EnumerateDirectories(Backups).Select(Path.GetFileName));
        Assert.Contains("notifications.dat", FilesUnder(Path.Combine(Backups, "before-0.5.0")));
    }

    [Fact]
    public void Create_ThrowsTheDiskError_WhenAContentFileIsLocked()
    {
        WriteEverything();

        using (new FileStream(Path.Combine(Data, "contents", "mail", "0001.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => DataBackup.Create(Data, Target, _log));
        }

        Assert.False(Directory.Exists(Path.Combine(Backups, ".partial")));
        Assert.False(Directory.Exists(Path.Combine(Backups, "before-0.5.1")));
    }

    [Fact]
    public void Create_Throws_WhenTheOldBackupForTheSameVersionCannotBeReplaced()
    {
        Write("settings.json");
        var folder = DataBackup.Create(Data, Target, _log);
        var locked = Path.Combine(folder, "settings.json");

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => DataBackup.Create(Data, Target, _log));
        }

        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void Restore_GivesBackContentThatTheSameKeyCanRead()
    {
        var secrets = new MemorySecretStore();
        var item = new NotificationItem("1", "寄件人", "主旨", _time.GetUtcNow(), new Uri("https://mail.example.com/1"), new NotificationKind("封", "新信"), IsCatchUp: false)
        {
            Content = new MessageContent("備份前的內文", ContentFormat.PlainText),
        };
        var (center, store) = Open(secrets);
        center.Publish("mail", "信箱", item);
        center.Dispose();
        store.SavePending();

        var backup = DataBackup.Create(Data, Target, _log);
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            Directory.Delete(Path.Combine(Data, "contents"), recursive: true);
            File.Delete(Path.Combine(Data, "notifications.dat"));
            return true;
        });
        foreach (var file in FilesUnder(backup))
        {
            var to = Path.Combine(Data, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(backup, file), to);
        }

        var (restored, _) = Open(secrets);
        Assert.Equal("備份前的內文", restored.LoadContent("mail", "1")!.Text);
        restored.Dispose();
    }

    // 防毒軟體會在剛複製好的檔案上開著 handle 掃描，整個資料夾改名會被拒絕。實測在全部測試一起跑時遇過
    [Fact]
    public async Task MoveWhenFree_WaitsForAFileThatIsBrieflyInUse()
    {
        var from = Directory.CreateDirectory(Path.Combine(Data, "from")).FullName;
        var file = Path.Combine(from, "a.dat");
        File.WriteAllText(file, "內容");
        var to = Path.Combine(Data, "to");
        var scanning = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var scanned = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
            await scanning.DisposeAsync();
        }, TestContext.Current.CancellationToken);

        DataBackup.MoveWhenFree(from, to, TimeProvider.System);
        await scanned;

        Assert.Equal("內容", File.ReadAllText(Path.Combine(to, "a.dat")));
        Assert.False(Directory.Exists(from));
    }

    [Fact]
    public void MoveWhenFree_GivesUpWhenTheFileStaysInUse()
    {
        if (!OperatingSystem.IsWindows()) return;

        var from = Directory.CreateDirectory(Path.Combine(Data, "from")).FullName;
        var file = Path.Combine(from, "a.dat");
        File.WriteAllText(file, "內容");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => DataBackup.MoveWhenFree(from, Path.Combine(Data, "to"), TimeProvider.System));
        }

        Assert.True(File.Exists(file));
    }

    private (NotificationCenter Center, NotificationStore Store) Open(ISecretStore secrets)
    {
        var store = new NotificationStore(Path.Combine(Data, "notifications.dat"), secrets, _time, NotificationStoreTests.RunNow);
        var contents = new ContentStore(Path.Combine(Data, "contents"), secrets, store, _log, NotificationStoreTests.RunNow);
        return (new NotificationCenter(store, new FakeToastService(), _time, contents), store);
    }

    [Fact(Explicit = true)]
    public void Measure_TheWorstCase()
    {
        var random = new Random(1);
        var block = new byte[90 * 1024];
        for (var i = 0; i < 4000; i++)
        {
            random.NextBytes(block);
            var path = Path.Combine(Data, "contents", $"connection-{i % 4}", $"{i:x8}.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, block);
        }

        var notifications = new byte[25 * 1024 * 1024];
        random.NextBytes(notifications);
        File.WriteAllBytes(Path.Combine(Data, "notifications.dat"), notifications);
        Write("settings.json");

        var watch = Stopwatch.StartNew();
        DataBackup.Create(Data, Target, _log);
        watch.Stop();

        TestContext.Current.SendDiagnosticMessage($"備份 4000 個 90 KB 的檔案加 25 MB 花了 {watch.Elapsed.TotalSeconds:0.0} 秒");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"花了 {watch.Elapsed.TotalSeconds:0.0} 秒");
    }
}
