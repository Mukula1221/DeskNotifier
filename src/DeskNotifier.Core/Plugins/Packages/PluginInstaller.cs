using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskNotifier.PluginSdk;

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
/// <para>
/// <c>{資料資料夾}/plugins.json</c> 記著放插件的資料夾裡哪些資料夾是哪個插件。啟動時 <see cref="Prepare"/> 照它列出要載入的插件，
/// 載入後 <see cref="Commit"/> 照結果更新它。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。</para>
/// </remarks>
public sealed class PluginInstaller
{
    private const string InstallsFolderName = "plugin-installs";
    private const string InstalledFileName = "plugins.json";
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

    private readonly string _data;
    private readonly string _installs;
    private readonly string _plugins;
    private readonly JsonStore<InstalledPlugins> _installed;
    private readonly FileLog _log;
    private readonly Func<string, string, bool> _sameVolume;
    private readonly Action<string, string> _move;
    private readonly object _gate = new();
    private volatile IReadOnlyList<Queued> _queued;
    private volatile IReadOnlyList<BrokenPlugin> _unreadable;
    private volatile IReadOnlyList<BrokenPlugin> _prepareProblems = [];

    // plugins.json 不見或壞掉時，從插件資料夾裡的說明檔重建，不能把從插件檔裝的資料夾當成沒記錄的刪掉
    private bool _rebuild;

    // Prepare 整理過的清單。Prepare 存不進去的話，plugins.json 讀出來的還是整理前的內容
    private List<InstalledPlugin>? _prepared;

    /// <summary>
    /// 讀出 <c>plugins.json</c> 和 <c>plugin-installs</c> 裡排隊中的安裝。排隊的讀不出來的記到 log，<see cref="ApplyPending"/> 時回報。
    /// 上次 <see cref="Stage"/> 換到一半失敗、留在旁邊的排隊，先放回去再讀。
    /// </summary>
    /// <param name="dataFolder">程式的資料夾，<c>plugins.json</c> 和 <c>plugin-installs</c> 放在裡面。</param>
    /// <param name="pluginsFolder">放插件的資料夾，<see cref="Prepare"/> 列出裡面的插件。</param>
    /// <param name="log">記錄裝不上去的原因。</param>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 或 <paramref name="pluginsFolder"/> 是 null 或空字串。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> 是 null。</exception>
    /// <exception cref="IOException">
    /// 讀不到 <c>plugins.json</c>，或壞掉的 <c>plugins.json</c> 改不了名。不能當成沒有插件繼續，不然從插件檔裝的插件會被當成沒記錄的資料夾刪掉。檔案都沒有變。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀 <c>plugins.json</c>。檔案都沒有變。</exception>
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

        _data = Path.GetFullPath(dataFolder);
        _installs = Path.Combine(_data, InstallsFolderName);
        _plugins = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginsFolder));
        _log = log;
        _sameVolume = sameVolume;
        _move = move ?? FolderMove.Move;

        // 先讀 plugins.json，讀不到的話其他檔案都還沒動
        var installedPath = Path.Combine(_data, InstalledFileName);
        var existed = File.Exists(installedPath);
        _installed = new JsonStore<InstalledPlugins>(installedPath, InstalledPlugins.Empty);
        _rebuild = !existed || _installed.WasBroken;
        if (_installed.WasBroken) _log.Write(LogSource, $"{InstalledFileName} 壞掉了，已經改名留著，從插件資料夾重建");

        RestoreReplaced();
        (_queued, _unreadable) = ReadPending();
    }

    /// <summary><see cref="Pending"/> 變了。在呼叫 <see cref="Stage"/> 或 <see cref="ApplyPending"/> 的執行緒上觸發，handler 丟的例外記到 log。</summary>
    public event Action? Changed;

    /// <summary>排隊中的安裝，依資料夾名稱排序。讀不出來的不在裡面。</summary>
    public IReadOnlyList<PendingInstall> Pending => [.. _queued.Select(q => q.Install)];

    /// <summary>
    /// <see cref="Prepare"/> 遇到、要放進「插件」畫面沒有載入清單的問題，例如列不出放插件的資料夾。原因可以直接顯示。
    /// 交給 <see cref="PluginManager.LoadAll"/> 的 <c>notInstalled</c>。還沒呼叫 <see cref="Prepare"/> 時是空的。
    /// </summary>
    public IReadOnlyList<BrokenPlugin> PrepareProblems => _prepareProblems;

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
        if (installed.FirstOrDefault(e => e.Info.Id == manifest.Id && !IsSameFolder(e.FolderName, manifest.MainName)) is { } sameId)
            throw SameIdProblem(sameId.Info.Name);

        // 兩個都排進去的話，重新啟動後只有一個載入得了
        if (_queued.FirstOrDefault(q => q.Id == manifest.Id && !IsSameFolder(q.Install.FolderName, manifest.MainName)) is { } queued)
            throw SameIdProblem(queued.Install.Name);

        if (installed.FirstOrDefault(e => IsSameFolder(e.FolderName, manifest.MainName)) is { } current)
            return new InstallCheck(InstallKind.Replace, current.Info.Version);

        return broken.Any(b => IsSameFolder(b.Name, manifest.MainName))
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
                var unpacked = Path.Combine(_installs, TemporaryName(StagePrefix, manifest.MainName));
                Unpack(package, unpacked);

                try
                {
                    Swap(unpacked, Path.Combine(_installs, manifest.MainName), _installs, ReplacedPrefix);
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

            var added = new Queued(new PendingInstall(manifest.MainName, manifest.Name, manifest.Version), manifest.Id);
            _queued = Sorted([.. _queued.Where(q => !IsSameFolder(q.Install.FolderName, manifest.MainName)), added]);
            _unreadable = [.. _unreadable.Where(b => !IsSameFolder(b.Name, manifest.MainName))];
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
        return [.. failed.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// 整理放插件的資料夾和 <c>plugins.json</c>，回傳要載入的插件。程式啟動時、<see cref="ApplyPending"/> 之後、載入插件之前呼叫。
    /// <list type="bullet">
    /// <item>刪掉安裝流程自己建、沒有用到的資料夾：<c>.stage-</c> 開頭的，和名稱是 32 個十六進位字、<c>plugins.json</c> 卻沒有記錄的。</item>
    /// <item>其他開頭是 <c>.</c> 的資料夾不載入也不刪，可能是 <see cref="ApplyPending"/> 換版本時放到旁邊的唯一一份。</item>
    /// <item><c>plugins.json</c> 指到不存在的資料夾時，拿掉那一份。</item>
    /// <item>
    /// <c>plugins.json</c> 不見或壞掉時，從 32 個十六進位字的資料夾裡的說明檔重建紀錄。同一個識別碼版本最新的是排隊的新版，第二新的是現在用的，
    /// 只有一份的話是現在用的。版本一樣的只留資料夾名稱排前面的。其他的和說明檔讀不了的資料夾當成沒有記錄，刪掉。
    /// </item>
    /// <item>
    /// 其他名稱的資料夾是手動放的，主檔是「資料夾名稱.dll」。<c>plugins.json</c> 沒有指到它的話記成 <see cref="InstalledPlugin.Current"/>，
    /// 識別碼和版本要載入後才知道，先記 null。
    /// </item>
    /// </list>
    /// 刪不掉、存不進去的記到 log，照樣回傳要載入的插件。列不出放插件的資料夾時，問題放在 <see cref="PrepareProblems"/>。
    /// </summary>
    /// <returns>
    /// 要載入的插件，交給 <see cref="PluginManager.LoadAll"/>。順序照 <c>plugins.json</c>，這次才記進去的手動放的資料夾依名稱排在最後。
    /// 有排隊的新版時，<see cref="PluginCandidate.First"/> 是新版，<see cref="PluginCandidate.Fallback"/> 是現在用的那一份。
    /// </returns>
    public IReadOnlyList<PluginCandidate> Prepare()
    {
        lock (_gate)
        {
            var folders = ListPlugins();
            var plugins = Usable(_installed.Current.Plugins, folders);
            if (folders is not null)
            {
                if (_rebuild) plugins.AddRange(Rebuilt(folders.Where(IsInstalledFolder)));
                var recorded = Recorded(plugins);
                foreach (var name in folders.Where(n => n.StartsWith(StagePrefix, StringComparison.Ordinal) || (IsInstalledFolder(n) && !recorded.Contains(n))))
                    TryDelete(Path.Combine(_plugins, name));

                plugins.AddRange(folders
                    .Where(n => !n.StartsWith('.') && !IsInstalledFolder(n) && !recorded.Contains(n))
                    .Order(StringComparer.Ordinal)
                    .Select(n => new InstalledPlugin(null) { Current = new PluginCopy(n, n, n, null) }));
            }

            _prepareProblems = folders is null
                ? [new BrokenPlugin(Shown(Path.GetFileName(_plugins)), "讀不了放插件的資料夾，詳細內容在 log。")]
                : [];
            _prepared = plugins;

            // 重建的紀錄存進去之後，plugins.json 才算有記錄這些資料夾
            if (Save(plugins) && folders is not null) _rebuild = false;
            return [.. plugins.Select(Candidate)];
        }
    }

    /// <summary>
    /// 照載入的結果更新 <c>plugins.json</c>，再刪掉不用的資料夾。<see cref="PluginManager.LoadAll"/> 之後呼叫。
    /// <list type="bullet">
    /// <item>排隊的新版載入了：新版變成現在用的，刪掉舊的那一份。</item>
    /// <item>排隊的新版沒有載入：拿掉排隊，刪掉新版，下次啟動不再試。</item>
    /// <item>手動放的資料夾載入了：記下識別碼、名稱和版本。<see cref="ApplyPending"/> 會在同一個資料夾裡換版本，所以每次都要記。</item>
    /// </list>
    /// <c>plugins.json</c> 有變才存。存不進去的話什麼都不刪，下次啟動照舊再來一次。刪不掉的資料夾只記 log，不重試。
    /// </summary>
    /// <param name="results"><see cref="PluginManager.LoadAll"/> 的結果。</param>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> 是 null。</exception>
    public void Commit(IReadOnlyList<CandidateResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        lock (_gate)
        {
            // JsonStore 不替清單裡的項目檢查 null
            var plugins = (_prepared ?? _installed.Current.Plugins).OfType<InstalledPlugin>().ToList();
            var unused = new List<string>();
            foreach (var result in results)
            {
                var first = Path.GetFileName(Path.TrimEndingDirectorySeparator(result.Candidate.First.Path));
                var index = plugins.FindIndex(p => IsSameFolder(p.Pending?.Folder, first));
                if (index >= 0)
                {
                    var plugin = plugins[index];
                    if (result.FirstLoaded && plugin.Current is { } old) unused.Add(old.Folder);
                    if (!result.FirstLoaded) unused.Add(plugin.Pending!.Folder);
                    plugins[index] = plugin with { Current = result.FirstLoaded ? plugin.Pending : plugin.Current, Pending = null };
                }
                else
                {
                    index = plugins.FindIndex(p => IsSameFolder(p.Current?.Folder, first));
                }

                if (index >= 0 && result.Loaded is { } info && plugins[index].Current is { } current && !IsInstalledFolder(current.Folder))
                    plugins[index] = Refreshed(plugins, index, info);
            }

            plugins.RemoveAll(p => p.Current is null && p.Pending is null);
            if (!Save(plugins)) return;
            foreach (var folder in unused) Remove(folder);
        }
    }

    /// <summary>安裝時建立的暫時資料夾名稱：<c>{開頭}{插件資料夾名稱}-{亂數}</c>。</summary>
    internal static string TemporaryName(string prefix, string folderName) => $"{prefix}{folderName}-{Guid.NewGuid():N}";

    // Windows 的資料夾名稱不分大小寫
    private static bool IsSameFolder(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    /// <summary>是不是從插件檔裝的插件的資料夾名稱：Guid 的 N 格式，32 個小寫十六進位字。</summary>
    internal static bool IsInstalledFolder(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

    private static HashSet<string> Recorded(IEnumerable<InstalledPlugin> plugins) =>
        plugins.SelectMany(p => new[] { p.Current?.Folder, p.Pending?.Folder }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private PluginFolder FolderOf(PluginCopy copy) => new(Path.Combine(_plugins, copy.Folder), copy.MainName);

    // 手動放的資料夾沒有說明檔，載入失敗時只能用資料夾名稱
    private PluginCandidate Candidate(InstalledPlugin plugin) => plugin.Pending is { } pending
        ? new(FolderOf(pending), plugin.Current is { } current ? FolderOf(current) : null, plugin.Id, pending.Name, pending.Version, plugin.Current?.Version)
        : new(FolderOf(plugin.Current!), null, plugin.Id, IsInstalledFolder(plugin.Current!.Folder) ? plugin.Current.Name : plugin.Current.Folder, null, null);

    // plugins.json 可能被改過。資料夾名稱不是 plugins 裡的資料夾、主檔名稱不對、或兩筆指到同一個資料夾的，載入或刪除時會動到別的地方，都拿掉。
    // folders 是 null 代表列不出 plugins 裡的資料夾，這時候不知道哪些不見了
    private List<InstalledPlugin> Usable(IReadOnlyList<InstalledPlugin> plugins, HashSet<string>? folders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usable = new List<InstalledPlugin>();
        foreach (var plugin in plugins.OfType<InstalledPlugin>())
        {
            var kept = plugin with { Current = Kept(plugin.Current), Pending = Kept(plugin.Pending) };
            if (kept.Current is not null || kept.Pending is not null) usable.Add(kept);
        }

        return usable;

        PluginCopy? Kept(PluginCopy? copy)
        {
            if (copy is null) return null;

            // JsonStore 不替清單裡的項目檢查 null，少了欄位的會讀成 null
            var isValid = copy is { Folder.Length: > 0, MainName: not null, Name: not null }
                && copy.Folder == Path.GetFileName(copy.Folder) && !copy.Folder.StartsWith('.')
                && copy.Folder.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                && (IsInstalledFolder(copy.Folder) ? copy.Version is not null && PluginManifest.IsMainName(copy.MainName) : copy.MainName == copy.Folder);
            if (isValid && (folders?.Contains(copy.Folder) ?? true) && seen.Add(copy.Folder)) return copy;

            _log.Write(LogSource, $"{InstalledFileName} 記的「{Shown(copy.Folder ?? "")}」資料夾不見了或不能用，拿掉這一份。");
            return null;
        }
    }

    // 只記載入好的插件給的值。識別碼已經是別的插件的話不記，plugins.json 一個識別碼只能有一筆
    private static InstalledPlugin Refreshed(List<InstalledPlugin> plugins, int index, PluginInfo info)
    {
        var plugin = plugins[index];
        var isTaken = plugins.Where((p, i) => i != index).Any(p => p.Id == info.Id);
        return plugin with
        {
            Id = isTaken ? plugin.Id : info.Id,
            Current = plugin.Current! with { Name = info.Name, Version = info.Version },
        };
    }

    // plugins.json 不見或壞掉時，從說明檔重建從插件檔裝的資料夾的紀錄。沒有重建進去的資料夾，Prepare 會當成沒記錄的刪掉
    private List<InstalledPlugin> Rebuilt(IEnumerable<string> installedFolders)
    {
        var copies = new List<(string Id, PluginCopy Copy)>();
        foreach (var name in installedFolders.Order(StringComparer.Ordinal))
        {
            PluginManifest? manifest;
            try
            {
                manifest = PluginManifest.ReadFrom(Path.Combine(_plugins, name));
            }
            catch (Exception ex) when (ex is PluginPackageException or IOException or UnauthorizedAccessException)
            {
                _log.Write($"{LogSource} {name}", ex);
                manifest = null;
            }

            if (manifest is null) _log.Write(LogSource, $"重建 {InstalledFileName}：「{name}」讀不了說明檔，刪掉。");
            else copies.Add((manifest.Id, new PluginCopy(name, manifest.MainName, manifest.Name, manifest.Version)));
        }

        var rebuilt = new List<InstalledPlugin>();
        foreach (var group in copies.GroupBy(c => c.Id, StringComparer.Ordinal))
        {
            // 版本由新到舊，版本一樣的只留資料夾名稱排前面的
            var kept = group.Select(c => c.Copy).OrderByDescending(c => c.Version).ThenBy(c => c.Folder, StringComparer.Ordinal)
                .DistinctBy(c => c.Version).Take(2).ToList();
            var plugin = kept.Count == 1
                ? new InstalledPlugin(group.Key) { Current = kept[0] }
                : new InstalledPlugin(group.Key) { Current = kept[1], Pending = kept[0] };
            rebuilt.Add(plugin);

            _log.Write(LogSource, $"重建 {InstalledFileName}：「{Shown(kept[0].Name)}」現在用的是 {plugin.Current!.Folder}，排隊的新版是 {plugin.Pending?.Folder ?? "（沒有）"}。");
            foreach (var extra in group.Select(c => c.Copy).Except(kept))
                _log.Write(LogSource, $"重建 {InstalledFileName}：「{Shown(extra.Name)}」{extra.Version} 的 {extra.Folder} 用不到，刪掉。");
        }

        return rebuilt;
    }

    // 回傳 null 代表列不出來
    private HashSet<string>? ListPlugins()
    {
        try
        {
            return Directory.GetDirectories(_plugins).Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (DirectoryNotFoundException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return null;
        }
    }

    // 沒有變就不寫，每次啟動都寫的話，防毒軟體鎖住檔案時每次都會記一筆 log
    private bool Save(List<InstalledPlugin> plugins)
    {
        if (plugins.SequenceEqual(_installed.Current.Plugins)) return true;

        try
        {
            Directory.CreateDirectory(_data);
            _installed.Update(_ => new InstalledPlugins(plugins));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return false;
        }
    }

    // 先改成 .stage- 開頭再刪。載入過的 DLL 被這個程式鎖到結束，刪不完的留著，下次 Prepare 刪掉，不會被當成插件
    private void Remove(string folderName)
    {
        var trash = Path.Combine(_plugins, TemporaryName(StagePrefix, folderName));
        try
        {
            _move(Path.Combine(_plugins, folderName), trash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return;
        }

        TryDelete(trash);
    }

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
                if (PluginManifest.ReadFrom(folder) is { } manifest && manifest.MainName == name)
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

    // 刪不掉的話記到 log，下次啟動時 ApplyPending 或 Prepare 再刪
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
