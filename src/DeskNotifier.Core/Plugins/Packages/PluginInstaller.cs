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
/// <para>
/// <c>plugin-installs</c> 裡開頭是 <c>.</c> 的資料夾是解到一半或等著刪的，不算排隊中的安裝，<see cref="ApplyPending"/> 會刪掉。
/// 例外是換版本時放到旁邊的舊版（<c>.old-</c> 開頭）：放插件的資料夾裡沒有完整的這個插件時，舊版是唯一的一份，會先放回去。
/// 還有 <see cref="Stage"/> 換下來的排隊（<c>.replaced-</c> 開頭）：同一個資料夾沒有在排隊的話，它是唯一的一份，
/// 建立 <see cref="PluginInstaller"/> 時改回排隊中的安裝，改不回去就留到下次。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。</para>
/// </remarks>
public sealed class PluginInstaller
{
    private const string InstallsFolderName = "plugin-installs";
    private const string LogSource = "安裝插件";
    private const string NotApplied = "新版裝不上去，下次啟動會再試，詳細內容在 log";
    private const string Damaged = "新版的檔案壞了，裝不上去，詳細內容在 log";
    private const int MaxFolderNameLength = 100;

    // 換下來的舊版和跨硬碟複製的新版。plugins 資料夾裡只會動這兩種開頭的資料夾，其他的可能是使用者自己放的
    private const string OldPrefix = ".old-";
    private const string CopyPrefix = ".new-";

    // Stage 換下來的舊的排隊。跟 OldPrefix 分開，啟動時才不會把沒裝過的排隊當成舊版放進 plugins
    private const string ReplacedPrefix = ".replaced-";

    private const string DonePrefix = ".done-";

    /// <summary>Stage 解壓用的暫時資料夾名稱的開頭。</summary>
    /// <remarks>
    /// 每種暫時資料夾的開頭都要固定，而且不能是另一種的開頭。插件資料夾可以叫 <c>old-foo</c>，只用 <c>.</c> 的話，
    /// 解壓用的資料夾會變成 <c>.old-foo-{亂數}</c>，啟動時被當成插件 <c>foo</c> 的舊版放進 plugins。
    /// </remarks>
    internal const string StagePrefix = ".stage-";

    private readonly string _installs;
    private readonly string _plugins;
    private readonly FileLog _log;
    private readonly Func<string, string, bool> _sameVolume;
    private readonly Action<string, string> _move;
    private readonly object _gate = new();
    private volatile IReadOnlyList<Queued> _queued;
    private volatile IReadOnlyList<BrokenPlugin> _unreadable;

    /// <summary>
    /// 讀出 <c>plugin-installs</c> 裡排隊中的安裝。讀不出來的記到 log，<see cref="ApplyPending"/> 時回報。
    /// 上次 <see cref="Stage"/> 換到一半失敗、留在旁邊的排隊，先放回去再讀。
    /// </summary>
    /// <param name="dataFolder">程式的資料夾，<c>plugin-installs</c> 放在裡面。</param>
    /// <param name="pluginsFolder">放插件的資料夾，<see cref="PluginManager.LoadAll"/> 載入的那一個。</param>
    /// <param name="log">記錄裝不上去的原因。</param>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 或 <paramref name="pluginsFolder"/> 是 null 或空字串。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> 是 null。</exception>
    public PluginInstaller(string dataFolder, string pluginsFolder, FileLog log)
        : this(dataFolder, pluginsFolder, log, FolderMove.SameVolume)
    {
    }

    // 測試要模擬 plugins 在另一顆硬碟，或是指到另一顆硬碟的 junction
    internal PluginInstaller(
        string dataFolder, string pluginsFolder, FileLog log, Func<string, string, bool> sameVolume, Action<string, string>? move = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentException.ThrowIfNullOrEmpty(pluginsFolder);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(sameVolume);

        _installs = Path.Combine(Path.GetFullPath(dataFolder), InstallsFolderName);
        _plugins = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginsFolder));
        _log = log;
        _sameVolume = sameVolume;
        _move = move ?? FolderMove.Move;
        RestoreReplaced();
        (_queued, _unreadable) = ReadPending();
    }

    /// <summary><see cref="Pending"/> 變了。在呼叫 <see cref="Stage"/> 或 <see cref="ApplyPending"/> 的執行緒上觸發，handler 丟的例外記到 log。</summary>
    public event Action? Changed;

    /// <summary>排隊中的安裝，依資料夾名稱排序。讀不出來的不在裡面。</summary>
    public IReadOnlyList<PendingInstall> Pending => [.. _queued.Select(q => q.Install)];

    /// <summary>按「安裝」之前檢查插件檔和已經裝好、已經排隊的插件會不會衝突，不寫任何檔案。</summary>
    /// <param name="package">檢查過的插件檔。</param>
    /// <param name="installed">載入好的插件，<see cref="PluginManager.Plugins"/>。</param>
    /// <param name="broken">沒有載入的插件，<see cref="PluginManager.Broken"/>。</param>
    /// <returns>同一個資料夾已經有插件的話是換版本，不然是新裝。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="PluginPackageException">別的資料夾已經裝了或排了識別碼相同的插件。</exception>
    public InstallCheck Check(PluginPackage package, IReadOnlyList<PluginEntry> installed, IReadOnlyList<BrokenPlugin> broken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(broken);

        var manifest = package.Manifest;
        if (installed.FirstOrDefault(e => e.Info.Id == manifest.Id && !IsSameFolder(e.FolderName, manifest.Folder)) is { } sameId)
            throw SameIdProblem(sameId.Info.Name);

        // 兩個都排進去的話，重新啟動後只有一個載入得了
        if (_queued.FirstOrDefault(q => q.Id == manifest.Id && !IsSameFolder(q.Install.FolderName, manifest.Folder)) is { } queued)
            throw SameIdProblem(queued.Install.Name);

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
                var unpacked = Path.Combine(_installs, TemporaryName(StagePrefix, manifest.Folder));
                Unpack(package, unpacked);

                try
                {
                    Swap(unpacked, Path.Combine(_installs, manifest.Folder), _installs, ReplacedPrefix);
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

            var added = new Queued(new PendingInstall(manifest.Folder, manifest.Name, manifest.Version), manifest.Id);
            _queued = Sorted([.. _queued.Where(q => !IsSameFolder(q.Install.FolderName, manifest.Folder)), added]);
            _unreadable = [.. _unreadable.Where(b => !IsSameFolder(b.FolderName, manifest.Folder))];
        }

        RaiseChanged();
    }

    /// <summary>
    /// 把排隊中的安裝搬進放插件的資料夾，換掉舊版。程式啟動時、<see cref="PluginManager.LoadAll"/> 之前呼叫，那時候插件的 DLL 還沒被鎖住。
    /// 搬不動的話舊版維持原樣，新版留著下次啟動再試。
    /// 也會處理上次留下的暫時資料夾：沒裝好的舊版放回去，放不回去的排隊留著，其他的刪掉，刪不掉的記到 log。
    /// </summary>
    /// <returns>換不上去和讀不出來的排隊，依資料夾名稱排序。原因可以直接顯示，要放進「插件」畫面的沒有載入清單。</returns>
    public IReadOnlyList<BrokenPlugin> ApplyPending()
    {
        var failed = new List<BrokenPlugin>();
        bool changed;
        lock (_gate)
        {
            RemoveLeftovers();

            var sameVolume = _sameVolume(_installs, _plugins);
            var waiting = new List<Queued>();
            foreach (var queued in _queued)
            {
                var folderName = queued.Install.FolderName;
                try
                {
                    Apply(folderName, sameVolume);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.Write($"{LogSource} {folderName}", ex);
                    failed.Add(new BrokenPlugin(folderName, NotApplied));
                    waiting.Add(queued);
                }
            }

            changed = waiting.Count != _queued.Count;
            _queued = waiting;
            failed.AddRange(_unreadable);
        }

        if (changed) RaiseChanged();
        return [.. failed.OrderBy(b => b.FolderName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>安裝時建立的暫時資料夾名稱：<c>{開頭}{插件資料夾名稱}-{亂數}</c>。</summary>
    internal static string TemporaryName(string prefix, string folderName) => $"{prefix}{folderName}-{Guid.NewGuid():N}";

    // Windows 的資料夾名稱不分大小寫
    private static bool IsSameFolder(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static PluginPackageException SameIdProblem(string name) => new($"已經裝了識別碼相同的插件「{name}」，沒有安裝");

    private static List<Queued> Sorted(IEnumerable<Queued> queued) =>
        [.. queued.OrderBy(q => q.Install.FolderName, StringComparer.OrdinalIgnoreCase)];

    private static string Shown(string folderName) =>
        DisplayText.Clean(folderName, MaxFolderNameLength) is { Length: > 0 } cleaned ? cleaned : "（沒有名稱）";

    // 主檔在不在。改名是一次完成的，所以有主檔的資料夾就是一份完整的插件
    private static bool HasMainFile(string folder, string folderName) => File.Exists(Path.Combine(folder, $"{folderName}.dll"));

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

        if (sameVolume && Renamed(() => Swap(queued, target, _installs, OldPrefix))) return;

        // 不同硬碟之間不能改名。先複製到 plugins 那一顆硬碟，之後換新舊版都是同一顆硬碟裡的改名，失敗時舊版不會少檔案
        var copy = Path.Combine(_plugins, TemporaryName(CopyPrefix, folderName));
        FolderMove.Copy(queued, copy);
        try
        {
            Swap(copy, target, _plugins, OldPrefix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(copy);
            throw;
        }

        // 新版已經裝好了。先改成開頭是 . 的名稱再刪，刪到一半的不會被當成排隊中的安裝
        var done = Path.Combine(_installs, TemporaryName(DonePrefix, folderName));
        try
        {
            _move(queued, done);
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
    private void Swap(string source, string target, string asideFolder, string asidePrefix)
    {
        string? old = null;
        if (Directory.Exists(target))
        {
            old = Path.Combine(asideFolder, TemporaryName(asidePrefix, Path.GetFileName(target)));
            _move(target, old);
        }

        try
        {
            _move(source, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (old is not null) MoveBack(old, target);
            throw;
        }

        if (old is not null) TryDelete(old);
    }

    // 磁碟機代號一樣，中間卻有指到別顆硬碟的 junction 時，第一次改名就會失敗，還沒動到任何資料夾。回傳 false 要改用複製
    private static bool Renamed(Action rename)
    {
        try
        {
            rename();
            return true;
        }
        catch (IOException ex) when (FolderMove.IsOtherVolume(ex))
        {
            return false;
        }
    }

    // 改不回去的話，下次啟動會先把它放回去
    private void MoveBack(string old, string target)
    {
        try
        {
            _move(old, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    private (IReadOnlyList<Queued> Queued, IReadOnlyList<BrokenPlugin> Unreadable) ReadPending()
    {
        string[] folders;
        try
        {
            if (!Directory.Exists(_installs)) return ([], []);
            folders = Directory.GetDirectories(_installs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return ([], [new BrokenPlugin(InstallsFolderName, NotApplied)]);
        }

        var queued = new List<Queued>();
        var unreadable = new List<BrokenPlugin>();
        foreach (var folder in folders)
        {
            var name = Path.GetFileName(folder);
            if (name.StartsWith('.')) continue;

            var shownName = Shown(name);
            try
            {
                // Stage 用說明檔的資料夾名稱建立資料夾，對不起來的不是 Stage 放的，不知道要裝到哪裡
                if (PluginManifest.ReadFrom(folder) is { } manifest && manifest.Folder == name)
                {
                    queued.Add(new Queued(new PendingInstall(name, manifest.Name, manifest.Version), manifest.Id));
                    continue;
                }

                _log.Write(LogSource, $"排隊的「{shownName}」沒有說明檔，或說明檔寫的資料夾名稱不同，不會安裝。");
                unreadable.Add(new BrokenPlugin(shownName, Damaged));
            }
            catch (PluginPackageException ex)
            {
                _log.Write($"{LogSource} {shownName}", ex);
                unreadable.Add(new BrokenPlugin(shownName, ex.Message == PluginPackage.NewerFormat ? ex.Message : Damaged));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write($"{LogSource} {shownName}", ex);
                unreadable.Add(new BrokenPlugin(shownName, NotApplied));
            }
        }

        return (Sorted(queued), unreadable);
    }

    // Stage 換下來的排隊，名稱是 .replaced-{插件資料夾名稱}-{亂數}。新的搬不進來、舊的也改不回去時會留著，畫面上寫的卻還是這一份在排隊
    private void RestoreReplaced()
    {
        foreach (var aside in Folders(_installs, IsReplacedQueue))
        {
            if (OriginalPath(Path.GetFileName(aside), ReplacedPrefix, _installs) is not { } queued || Path.Exists(queued)) continue;

            try
            {
                _move(aside, queued);
                _log.Write(LogSource, $"上次換排隊沒有完成，「{Shown(Path.GetFileName(queued))}」原本排隊的那一份放回去了。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, ex);
            }
        }
    }

    private void RemoveLeftovers()
    {
        foreach (var aside in Folders(_installs, IsOldVersion).Concat(Folders(_plugins, IsOldVersion))) RestoreOrDelete(aside);
        foreach (var folder in Folders(_installs, name => name.StartsWith('.') && !IsOldVersion(name) && !IsOnlyCopy(name))) TryDelete(folder);
        foreach (var folder in Folders(_plugins, name => name.StartsWith(CopyPrefix, StringComparison.Ordinal))) TryDelete(folder);

        static bool IsOldVersion(string name) => name.StartsWith(OldPrefix, StringComparison.Ordinal);

        // 建立時放不回去的排隊是唯一的一份，留著下次啟動再放
        bool IsOnlyCopy(string name) =>
            IsReplacedQueue(name) && OriginalPath(name, ReplacedPrefix, _installs) is { } queued && !Path.Exists(queued);
    }

    private static bool IsReplacedQueue(string name) => name.StartsWith(ReplacedPrefix, StringComparison.Ordinal);

    // 放到旁邊的資料夾名稱是 {開頭}{插件資料夾名稱}-{亂數}，回傳它原本在 parent 裡的位置。名稱是 .. 這類、會指到 parent 外面的話是 null
    private static string? OriginalPath(string asideName, string prefix, string parent)
    {
        var dash = asideName.LastIndexOf('-');
        var folderName = dash > prefix.Length ? asideName[prefix.Length..dash] : "";
        var original = Path.Combine(parent, folderName);
        return folderName.Length > 0 && string.Equals(Path.GetDirectoryName(Path.GetFullPath(original)), parent, StringComparison.OrdinalIgnoreCase)
            ? original
            : null;
    }

    // 放到旁邊的舊版，名稱是 .old-{插件資料夾名稱}-{亂數}。換版本中途失敗或當掉時，它可能是這個插件唯一完整的一份
    private void RestoreOrDelete(string aside)
    {
        var target = OriginalPath(Path.GetFileName(aside), OldPrefix, _plugins);
        var folderName = Path.GetFileName(target) ?? "";
        if (target is null || !HasMainFile(aside, folderName) || HasMainFile(target, folderName))
        {
            TryDelete(aside);
            return;
        }

        if (Path.Exists(target))
        {
            // 不知道 plugins 裡那一份是什麼，兩邊都不動，交給使用者看 log
            _log.Write(LogSource, $"「{Shown(folderName)}」的資料夾不完整，換版本前的舊版留在 {aside}。");
            return;
        }

        try
        {
            Directory.CreateDirectory(_plugins);
            if (!_sameVolume(aside, _plugins) || !Renamed(() => _move(aside, target)))
            {
                FolderMove.Copy(aside, target);
                TryDelete(aside);
            }

            _log.Write(LogSource, $"上次換版本沒有完成，「{Shown(folderName)}」的舊版放回去了。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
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

    // 識別碼只有 Check 用得到，不放進公開的 PendingInstall
    private sealed record Queued(PendingInstall Install, string Id);
}
