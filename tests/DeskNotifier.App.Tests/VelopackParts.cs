using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.App.Updates;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;
using Velopack.Exceptions;
using Velopack.Logging;

namespace DeskNotifier.App.Tests;

public sealed class VelopackLogTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-app-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => _root.Delete(recursive: true);

    private string Data => Path.Combine(_root.FullName, "data");

    private string LogText(string data) =>
        Directory.Exists(Path.Combine(data, "logs")) ? string.Concat(Directory.GetFiles(Path.Combine(data, "logs")).Select(File.ReadAllText)) : "";

    [Fact]
    public void Writes_InformationAndAbove_WithItsSource()
    {
        Directory.CreateDirectory(Data);
        var log = new VelopackLog(Data, _time);

        log.Log(VelopackLogLevel.Information, "開始下載", null);
        log.Log(VelopackLogLevel.Error, "失敗了", new InvalidOperationException("壞掉"));

        var text = LogText(Data);
        Assert.Contains("更新", text);
        Assert.Contains("開始下載", text);
        Assert.Contains("失敗了", text);
        Assert.Contains("InvalidOperationException", text);
    }

    [Fact]
    public void Skips_DebugAndTrace()
    {
        Directory.CreateDirectory(Data);
        var log = new VelopackLog(Data, _time);

        log.Log(VelopackLogLevel.Debug, "細節", null);
        log.Log(VelopackLogLevel.Trace, "更多細節", null);

        Assert.Equal("", LogText(Data));
    }

    [Fact]
    public void DoesNotCreateAMissingDataFolder()
    {
        var log = new VelopackLog(Data, _time);

        log.Log(VelopackLogLevel.Warning, "解除安裝", null);

        Assert.False(Directory.Exists(Data));
    }

    [Fact]
    public void Share_WritesThroughTheAppsLog()
    {
        Directory.CreateDirectory(Data);
        var other = Path.Combine(_root.FullName, "other");
        var log = new VelopackLog(Data, _time);

        log.Share(new FileLog(Path.Combine(other, "logs"), _time));
        log.Log(VelopackLogLevel.Information, "共用", null);

        Assert.Contains("共用", LogText(other));
        Assert.Equal("", LogText(Data));
    }
}

public sealed class VelopackHostTests
{
    [Fact]
    public void Translate_TurnsAChecksumFailureIntoTampered()
    {
        var error = VelopackHost.Translate(new ChecksumFailedException("x.nupkg", "雜湊不對"));

        Assert.Equal(HostInstallFailure.Tampered, Assert.IsType<HostInstallException>(error).Failure);
        Assert.Equal(UpdateErrors.HostTampered, UpdateErrors.HostReason(error));
    }

    [Fact]
    public void Translate_FindsTheDownloadFailureInside()
    {
        var download = new DownloadException(DownloadFailure.Network, "連不上");

        Assert.Same(download, VelopackHost.Translate(new InvalidOperationException("包起來", new AggregateException(download))));
    }

    [Fact]
    public void Translate_KeepsDiskErrorsAndCancellation()
    {
        var disk = new IOException("磁碟滿了", unchecked((int)0x80070070));
        var cancelled = new OperationCanceledException();

        Assert.Same(disk, VelopackHost.Translate(new Exception("Velopack", disk)));
        Assert.Same(cancelled, VelopackHost.Translate(cancelled));
    }

    [Fact]
    public void Translate_KeepsItsOwnFailures()
    {
        var own = new HostInstallException(HostInstallFailure.Prepare, "版本不對");

        Assert.Same(own, VelopackHost.Translate(own));
    }

    [Fact]
    public void Translate_TurnsEverythingElseIntoPrepare()
    {
        var other = new InvalidOperationException("組不回完整版");

        var error = Assert.IsType<HostInstallException>(VelopackHost.Translate(other));

        Assert.Equal(HostInstallFailure.Prepare, error.Failure);
        Assert.Same(other, error.InnerException);
    }
}
