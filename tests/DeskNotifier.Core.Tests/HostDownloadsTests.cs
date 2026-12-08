using System.Security.Cryptography;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class HostDownloadsTests : IDisposable
{
    internal static readonly Uri Source = new("https://github.com/owner/desk-notifier/releases");

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeReleases _releases = new();
    private readonly Downloader _downloader;
    private readonly HostDownloads _downloads;

    public HostDownloadsTests()
    {
        _downloader = new Downloader(_time, "DeskNotifier/test", _releases);
        _downloads = new HostDownloads(_data.FullName, Source, _downloader, new FileLog(Path.Combine(_data.FullName, "logs"), _time));
    }

    public void Dispose()
    {
        _downloader.Dispose();
        _data.Delete(recursive: true);
    }

    private string HostFolder => Path.Combine(_data.FullName, HostDownloads.FolderName);

    private string LocalFile => Path.Combine(_data.FullName, "velopack", "DeskNotifierApp-0.5.2-full.nupkg");

    private static readonly byte[] FullBytes = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];

    internal static HostPackage Full(string version, byte[]? content = null)
    {
        content ??= FullBytes;
        return new(HostPackageKind.Full, null, $"DeskNotifierApp-{version}-full.nupkg", content.Length, Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    private static HostPackage Delta(string version, string from) =>
        new(HostPackageKind.Delta, Version.Parse(from), $"DeskNotifierApp-{version}-delta.nupkg", 300, new string('b', 64));

    internal static HostIndex Index(string version, params HostPackage[] packages) =>
        new(1, Source, 3, $"v{version}", Version.Parse(version), [], packages, null, null);

    private void Serve(HostIndex index, HostPackage package, byte[] content) =>
        _releases.Serve(HostReleases.FileAddress(Source, index.Tag, package.File), content);

    private string[] FilesIn(string folder) =>
        Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)] : [];

    [Fact]
    public void Offer_PutsTheDelta_WhenItComesFromTheLatestLocalFull()
    {
        var index = Index("0.5.2", Full("0.5.2"), Delta("0.5.2", "0.5.1"));

        var offered = HostDownloads.Offer(index, new Version(0, 5, 1));

        Assert.Equal([index.Full, index.Delta!], offered);
    }

    [Fact]
    public void Offer_OnlyPutsTheFull_WhenTheDeltaComesFromAnotherVersion()
    {
        var index = Index("0.5.2", Full("0.5.2"), Delta("0.5.2", "0.5.0"));

        Assert.Equal([index.Full], HostDownloads.Offer(index, new Version(0, 5, 1)));
    }

    [Fact]
    public void Offer_OnlyPutsTheFull_WhenThereIsNoLocalFull()
    {
        var index = Index("0.5.2", Full("0.5.2"), Delta("0.5.2", "0.5.1"));

        Assert.Equal([index.Full], HostDownloads.Offer(index, null));
    }

    [Fact]
    public void Offer_IsEmpty_WithoutAnIndex()
    {
        Assert.Empty(HostDownloads.Offer(null, new Version(0, 5, 1)));
    }

    [Fact]
    public async Task Fetch_RefusesAFileTheIndexDoesNotList()
    {
        var index = Index("0.5.2", Full("0.5.2"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _downloads.FetchAsync(index, "DeskNotifierApp-0.5.3-full.nupkg", LocalFile, null, TestContext.Current.CancellationToken));

        Assert.Empty(_releases.Requests);
        Assert.False(File.Exists(LocalFile));
    }

    [Fact]
    public async Task Fetch_DownloadsIntoItsOwnFolder_ThenCopiesToVelopack()
    {
        var index = Index("0.5.2", Full("0.5.2"));
        Serve(index, index.Full, FullBytes);
        Directory.CreateDirectory(Path.GetDirectoryName(LocalFile)!);
        var reports = new List<HostFileProgress>();

        await _downloads.FetchAsync(index, index.Full.File, LocalFile, new SyncProgress<HostFileProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(FullBytes, File.ReadAllBytes(LocalFile));
        Assert.Equal([index.Full.File], FilesIn(HostFolder));
        Assert.Equal(new HostFileProgress(index.Full.File, FullBytes.Length, FullBytes.Length), reports[^1]);
        Assert.Equal([HostReleases.FileAddress(Source, "v0.5.2", index.Full.File)], _releases.Requests);
    }

    [Fact]
    public async Task Fetch_LeavesNoFileForVelopack_WhenTheHashIsWrong()
    {
        var index = Index("0.5.2", Full("0.5.2"));
        var changed = FullBytes.ToArray();
        changed[10] ^= 1;
        Serve(index, index.Full, changed);
        Directory.CreateDirectory(Path.GetDirectoryName(LocalFile)!);

        var error = await Assert.ThrowsAsync<DownloadException>(() =>
            _downloads.FetchAsync(index, index.Full.File, LocalFile, null, TestContext.Current.CancellationToken));

        Assert.Equal(DownloadFailure.HashMismatch, error.Failure);
        Assert.False(File.Exists(LocalFile));
        Assert.Empty(FilesIn(HostFolder));
    }

    [Fact]
    public async Task Fetch_UsesACompleteFileWithoutTheNetwork()
    {
        var index = Index("0.5.2", Full("0.5.2"));
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, index.Full.File), FullBytes);
        Directory.CreateDirectory(Path.GetDirectoryName(LocalFile)!);
        var reports = new List<HostFileProgress>();

        await _downloads.FetchAsync(index, index.Full.File, LocalFile, new SyncProgress<HostFileProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.Empty(_releases.Requests);
        Assert.Equal(FullBytes, File.ReadAllBytes(LocalFile));
        Assert.Equal([new HostFileProgress(index.Full.File, FullBytes.Length, FullBytes.Length)], reports);
    }

    [Fact]
    public async Task Fetch_DownloadsAgain_WhenTheSavedFileIsWrong()
    {
        var index = Index("0.5.2", Full("0.5.2"));
        Serve(index, index.Full, FullBytes);
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, index.Full.File), new byte[FullBytes.Length]);
        Directory.CreateDirectory(Path.GetDirectoryName(LocalFile)!);

        await _downloads.FetchAsync(index, index.Full.File, LocalFile, null, TestContext.Current.CancellationToken);

        Assert.Single(_releases.Requests);
        Assert.Equal(FullBytes, File.ReadAllBytes(LocalFile));
    }

    [Fact]
    public void DeleteUnused_KeepsOnlyTheFilesOfThatIndex_AndNeverTouchesPluginDownloads()
    {
        var index = Index("0.5.2", Full("0.5.2"), Delta("0.5.2", "0.5.1"));
        Directory.CreateDirectory(HostFolder);
        string[] kept = [index.Full.File + ".part", index.Full.File + ".part.etag", index.Delta!.File];
        foreach (var file in kept.Append("DeskNotifierApp-0.5.1-full.nupkg.part").Append("other.txt"))
            File.WriteAllBytes(Path.Combine(HostFolder, file), [1]);
        var plugins = Path.Combine(_data.FullName, "downloads");
        Directory.CreateDirectory(plugins);
        File.WriteAllBytes(Path.Combine(plugins, "mattermost-0.2.0.dnplugin.part"), [1]);

        _downloads.DeleteUnused(index);

        Assert.Equal(kept.Order(StringComparer.Ordinal), FilesIn(HostFolder));
        Assert.Equal(["mattermost-0.2.0.dnplugin.part"], FilesIn(plugins));
    }

    [Fact]
    public void DeleteUnused_WithoutAJob_DeletesEveryHostDownload()
    {
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, "DeskNotifierApp-0.5.1-full.nupkg.part"), [1]);
        var plugins = Path.Combine(_data.FullName, "downloads");
        Directory.CreateDirectory(plugins);
        File.WriteAllBytes(Path.Combine(plugins, "mattermost-0.2.0.dnplugin"), [1]);

        _downloads.DeleteUnused(null);

        Assert.Empty(FilesIn(HostFolder));
        Assert.Equal(["mattermost-0.2.0.dnplugin"], FilesIn(plugins));
    }

    [Fact]
    public void DeleteAll_EmptiesTheFolder_AndAcceptsAMissingFolder()
    {
        _downloads.DeleteAll();
        Directory.CreateDirectory(HostFolder);
        File.WriteAllBytes(Path.Combine(HostFolder, "DeskNotifierApp-0.5.2-full.nupkg"), [1]);

        _downloads.DeleteAll();

        Assert.Empty(FilesIn(HostFolder));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
