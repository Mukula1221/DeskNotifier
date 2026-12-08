using DeskKit.Core.Storage;
using Velopack.Logging;

namespace DeskNotifier.App.Updates;

/// <summary>Velopack 的 log 寫進資料資料夾的 <c>logs</c>，來源是「更新」。只寫 Information 以上，Debug 太多。</summary>
internal sealed class VelopackLog : IVelopackLogger
{
    private const string LogSource = "更新";

    private readonly string _dataFolder;
    private readonly FileLog _own;
    private FileLog? _shared;

    /// <param name="dataFolder">資料資料夾。不存在的話不寫，例如解除安裝時資料夾已經被使用者刪掉。</param>
    /// <param name="time">log 的時間。</param>
    public VelopackLog(string dataFolder, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(time);
        _dataFolder = dataFolder;
        _own = new FileLog(Path.Combine(dataFolder, "logs"), time);
    }

    /// <summary>改用程式的 log。同一個資料夾有兩個 <see cref="FileLog"/> 同時寫的話，其中一筆會寫不進去。</summary>
    /// <param name="log">程式的 log。</param>
    public void Share(FileLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        Volatile.Write(ref _shared, log);
    }

    public void Log(VelopackLogLevel logLevel, string? message, Exception? exception)
    {
        if (logLevel < VelopackLogLevel.Information) return;

        var log = Volatile.Read(ref _shared);
        if (log is null)
        {
            // FileLog 會建立資料夾，不先擋的話，解除安裝或 --data-folder 指錯時會多出一個空的資料資料夾
            if (!Directory.Exists(_dataFolder)) return;
            log = _own;
        }

        if (!string.IsNullOrEmpty(message)) log.Write(LogSource, message);
        if (exception is not null) log.Write(LogSource, exception);
    }
}
