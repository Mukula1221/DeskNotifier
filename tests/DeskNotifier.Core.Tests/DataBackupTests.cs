using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Updates;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Updates;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

/// <summary>主程式備份哪些資料。備份本身怎麼做，由 DeskKit.Updates 的測試檢查。</summary>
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

    private void Write(string relative, string text = "x")
    {
        var path = Path.Combine(Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string[] FilesUnder(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private string Backup() => DataBackup.Create(Data, Target, BackedUpData.Files, BackedUpData.Folders, _log);

    [Fact]
    public void Backup_CopiesTheFiveThings_AndNothingThatCanBeDownloadedAgain()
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

        var folder = Backup();

        Assert.Equal(
            ["checkpoints/mattermost.txt", "contents/mail/0001.dat", "contents/mattermost/3f9ae1.dat", "notifications.dat", "plugins.json", "settings.json"],
            FilesUnder(folder));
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

        var backup = Backup();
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

    private (NotificationCenter Center, NotificationStore Store) Open(ISecretStore secrets)
    {
        var store = new NotificationStore(Path.Combine(Data, "notifications.dat"), secrets, _time, NotificationStoreTests.RunNow);
        var contents = new ContentStore(Path.Combine(Data, "contents"), secrets, store, _log, NotificationStoreTests.RunNow);
        return (new NotificationCenter(store, new FakeToastService(), _time, contents), store);
    }
}
