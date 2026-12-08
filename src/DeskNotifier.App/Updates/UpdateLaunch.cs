using DeskNotifier.Core.Updates;
using Velopack.Logging;

namespace DeskNotifier.App.Updates;

/// <summary><see cref="Program"/> 啟動時要不要換上下載好的新版，換完新版用什麼參數啟動。</summary>
internal static class UpdateLaunch
{
    /// <summary>
    /// 這次啟動要不要先換版本：有比目前新的版本下載好了、不是點舊通知叫起來的（沒有 <c>-Embedding</c>），
    /// 而且同一版自動換還沒失敗 3 次。要先拿到 <c>SingleInstance</c> 再問，不然 Velopack 會把另一份一起關掉。
    /// </summary>
    /// <param name="args">這次的啟動參數。</param>
    /// <param name="pending">Velopack 下載好、等著換的版本，沒有是 null。</param>
    /// <param name="current">目前的版本，只看前三段。</param>
    /// <param name="log">換版本的紀錄。</param>
    internal static bool ApplyAtStart(string[] args, Version? pending, Version current, HostApplyLog log)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(log);

        var running = new Version(current.Major, current.Minor, Math.Max(current.Build, 0));
        return pending is not null && pending > running && !Program.IsStartedByClick(args) && log.MayApply(pending, byUser: false);
    }

    /// <summary>
    /// 啟動時換版本，新版用的參數：和這次一樣，只拿掉重新啟動加的 <c>--after</c> 和它的值。
    /// 開機啟動帶的 <c>--background</c> 留著，換完還是不開視窗。
    /// </summary>
    internal static string[] StartArguments(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var kept = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == Program.AfterArgument) i++;
            else kept.Add(args[i]);
        }

        return [.. kept];
    }

    /// <summary>從 <paramref name="started"/> 到現在花了幾毫秒，寫進 log。</summary>
    /// <param name="what">log 裡的名稱。</param>
    /// <param name="started">開始時 <see cref="TimeProvider.GetTimestamp"/> 的值。</param>
    /// <param name="log">寫到哪裡。</param>
    /// <param name="time">計時。</param>
    internal static void LogElapsed(string what, long started, IVelopackLogger log, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);

        log.Log(VelopackLogLevel.Information, $"{what} 花了 {time.GetElapsedTime(started).TotalMilliseconds:0} 毫秒", null);
    }
}
