using DeskNotifier.App.Updates;
using DeskNotifier.Core.Updates;
using Microsoft.Extensions.Time.Testing;
using Velopack.Logging;

namespace DeskNotifier.App.Tests;

public sealed class UpdateLaunchTests : IDisposable
{
    private static readonly Version Current = new(0, 5, 0);
    private static readonly Version Next = new(0, 5, 1);

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-app-");

    public void Dispose() => _data.Delete(recursive: true);

    private HostApplyLog Log() => HostApplyLog.Open(_data.FullName);

    [Theory]
    [InlineData("")]
    [InlineData("--background")]
    [InlineData("--after 1234")]
    public void ApplyAtStart_WhenANewerVersionIsReady(string args)
    {
        Assert.True(UpdateLaunch.ApplyAtStart(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), Next, Current, Log()));
    }

    // 點舊通知叫起來的那一次換的話，那次點擊就不見了
    [Theory]
    [InlineData("-Embedding")]
    [InlineData("-embedding")]
    public void ApplyAtStart_NotWhenAClickStartedIt(string click)
    {
        Assert.False(UpdateLaunch.ApplyAtStart([click], Next, Current, Log()));
    }

    [Fact]
    public void ApplyAtStart_NotWithoutANewerVersion()
    {
        Assert.False(UpdateLaunch.ApplyAtStart([], null, Current, Log()));
        Assert.False(UpdateLaunch.ApplyAtStart([], Current, Current, Log()));
        Assert.False(UpdateLaunch.ApplyAtStart([], new Version(0, 4, 9), Current, Log()));
    }

    [Fact]
    public void ApplyAtStart_ComparesOnlyThreeParts()
    {
        Assert.False(UpdateLaunch.ApplyAtStart([], Current, new Version(0, 5, 0, 0), Log()));
        Assert.True(UpdateLaunch.ApplyAtStart([], Next, new Version(0, 5, 0, 0), Log()));
    }

    // 每次開機都換、每次都失敗的話，使用者每次開機都要等備份
    [Fact]
    public void ApplyAtStart_StopsAfterThreeFailuresOfTheSameVersion()
    {
        var log = Log();
        for (var i = 0; i < 3; i++)
        {
            Assert.True(UpdateLaunch.ApplyAtStart([], Next, Current, log));
            log.MarkApplying(Next);
            log.RecordStart(Current);
        }

        Assert.False(UpdateLaunch.ApplyAtStart([], Next, Current, log));
        Assert.True(UpdateLaunch.ApplyAtStart([], new Version(0, 5, 2), Current, log));
    }

    [Theory]
    [InlineData(new[] { "--background", "--after", "1234" }, new[] { "--background" })]
    [InlineData(new[] { "--after", "1234", "--data-folder", "D:\\trial" }, new[] { "--data-folder", "D:\\trial" })]
    [InlineData(new[] { "--plugin-releases", "https://example.com/releases", "--after" }, new[] { "--plugin-releases", "https://example.com/releases" })]
    [InlineData(new[] { "--background" }, new[] { "--background" })]
    [InlineData(new string[0], new string[0])]
    public void StartArguments_DropOnlyTheWaitForThePreviousRun(string[] args, string[] expected)
    {
        Assert.Equal(expected, UpdateLaunch.StartArguments(args));
    }

    // 設計第 4 節：啟動多花的時間上限 150 毫秒。驗收第 36 條看這一行量真的程式
    [Fact]
    public void LogElapsed_LogsHowLongItTook()
    {
        var time = new FakeTimeProvider();
        var log = new ListLog();
        var started = time.GetTimestamp();
        time.Advance(TimeSpan.FromMilliseconds(142));

        UpdateLaunch.LogElapsed("VelopackApp.Run()", started, log, time);

        Assert.Equal(["VelopackApp.Run() 花了 142 毫秒"], log.Messages);
    }

    private sealed class ListLog : IVelopackLogger
    {
        public List<string> Messages { get; } = [];

        public void Log(VelopackLogLevel logLevel, string? message, Exception? exception)
        {
            if (logLevel >= VelopackLogLevel.Information && message is not null) Messages.Add(message);
        }
    }
}
