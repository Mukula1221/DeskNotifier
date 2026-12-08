using System.Runtime.ExceptionServices;
using DeskKit.Core.Storage;

namespace DeskNotifier.Core.Updates;

/// <summary>
/// 換主程式版本前，把舊版讀不懂新格式時會出事的資料檔複製到 <c>backups\before-{版本}</c>。
/// 只留一份，新的複製完才刪舊的。
/// </summary>
/// <remarks>
/// 內文檔的加密綁著連線識別碼和檔名，所以資料夾結構和檔名都照原樣，複製回去就讀得到。
/// 呼叫時畫面和插件都已經關掉或還沒開，檔案不會寫到一半。
/// </remarks>
public static class DataBackup
{
    /// <summary>資料資料夾裡放備份的資料夾。</summary>
    public const string FolderName = "backups";

    private const string PartialName = ".partial";
    private const string Prefix = "before-";
    private const string LogSource = "主程式更新";
    private const int CopiesAtOnce = 8;

    private static readonly string[] Files = ["settings.json", "plugins.json", "notifications.dat"];
    private static readonly string[] Folders = ["checkpoints", "contents"];

    private static readonly TimeSpan[] MoveWaits =
    [
        TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1500),
    ];

    // 連結到別處的資料夾不跟進去，只複製資料資料夾裡真的有的檔案
    private static readonly EnumerationOptions AllFiles = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>先複製到 <c>backups\.partial</c>，全部複製完才改名成 <c>backups\before-{target}</c>，再刪掉其他的備份。</summary>
    /// <param name="dataFolder">資料資料夾。</param>
    /// <param name="target">要換到的版本，當作資料夾名稱。</param>
    /// <param name="log">刪不掉舊的備份時寫 log。</param>
    /// <returns>備份的資料夾。</returns>
    /// <exception cref="IOException">複製不了，例如磁碟滿了或檔案被鎖住。其他版本的舊備份還在。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限複製。其他版本的舊備份還在。</exception>
    public static string Create(string dataFolder, Version target, FileLog log)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(log);

        var backups = Path.Combine(dataFolder, FolderName);
        var partial = Path.Combine(backups, PartialName);
        var done = Path.Combine(backups, Prefix + target);

        DeletePartial(dataFolder);
        try
        {
            Directory.CreateDirectory(partial);
            foreach (var name in Files)
            {
                var from = Path.Combine(dataFolder, name);
                if (File.Exists(from)) File.Copy(from, Path.Combine(partial, name));
            }

            foreach (var name in Folders) CopyFolder(Path.Combine(dataFolder, name), Path.Combine(partial, name));

            if (Directory.Exists(done)) Directory.Delete(done, recursive: true);
            MoveWhenFree(partial, done, TimeProvider.System);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 複製到一半的可能有幾百 MB，馬上刪。刪不掉的話下次備份或下次啟動的 DeletePartial 再刪
            try
            {
                DeletePartial(dataFolder);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                log.Write(LogSource, cleanup);
            }

            throw;
        }

        foreach (var old in Directory.EnumerateDirectories(backups, Prefix + "*"))
        {
            if (string.Equals(old, done, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Directory.Delete(old, recursive: true);
            }
            // 新的備份已經好了，舊的刪不掉不影響換版本，下次備份再刪
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Write(LogSource, ex);
            }
        }

        return done;
    }

    /// <summary>把 <paramref name="from"/> 改名成 <paramref name="to"/>。裡面有檔案正被別的程式開著時，等一下再試，最多等約 3 秒。</summary>
    /// <param name="from">原本的資料夾。</param>
    /// <param name="to">新的名稱。</param>
    /// <param name="time">等待用的計時。</param>
    /// <exception cref="IOException">一直改不了名。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限改名。</exception>
    internal static void MoveWhenFree(string from, string to, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(from);
        ArgumentException.ThrowIfNullOrEmpty(to);
        ArgumentNullException.ThrowIfNull(time);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            // 防毒軟體掃剛複製好的檔案時開著 handle，這時候整個資料夾改名會被拒絕，通常等一下就好
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < MoveWaits.Length)
            {
                Task.Delay(MoveWaits[attempt], time).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>刪掉上次複製到一半留下的 <c>backups\.partial</c>。沒有的話不做任何事。</summary>
    /// <param name="dataFolder">資料資料夾。</param>
    /// <exception cref="IOException">刪不掉。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限刪。</exception>
    public static void DeletePartial(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);

        var partial = Path.Combine(dataFolder, FolderName, PartialName);
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return;

        var files = Directory.EnumerateFiles(from, "*", AllFiles)
            .Select(file => (From: file, To: Path.Combine(to, Path.GetRelativePath(from, file))))
            .ToList();
        Directory.CreateDirectory(to);
        foreach (var folder in files.Select(file => Path.GetDirectoryName(file.To)!).Distinct(StringComparer.OrdinalIgnoreCase))
            Directory.CreateDirectory(folder);

        try
        {
            // 一個一個複製時，時間大多花在防毒軟體掃每一個新檔，同時複製幾個快很多
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = CopiesAtOnce }, file => File.Copy(file.From, file.To));
        }
        catch (AggregateException ex) when (ex.InnerExceptions is [var first, ..])
        {
            // 呼叫端照 IOException、UnauthorizedAccessException 處理，不認得 AggregateException
            ExceptionDispatchInfo.Throw(first);
        }
    }
}
