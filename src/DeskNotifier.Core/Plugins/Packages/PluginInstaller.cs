using DeskKit.Core.Storage;
using DeskKit.Core.Text;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>排隊中的安裝：重新啟動後才會裝好的插件。</summary>
/// <param name="FolderName">插件資料夾的名稱。</param>
/// <param name="Name">插件的名稱，整理過，可以直接顯示。</param>
/// <param name="Version">插件的版本。</param>
public sealed record PendingInstall(string FolderName, string Name, Version Version);

/// <summary>插件檔是新裝還是換版本。</summary>
public enum InstallKind
{
    /// <summary>還沒有裝過這個資料夾的插件。</summary>
    New,

    /// <summary>換掉同一個資料夾裡的插件，包含沒有載入的。</summary>
    Replace,
}

/// <summary>按「安裝」之前檢查的結果。</summary>
/// <param name="Kind">新裝還是換版本。</param>
/// <param name="CurrentVersion">換版本時，現在裝著的版本。新裝、現在的插件沒有載入，或插件沒有寫版本時是 null。</param>
public sealed record InstallCheck(InstallKind Kind, Version? CurrentVersion);

/// <summary>
/// 安裝插件檔。程式載入過的插件 DLL 被 Windows 鎖住，執行中換不掉，所以 <see cref="Stage"/> 先解到排隊的資料夾
/// <c>{資料資料夾}/plugin-installs/{插件資料夾名稱}</c>，下次啟動、載入插件之前，<see cref="ApplyPending"/> 才搬進放插件的資料夾。
/// </summary>
/// <remarks>
/// <c>plugin-installs</c> 裡開頭是 <c>.</c> 的資料夾是解到一半或等著刪的，不算排隊中的安裝，<see cref="ApplyPending"/> 會刪掉。
/// 所有成員都可以從多個執行緒呼叫。
/// </remarks>
public sealed class PluginInstaller
{
    private const string InstallsFolderName = "plugin-installs";
    private const string LogSource = "安裝插件";
    private const string NotApplied = "新版裝不上去，下次啟動會再試，詳細內容在 log";
    private const int MaxFolderNameLength = 100;

    // 換下來的舊版和跨硬碟複製的新版。plugins 資料夾裡只會刪這兩種開頭的資料夾，其他的可能是使用者自己放的
    private const string OldPrefix = ".old-";
    private const string CopyPrefix = ".new-";

    private readonly string _installs;
    private readonly string _plugins;
    private readonly FileLog _log;
    private readonly Func<string, string, bool> _sameVolume;
    private readonly object _gate = new();
    private volatile IReadOnlyList<PendingInstall> _pending;

    /// <summary>讀出 <c>plugin-installs</c> 裡排隊中的安裝。讀不到的記到 log，當作沒有。</summary>
    /// <param name="dataFolder">程式的資料夾，<c>plugin-installs</c> 放在裡面。</param>
    /// <param name="pluginsFolder">放插件的資料夾，<see cref="PluginManager.LoadAll"/> 載入的那一個。</param>
    /// <param name="log">記錄裝不上去的原因。</param>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 或 <paramref name="pluginsFolder"/> 是 null 或空字串。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> 是 null。</exception>
    public PluginInstaller(string dataFolder, string pluginsFolder, FileLog log)
        : this(dataFolder, pluginsFolder, log, FolderMove.SameVolume)
    {
    }

    // 測試要模擬 plugins 在另一顆硬碟
    internal PluginInstaller(string dataFolder, string pluginsFolder, FileLog log, Func<string, string, bool> sameVolume)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentException.ThrowIfNullOrEmpty(pluginsFolder);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(sameVolume);

        _installs = Path.Combine(Path.GetFullPath(dataFolder), InstallsFolderName);
        _plugins = Path.GetFullPath(pluginsFolder);
        _log = log;
        _sameVolume = sameVolume;
        _pending = ReadPending();
    }

    /// <summary><see cref="Pending"/> 變了。在呼叫 <see cref="Stage"/> 或 <see cref="ApplyPending"/> 的執行緒上觸發，handler 丟的例外記到 log。</summary>
    public event Action? Changed;

    /// <summary>排隊中的安裝，依資料夾名稱排序。</summary>
    public IReadOnlyList<PendingInstall> Pending => _pending;

    /// <summary>按「安裝」之前檢查插件檔和已經裝好的插件會不會衝突，不寫任何檔案。</summary>
    /// <param name="package">檢查過的插件檔。</param>
    /// <param name="installed">載入好的插件，<see cref="PluginManager.Plugins"/>。</param>
    /// <param name="broken">沒有載入的插件，<see cref="PluginManager.Broken"/>。</param>
    /// <returns>同一個資料夾已經有插件的話是換版本，不然是新裝。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="PluginPackageException">別的資料夾已經裝了識別碼相同的插件。</exception>
    public InstallCheck Check(PluginPackage package, IReadOnlyList<PluginEntry> installed, IReadOnlyList<BrokenPlugin> broken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(broken);

        var manifest = package.Manifest;
        if (installed.FirstOrDefault(e => e.Info.Id == manifest.Id && !IsSameFolder(e.FolderName, manifest.Folder)) is { } sameId)
            throw new PluginPackageException($"已經裝了識別碼相同的插件「{sameId.Info.Name}」，沒有安裝");

        if (installed.FirstOrDefault(e => IsSameFolder(e.FolderName, manifest.Folder)) is { } current)
            return new InstallCheck(InstallKind.Replace, current.Info.Version);

        return broken.Any(b => IsSameFolder(b.FolderName, manifest.Folder))
            ? new InstallCheck(InstallKind.Replace, null)
            : new InstallCheck(InstallKind.New, null);
    }

    /// <summary>
    /// 把插件檔解到 <c>plugin-installs/{插件資料夾名稱}</c> 排隊，下次啟動才裝。同一個資料夾已經在排隊的話換成這一份。
    /// 先解到暫時資料夾，解好才換掉排隊中的，失敗的話排隊中的維持原樣，也不留下解到一半的檔案。
    /// </summary>
    /// <param name="package">檢查過的插件檔。</param>
    /// <exception cref="ArgumentNullException"><paramref name="package"/> 是 null。</exception>
    /// <exception cref="IOException">寫不進硬碟，原因已經記到 log。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫進資料資料夾，原因已經記到 log。</exception>
    /// <exception cref="PluginPackageException">解開的檔案比 zip 目錄寫的大，插件檔被改過。</exception>
    /// <exception cref="InvalidDataException">插件檔的壓縮資料壞掉。</exception>
    public void Stage(PluginPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = package.Manifest;

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_installs);
                var unpacked = Path.Combine(_installs, $".{manifest.Folder}-{Guid.NewGuid():N}");
                Unpack(package, unpacked);

                try
                {
                    Swap(unpacked, Path.Combine(_installs, manifest.Folder), _installs);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    TryDelete(unpacked);
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, ex);
                throw;
            }

            _pending = Sorted([.. _pending.Where(p => !IsSameFolder(p.FolderName, manifest.Folder)), new PendingInstall(manifest.Folder, manifest.Name, manifest.Version)]);
        }

        RaiseChanged();
    }

    /// <summary>
    /// 把排隊中的安裝搬進放插件的資料夾，換掉舊版。程式啟動時、<see cref="PluginManager.LoadAll"/> 之前呼叫，那時候插件的 DLL 還沒被鎖住。
    /// 搬不動的話舊版維持原樣，新版留著下次啟動再試。也會刪掉上次留下的暫時資料夾，刪不掉的記到 log。
    /// </summary>
    /// <returns>換不上去的插件，原因可以直接顯示，要放進「插件」畫面的沒有載入清單。</returns>
    public IReadOnlyList<BrokenPlugin> ApplyPending()
    {
        var failed = new List<BrokenPlugin>();
        bool changed;
        lock (_gate)
        {
            RemoveLeftovers();

            var sameVolume = _sameVolume(_installs, _plugins);
            var waiting = new List<PendingInstall>();
            foreach (var pending in _pending)
            {
                try
                {
                    Apply(pending.FolderName, sameVolume);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.Write($"{LogSource} {pending.FolderName}", ex);
                    failed.Add(new BrokenPlugin(pending.FolderName, NotApplied));
                    waiting.Add(pending);
                }
            }

            changed = waiting.Count != _pending.Count;
            _pending = waiting;
        }

        if (changed) RaiseChanged();
        return failed;
    }

    // Windows 的資料夾名稱不分大小寫
    private static bool IsSameFolder(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static List<PendingInstall> Sorted(IEnumerable<PendingInstall> pending) =>
        [.. pending.OrderBy(p => p.FolderName, StringComparer.OrdinalIgnoreCase)];

    private static void Unpack(PluginPackage package, string folder)
    {
        try
        {
            package.ExtractTo(folder);
        }
        catch (AggregateException ex)
        {
            // ExtractTo 解壓失敗，暫時資料夾也刪不掉。對呼叫的人來說一樣是寫不進硬碟，暫時資料夾下次啟動再刪
            throw new IOException("插件檔解壓失敗，暫時資料夾也刪不掉。", ex);
        }
    }

    private void Apply(string folderName, bool sameVolume)
    {
        var queued = Path.Combine(_installs, folderName);
        var target = Path.Combine(_plugins, folderName);
        Directory.CreateDirectory(_plugins);

        if (sameVolume)
        {
            Swap(queued, target, _installs);
            return;
        }

        // 不同硬碟之間不能改名。先複製到 plugins 那一顆硬碟，之後換新舊版都是同一顆硬碟裡的改名，失敗時舊版不會少檔案
        var copy = Path.Combine(_plugins, $"{CopyPrefix}{folderName}-{Guid.NewGuid():N}");
        FolderMove.Copy(queued, copy);
        try
        {
            Swap(copy, target, _plugins);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(copy);
            throw;
        }

        // 新版已經裝好了。先改成開頭是 . 的名稱再刪，刪到一半的不會被當成排隊中的安裝
        var done = Path.Combine(_installs, $".done-{folderName}-{Guid.NewGuid():N}");
        try
        {
            FolderMove.Move(queued, done);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 下次啟動會再裝一次同一個版本，不會壞掉
            _log.Write($"{LogSource} {folderName}", ex);
            return;
        }

        TryDelete(done);
    }

    // 把 source 換到 target。target 原本有東西的話先改名到 asideFolder，source 搬不過去就改回來。三個位置要在同一顆硬碟
    private void Swap(string source, string target, string asideFolder)
    {
        string? old = null;
        if (Directory.Exists(target))
        {
            old = Path.Combine(asideFolder, $"{OldPrefix}{Path.GetFileName(target)}-{Guid.NewGuid():N}");
            FolderMove.Move(target, old);
        }

        try
        {
            FolderMove.Move(source, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (old is not null) MoveBack(old, target);
            throw;
        }

        if (old is not null) TryDelete(old);
    }

    private void MoveBack(string old, string target)
    {
        try
        {
            FolderMove.Move(old, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    private IReadOnlyList<PendingInstall> ReadPending()
    {
        string[] folders;
        try
        {
            if (!Directory.Exists(_installs)) return [];
            folders = Directory.GetDirectories(_installs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return [];
        }

        var pending = new List<PendingInstall>();
        foreach (var folder in folders)
        {
            var name = Path.GetFileName(folder);
            if (name.StartsWith('.')) continue;

            var shownName = DisplayText.Clean(name, MaxFolderNameLength);
            try
            {
                // Stage 用說明檔的資料夾名稱建立資料夾，對不起來的不是 Stage 放的，不知道要裝到哪裡
                if (PluginManifest.ReadFrom(folder) is { } manifest && manifest.Folder == name)
                    pending.Add(new PendingInstall(name, manifest.Name, manifest.Version));
                else
                    _log.Write(LogSource, $"「{shownName}」不是插件檔解出來的資料夾，不會安裝。");
            }
            catch (Exception ex) when (ex is PluginPackageException or IOException or UnauthorizedAccessException)
            {
                _log.Write($"{LogSource} {shownName}", ex);
            }
        }

        return Sorted(pending);
    }

    private void RemoveLeftovers()
    {
        foreach (var folder in Folders(_installs, name => name.StartsWith('.'))) TryDelete(folder);
        foreach (var folder in Folders(_plugins, name => name.StartsWith(OldPrefix, StringComparison.Ordinal) || name.StartsWith(CopyPrefix, StringComparison.Ordinal)))
            TryDelete(folder);
    }

    private IEnumerable<string> Folders(string parent, Func<string, bool> isWanted)
    {
        try
        {
            if (!Directory.Exists(parent)) return [];
            return Directory.GetDirectories(parent).Where(f => isWanted(Path.GetFileName(f))).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return [];
        }
    }

    // 刪不掉的話下次 ApplyPending 再刪
    private void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    // 每個 handler 分開呼叫，一個壞掉時其他的還是收得到
    private void RaiseChanged()
    {
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _log.Write(LogSource, ex);
            }
        }
    }
}
