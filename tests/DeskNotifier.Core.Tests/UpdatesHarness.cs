using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

/// <summary>插件更新的測試環境：資料資料夾、已安裝的插件紀錄、假的 GitHub Releases。</summary>
internal sealed class UpdatesHarness : IDisposable
{
    public static readonly Version Host = new(0, 4, 0);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly List<IDisposable> _created = [];
    private readonly List<InstalledPlugin> _installed = [];

    public UpdatesHarness()
    {
        Log = new FileLog(Path.Combine(DataFolder, "logs"), Time);
        Directory.CreateDirectory(PluginsFolder);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));

    public FakeReleases Releases { get; } = new();

    public FileLog Log { get; }

    public PluginChangeLock ChangeLock { get; } = new();

    public string DataFolder => _data.FullName;

    public string PluginsFolder => Path.Combine(DataFolder, "plugins");

    public string DownloadsFolder => Path.Combine(DataFolder, "downloads");

    public PluginInstaller? Installer { get; private set; }

    public void Dispose()
    {
        foreach (var created in Enumerable.Reverse(_created)) created.Dispose();
        _data.Delete(recursive: true);
    }

    /// <summary>在建立 <see cref="PluginUpdates"/> 之前記一筆已安裝的插件。</summary>
    /// <param name="current">現在用的版本，null 是新裝還沒重新啟動。</param>
    /// <param name="pending">排隊的新版。</param>
    /// <param name="manual">手動放的開發用資料夾。</param>
    public void Install(string id, string? current, string? pending = null, bool manual = false, bool removing = false)
    {
        PluginCopy? Copy(string? version, bool isManual)
        {
            if (version is null) return null;
            var folder = isManual ? $"{id}-dev" : Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.Combine(PluginsFolder, folder));
            return new PluginCopy(folder, "DemoPlugin", id, Version.Parse(version));
        }

        var copy = Copy(current, manual);
        _installed.Add(removing
            ? new InstalledPlugin(id) { IsRemoving = true, Name = id, Discard = [copy!.Folder] }
            : new InstalledPlugin(id) { Current = copy, Pending = Copy(pending, false) });
        new JsonStore<InstalledPlugins>(Path.Combine(DataFolder, "plugins.json"), InstalledPlugins.Empty).Update(_ => new([.. _installed]));
    }

    /// <summary>發布一個 Release，每個插件都放真的插件檔。</summary>
    public void Publish(long serial, params (string Id, string Version)[] plugins) =>
        Publish(serial, [.. plugins.Select(p => Plugin(serial, p.Id, p.Version))]);

    public void Publish(long serial, params JsonObject[] plugins) => Releases.Publish(serial, plugins);

    /// <summary>插件索引裡的一筆，插件檔放在第 serial 次發布的 Release。</summary>
    public JsonObject Plugin(long serial, string id, string version, string minimumHostVersion = "0.1.0", byte[]? content = null, byte[]? listed = null)
    {
        content ??= PluginInstallerTests.PackageBytes(version, id);
        listed ??= content;
        var plugin = FakeReleases.Plugin(id, version, minimumHostVersion, Convert.ToHexStringLower(SHA256.HashData(listed)), listed.Length);
        Releases.Serve(FileAddress(serial, plugin), content);
        return plugin;
    }

    public static Uri FileAddress(long serial, JsonObject plugin) =>
        PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(serial), plugin["file"]!.GetValue<string>());

    public PluginUpdates Create(TimeProvider? time = null)
    {
        time ??= Time;
        var downloader = new Downloader(time, "DeskNotifier/test", Releases);
        Installer = new PluginInstaller(DataFolder, PluginsFolder, Log);
        var updates = new PluginUpdates(DataFolder, FakeReleases.Source, Releases.Keys, Host, downloader, Installer, ChangeLock, Log, time);
        _created.Add(downloader);
        _created.Add(updates);
        return updates;
    }

    /// <summary>建立並抓一次插件索引。</summary>
    public async Task<PluginUpdates> CreateCheckedAsync()
    {
        var updates = Create();
        await updates.CheckAsync(byUser: false);
        Assert.NotNull(updates.Index);
        return updates;
    }

    public string LogText()
    {
        var folder = Path.Combine(DataFolder, "logs");
        if (!Directory.Exists(folder)) return "";
        return string.Concat(Directory.EnumerateFiles(folder).Select(file =>
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }));
    }
}
