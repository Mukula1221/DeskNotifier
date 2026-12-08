using System.Security.Cryptography;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.App.Updates;
using DeskNotifier.Core.Tests;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;
using Velopack;
using Velopack.Logging;

namespace DeskNotifier.App.Tests;

public sealed class HostUpdateSourceTests : IDisposable
{
    private static readonly Uri Source = new("https://github.com/owner/desk-notifier/releases");
    private static readonly byte[] Content = [.. Enumerable.Range(0, 3000).Select(i => (byte)(i * 7))];

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-app-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeReleases _releases = new();
    private readonly Downloader _downloader;
    private readonly HostDownloads _downloads;
    private readonly List<HostFileProgress> _reports = [];
    private HostIndex? _index;

    public HostUpdateSourceTests()
    {
        _downloader = new Downloader(_time, "DeskNotifier/test", _releases);
        _downloads = new HostDownloads(_data.FullName, Source, _downloader, new FileLog(Path.Combine(_data.FullName, "logs"), _time));
    }

    public void Dispose()
    {
        _downloader.Dispose();
        _data.Delete(recursive: true);
    }

    private static string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Content));

    private static HostIndex Index() => new(
        1,
        Source,
        2,
        "v0.5.1",
        new Version(0, 5, 1),
        [],
        [
            new HostPackage(HostPackageKind.Full, null, "DeskNotifierApp-0.5.1-full.nupkg", Content.Length, Sha256),
            new HostPackage(HostPackageKind.Delta, new Version(0, 5, 0), "DeskNotifierApp-0.5.1-delta.nupkg", 100, new string('b', 64)),
        ],
        null,
        null);

    private static VelopackAsset Local(string version) =>
        new() { PackageId = HostUpdateSource.PackageId, Version = SemanticVersion.Parse(version), Type = VelopackAssetType.Full };

    private HostUpdateSource Create() => new(() => _index, _downloads, new ListProgress(_reports));

    [Fact]
    public async Task Feed_ListsTheFullAndTheDelta_WithoutTheNetwork()
    {
        _index = Index();

        var feed = await Create().GetReleaseFeed(new NoLog(), HostUpdateSource.PackageId, "win", null, Local("0.5.0"));

        Assert.Empty(_releases.Requests);
        Assert.Equal([VelopackAssetType.Full, VelopackAssetType.Delta], feed.Assets.Select(a => a.Type));
        var full = feed.Assets[0];
        Assert.Equal(HostUpdateSource.PackageId, full.PackageId);
        Assert.Equal(SemanticVersion.Parse("0.5.1"), full.Version);
        Assert.Equal("DeskNotifierApp-0.5.1-full.nupkg", full.FileName);
        Assert.Equal(Content.Length, full.Size);
        Assert.Equal(Sha256.ToUpperInvariant(), full.SHA256);
        Assert.Equal("", full.SHA1);
        Assert.Equal(Sha256, _index.Full.Sha256);
        Assert.Equal(SemanticVersion.Parse("0.5.1"), feed.Assets[1].Version);
    }

    [Fact]
    public async Task Feed_LeavesOutTheDelta_WithoutItsBase()
    {
        _index = Index();

        Assert.Equal([VelopackAssetType.Full], (await Create().GetReleaseFeed(new NoLog(), null, "win", null, null)).Assets.Select(a => a.Type));
        Assert.Equal([VelopackAssetType.Full], (await Create().GetReleaseFeed(new NoLog(), null, "win", null, Local("0.4.9"))).Assets.Select(a => a.Type));
    }

    [Fact]
    public async Task Feed_IsEmpty_WithoutAVerifiedIndex()
    {
        var feed = await Create().GetReleaseFeed(new NoLog(), null, "win", null, Local("0.5.0"));

        Assert.Empty(feed.Assets);
    }

    [Fact]
    public async Task Download_GoesThroughHostDownloads_AndReportsToBoth()
    {
        _index = Index();
        _releases.Serve(HostReleases.FileAddress(Source, "v0.5.1", "DeskNotifierApp-0.5.1-full.nupkg"), Content);
        var asset = (await Create().GetReleaseFeed(new NoLog(), null, "win", null, null)).Assets[0];
        var local = Path.Combine(_data.FullName, "packages", asset.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        var percents = new List<int>();

        await Create().DownloadReleaseEntry(new NoLog(), asset, local, percents.Add, TestContext.Current.CancellationToken);

        Assert.Equal(Content, File.ReadAllBytes(local));
        Assert.Equal(new HostFileProgress(asset.FileName, Content.Length, Content.Length), _reports[^1]);
        Assert.Equal(100, percents[^1]);
        Assert.True(File.Exists(Path.Combine(_data.FullName, HostDownloads.FolderName, asset.FileName)));
    }

    [Fact]
    public async Task Download_RefusesAFileTheIndexDoesNotList()
    {
        _index = Index();
        var asset = new VelopackAsset { PackageId = HostUpdateSource.PackageId, Version = SemanticVersion.Parse("0.5.1"), FileName = "..\\evil.nupkg" };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create().DownloadReleaseEntry(new NoLog(), asset, Path.Combine(_data.FullName, "x.nupkg"), _ => { }, TestContext.Current.CancellationToken));

        Assert.Empty(_releases.Requests);
    }

    [Fact]
    public async Task Download_WithoutAnIndex_Throws()
    {
        var asset = Local("0.5.1");
        asset.FileName = "DeskNotifierApp-0.5.1-full.nupkg";

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create().DownloadReleaseEntry(new NoLog(), asset, Path.Combine(_data.FullName, "x.nupkg"), _ => { }, TestContext.Current.CancellationToken));
    }

    private sealed class ListProgress(List<HostFileProgress> reports) : IProgress<HostFileProgress>
    {
        public void Report(HostFileProgress value) => reports.Add(value);
    }

    private sealed class NoLog : IVelopackLogger
    {
        public void Log(VelopackLogLevel logLevel, string? message, Exception? exception)
        {
        }
    }
}
