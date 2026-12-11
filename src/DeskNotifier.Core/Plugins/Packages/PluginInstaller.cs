using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>排隊中的安裝：重新啟動後才會裝好的插件。</summary>
/// <param name="Id">插件的識別碼。</param>
/// <param name="Name">插件的名稱，整理過，可以直接顯示。</param>
/// <param name="Version">插件的版本。</param>
/// <param name="Folder">排隊那一份的資料夾名稱，是 <c>plugins</c> 裡的資料夾。</param>
/// <param name="IsNew">沒有現在用的那一份：新裝，或排定移除後又裝了同一個插件。</param>
public sealed record PendingInstall(string Id, string Name, Version Version, string Folder, bool IsNew);

/// <summary>排定移除：重新啟動時才會刪掉資料夾的插件。</summary>
/// <param name="Id">插件的識別碼。手動放的資料夾還沒載入過的話是 null。</param>
/// <param name="Name">插件的名稱，整理過，可以直接顯示。</param>
public sealed record PendingRemoval(string? Id, string Name);

/// <summary><see cref="PluginInstaller.MarkRemoved"/> 做了什麼。</summary>
public enum RemoveMark
{
    /// <summary>排定移除，現在用的那一份下次啟動刪掉。排隊的新版已經刪掉。</summary>
    Removed,

    /// <summary>只有排隊的新版，已經刪掉，等於取消安裝。</summary>
    InstallCancelled,
}

/// <summary>按「安裝」之後，插件檔寫不進硬碟。</summary>
/// <param name="message">給使用者看的說明，可以直接顯示。</param>
/// <param name="innerException">寫硬碟時丟的例外，已經記到 log。</param>
public sealed class PluginInstallException(string message, Exception innerException) : Exception(message, innerException);

/// <summary>插件檔是新裝還是換版本。</summary>
public enum InstallKind
{
    /// <summary>還沒有裝過識別碼相同的插件。</summary>
    New,

    /// <summary>換掉識別碼相同的插件，包含沒有載入的和排隊中的。</summary>
    Replace,
}

/// <summary>按「安裝」之前檢查的結果。</summary>
/// <param name="Kind">新裝還是換版本。</param>
/// <param name="CurrentVersion">換版本時，現在用的那一份的版本。新裝、還沒有現在用的那一份，或不知道版本時是 null。</param>
public sealed record InstallCheck(InstallKind Kind, Version? CurrentVersion);

/// <summary>
/// 安裝插件檔。程式載入過的插件 DLL 被 Windows 鎖住，執行中換不掉，所以 <see cref="Stage"/> 把插件檔解到放插件的資料夾裡一個新的
/// <c>{uuid}</c> 資料夾，記成 <c>plugins.json</c> 裡排隊的新版，下次啟動才載入。
/// 移除也一樣，<see cref="MarkRemoved"/> 只記成排定移除，下次啟動才刪資料夾。
/// </summary>
/// <remarks>
/// <para>
/// <c>{資料資料夾}/plugins.json</c> 記著放插件的資料夾裡哪些資料夾是哪個插件。啟動時 <see cref="Prepare"/> 照它列出要載入的插件，
/// 載入後 <see cref="Commit"/> 照結果更新它。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。</para>
/// </remarks>
public sealed class PluginInstaller
{
    private const string InstalledFileName = "plugins.json";
    private const string LogSource = "安裝插件";
    private const int MaxFolderNameLength = 100;
    private const string NoName = "（沒有名稱）";

    /// <summary>安裝流程自己建、用完要刪的資料夾名稱的開頭：<see cref="Stage"/> 解壓用的，和刪除前先改名的。<see cref="Prepare"/> 會刪掉。</summary>
    internal const string StagePrefix = ".stage-";

    private readonly string _data;
    private readonly string _plugins;
    private readonly JsonStore<InstalledPlugins> _installed;
    private readonly FileLog _log;
    private readonly Action<string, string> _move;
    private readonly object _gate = new();
    private volatile IReadOnlyList<BrokenPlugin> _prepareProblems = [];

    // plugins.json 不見或壞掉時，從插件資料夾裡的說明檔重建，不能把從插件檔裝的資料夾當成沒記錄的刪掉
    // IsListReady 不拿鎖讀，Stage 解壓時拿著鎖，畫面的執行緒不能等
    private volatile bool _rebuild;

    // 整理過的清單。Prepare 或 Commit 存不進去的話，plugins.json 讀出來的還是整理前的內容。還沒呼叫 Prepare 時是 null
    private volatile IReadOnlyList<InstalledPlugin>? _latest;

    /// <summary>讀出 <c>plugins.json</c>。</summary>
    /// <param name="dataFolder">程式的資料夾，<c>plugins.json</c> 放在裡面。</param>
    /// <param name="pluginsFolder">放插件的資料夾，<see cref="Prepare"/> 列出裡面的插件，<see cref="Stage"/> 把插件檔解到裡面。</param>
    /// <param name="log">記錄裝不上去的原因。</param>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 或 <paramref name="pluginsFolder"/> 是 null 或空字串。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> 是 null。</exception>
    /// <exception cref="IOException">
    /// 讀不到 <c>plugins.json</c>，或壞掉的 <c>plugins.json</c> 改不了名。不能當成沒有插件繼續，不然從插件檔裝的插件會被當成沒記錄的資料夾刪掉。檔案都沒有變。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀 <c>plugins.json</c>。檔案都沒有變。</exception>
    public PluginInstaller(string dataFolder, string pluginsFolder, FileLog log)
        : this(dataFolder, pluginsFolder, log, null)
    {
    }

    // 測試要讓改名失敗，像資料夾被別的程式開著
    internal PluginInstaller(string dataFolder, string pluginsFolder, FileLog log, Action<string, string>? move)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentException.ThrowIfNullOrEmpty(pluginsFolder);
        ArgumentNullException.ThrowIfNull(log);

        _data = Path.GetFullPath(dataFolder);
        _plugins = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginsFolder));
        _log = log;
        _move = move ?? FolderMove.Move;

        var installedPath = Path.Combine(_data, InstalledFileName);
        var existed = File.Exists(installedPath);
        _installed = new JsonStore<InstalledPlugins>(installedPath, InstalledPlugins.Empty);
        _rebuild = !existed || _installed.WasBroken;
        if (_installed.WasBroken) _log.Write(LogSource, $"{InstalledFileName} 壞掉了，已經改名留著，從插件資料夾重建");
    }

    /// <summary>
    /// <see cref="Pending"/> 或 <see cref="Removals"/> 變了。在呼叫 <see cref="Stage"/>、<see cref="MarkRemoved"/> 或 <see cref="Commit"/> 的執行緒上觸發，
    /// handler 丟的例外記到 log。
    /// </summary>
    public event Action? Changed;

    /// <summary>排隊中的安裝，順序照 <c>plugins.json</c>。排定移除的不算。</summary>
    public IReadOnlyList<PendingInstall> Pending =>
    [
        .. Latest()
            .Where(p => p is { Id: not null, IsRemoving: false, Pending: { Folder: not null, Name: not null, Version: not null } })
            .Select(p => new PendingInstall(p.Id!, ShownName(p.Pending!.Name, p.Id!), p.Pending.Version!, p.Pending.Folder, p.Current is null)),
    ];

    /// <summary><c>plugins.json</c> 裡的每一筆，順序照 <c>plugins.json</c>，包括排定移除的和手動放的資料夾。</summary>
    public IReadOnlyList<InstalledPlugin> Installed => [.. Latest()];

    /// <summary>排定移除、重新啟動時才會刪掉資料夾的插件，順序照 <c>plugins.json</c>。</summary>
    public IReadOnlyList<PendingRemoval> Removals =>
    [
        .. Latest()
            .Where(p => p.IsRemoving)
            .Select(p => new PendingRemoval(p.Id, ShownName(p.Name ?? p.Id ?? Discards(p).FirstOrDefault() ?? "", p.Id ?? NoName))),
    ];

    /// <summary>
    /// <c>plugins.json</c> 已經重建好，而且列得出放插件的資料夾。false 時 <see cref="Stage"/> 和 <see cref="MarkRemoved"/> 都會失敗，
    /// 因為存進去的清單可能少了裝好的插件。<c>plugins.json</c> 不見或壞掉、還沒重建好時，每次讀都會列一次放插件的資料夾。
    /// 讀的時候不寫 log 也不改狀態，列不出來的原因等 <see cref="Stage"/> 或 <see cref="MarkRemoved"/> 真的失敗時才記。
    /// </summary>
    public bool IsListReady => !_rebuild || ListPlugins(writeLog: false) is not null;

    /// <summary>
    /// <c>plugins.json</c> 有記著這個資料夾：某一筆現在用的、排隊的，或重新啟動時要刪的。不寫檔也不改狀態，讀的時候不寫 log。
    /// </summary>
    /// <remarks>
    /// 新裝的插件載入失敗時，<see cref="Commit"/> 會拿掉那一筆、刪掉資料夾，但「插件」畫面沒有載入的那一列還指著它。
    /// <c>plugins.json</c> 還沒重建好時，放插件的資料夾裡從插件檔裝的資料夾重建時都會記進去，所以也算有記著。
    /// 列不出放插件的資料夾時不知道，回傳 true，讓 <see cref="MarkRemoved"/> 說明為什麼不能移除。
    /// </remarks>
    /// <param name="folder">資料夾名稱，是 <c>plugins</c> 裡的資料夾。</param>
    /// <exception cref="ArgumentException"><paramref name="folder"/> 是 null 或空字串。</exception>
    public bool IsRecorded(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (Latest().Any(p => IsSameFolder(p.Current?.Folder, folder) || IsSameFolder(p.Pending?.Folder, folder) || Discards(p).Any(d => IsSameFolder(d, folder))))
            return true;
        if (!_rebuild) return false;

        var folders = ListPlugins(writeLog: false);
        return folders is null || (IsInstalledFolder(folder) && folders.Contains(folder));
    }

    /// <summary>
    /// <see cref="Prepare"/> 遇到、要放進「插件」畫面沒有載入清單的問題，例如列不出放插件的資料夾。原因可以直接顯示。
    /// 交給 <see cref="PluginManager.LoadAll"/> 的 <c>notInstalled</c>。還沒呼叫 <see cref="Prepare"/> 時是空的。
    /// </summary>
    public IReadOnlyList<BrokenPlugin> PrepareProblems => _prepareProblems;

    /// <summary>按「安裝」之前，用識別碼檢查插件檔是新裝還是換版本，不寫任何檔案。</summary>
    /// <param name="package">檢查過的插件檔。</param>
    /// <param name="installed">載入好的插件，<see cref="PluginManager.Plugins"/>。</param>
    /// <param name="broken">
    /// 沒有載入的插件，<see cref="PluginManager.Broken"/>。裡面沒有識別碼可以比對，從插件檔裝、沒有載入的插件改看 <c>plugins.json</c>。
    /// </param>
    /// <returns>
    /// 載入好的、排隊中的，或 <c>plugins.json</c> 裡有識別碼相同的插件的話是換版本，不然是新裝。
    /// 排定移除的插件重新啟動前還是載入著的，不算：排定移除的再裝一次是新裝，排定移除後又排隊的再裝一次是換掉排隊的那一份，沒有現在用的版本。
    /// </returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public InstallCheck Check(PluginPackage package, IReadOnlyList<PluginEntry> installed, IReadOnlyList<BrokenPlugin> broken)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(broken);

        var id = package.Manifest.Id;
        var recorded = Latest().FirstOrDefault(p => p.Id == id);
        if (recorded is { IsRemoving: true }) return new InstallCheck(InstallKind.New, null);
        if (recorded is { Current: null } && Discards(recorded).Any()) return new InstallCheck(InstallKind.Replace, null);
        if (installed.FirstOrDefault(e => e.Info.Id == id) is { } loaded) return new InstallCheck(InstallKind.Replace, loaded.Info.Version);

        return recorded is not null
            ? new InstallCheck(InstallKind.Replace, recorded.Current?.Version)
            : new InstallCheck(InstallKind.New, null);
    }

    /// <summary>
    /// 把插件檔解到放插件的資料夾裡新的 <c>{uuid}</c> 資料夾，記成 <c>plugins.json</c> 裡排隊的新版，下次啟動才載入。
    /// 先解到 <c>.stage-{uuid}</c>，全部寫好才改名。同一個識別碼已經有排隊的新版的話，換成這一份，再刪掉原本排隊的資料夾。
    /// 同一個識別碼已經排定移除的話，當成新裝排進同一筆，被移除的那一份照樣下次啟動刪掉，新版載入失敗時也不會退回那一份。
    /// 失敗的話不留下這次建的資料夾，<c>plugins.json</c> 也不變。
    /// <c>plugins.json</c> 不見或壞掉、還沒重建好時（例如還沒呼叫 <see cref="Prepare"/>），先從插件資料夾裡的說明檔重建，重建不了就不安裝。
    /// </summary>
    /// <param name="package">檢查過的插件檔。</param>
    /// <exception cref="ArgumentNullException"><paramref name="package"/> 是 null。</exception>
    /// <exception cref="PluginInstallException">寫不進硬碟，或 <c>plugins.json</c> 重建不了，原因已經記到 log。</exception>
    /// <exception cref="PluginPackageException">解開的檔案比 zip 目錄寫的大，插件檔被改過。</exception>
    /// <exception cref="InvalidDataException">插件檔的壓縮資料壞掉。</exception>
    public void Stage(PluginPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var manifest = package.Manifest;

        lock (_gate)
        {
            // 存進 plugins.json 的清單一定要記著所有從插件檔裝的資料夾，不然下次啟動 Prepare 會把沒記到的刪掉
            var plugins = Complete() ?? throw Failed(new IOException($"{InstalledFileName} 還沒從插件資料夾重建好，列不出放插件的資料夾，沒有安裝。"));

            var folder = Guid.NewGuid().ToString("N");
            try
            {
                Unpack(package, folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw Failed(ex);
            }

            // 一個識別碼一筆。手動放的資料夾已經記了識別碼的話，新版排進同一筆，手動放的那一份還是現在用的
            var copy = new PluginCopy(folder, manifest.MainName, manifest.Name, manifest.Version);
            var index = plugins.FindIndex(p => p.Id == manifest.Id);
            var replaced = index >= 0 ? plugins[index].Pending?.Folder : null;
            // 排定移除的那一筆 Current 已經是 null，Discard 留著，所以不會退回被移除的那一份
            if (index >= 0) plugins[index] = plugins[index] with { Pending = copy, IsRemoving = false, Name = null };
            else plugins.Add(new InstalledPlugin(manifest.Id) { Pending = copy });

            try
            {
                Write(plugins);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var error = Failed(ex);
                Remove(folder);
                throw error;
            }

            _latest = plugins;
            _rebuild = false;

            // 原本排隊的那一份還沒載入過，刪得掉。刪不掉的話，下次啟動 Prepare 會當成沒記錄的資料夾刪掉
            if (replaced is not null && IsInstalledFolder(replaced)) Remove(replaced);
        }

        RaiseChanged();
    }

    /// <summary>
    /// 把插件記成 <c>plugins.json</c> 裡的排定移除。載入過的 DLL 被這個程式鎖住，現在用的那一份記進 <see cref="InstalledPlugin.Discard"/>，
    /// 下次啟動 <see cref="Prepare"/> 才刪。排隊的新版還沒載入過，存進 <c>plugins.json</c> 之後當場刪掉。
    /// <list type="bullet">
    /// <item>有現在用的那一份：排定移除，回傳 <see cref="RemoveMark.Removed"/>。</item>
    /// <item>只有排隊的新版：拿掉那一筆，回傳 <see cref="RemoveMark.InstallCancelled"/>。那一筆之前排定移除過、被移除的那一份還沒刪的話，改回排定移除。</item>
    /// </list>
    /// 只動這一筆和它的資料夾，不會動到別的插件。
    /// </summary>
    /// <param name="folder">那一筆現在用或排隊那一份的資料夾名稱。</param>
    /// <returns>排定移除還是取消安裝。</returns>
    /// <exception cref="ArgumentException"><paramref name="folder"/> 是 null 或空字串，或 <c>plugins.json</c> 沒有一筆用這個資料夾。</exception>
    /// <exception cref="PluginInstallException">
    /// <c>plugins.json</c> 存不進去，或 <see cref="IsListReady"/> 是 false，原因已經記到 log。檔案和 <c>plugins.json</c> 都沒有變。
    /// </exception>
    public RemoveMark MarkRemoved(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        RemoveMark mark;
        bool changed;
        lock (_gate)
        {
            var (pending, removals) = (Pending, Removals);

            // 存進 plugins.json 的清單一定要記著所有從插件檔裝的資料夾，不然下次啟動 Prepare 會把沒記到的刪掉
            var plugins = Complete() ?? throw CannotRemove(new IOException($"{InstalledFileName} 還沒從插件資料夾重建好，列不出放插件的資料夾，沒有移除。"));
            var index = plugins.FindIndex(p => IsSameFolder(p.Current?.Folder, folder) || IsSameFolder(p.Pending?.Folder, folder));
            if (index < 0) throw new ArgumentException($"{InstalledFileName} 沒有一筆用「{folder}」這個資料夾。", nameof(folder));

            var plugin = plugins[index];
            var queued = plugin.Pending?.Folder;
            if (plugin.Current is { } current)
            {
                plugins[index] = plugin with { Current = null, Pending = null, Name = current.Name, IsRemoving = true, Discard = [.. Discards(plugin), current.Folder] };
                mark = RemoveMark.Removed;
            }
            else if (Discards(plugin).Any())
            {
                // 拿掉這一筆的話，被移除那一份的資料夾變成沒有記錄，手動放的會被 Prepare 當成新的再加回來
                plugins[index] = plugin with { Pending = null, Name = plugin.Pending?.Name, IsRemoving = true };
                mark = RemoveMark.InstallCancelled;
            }
            else
            {
                plugins.RemoveAt(index);
                mark = RemoveMark.InstallCancelled;
            }

            try
            {
                Write(plugins);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw CannotRemove(ex);
            }

            _latest = plugins;
            _rebuild = false;

            // 刪不掉的話，下次啟動 Prepare 會當成沒記錄的資料夾刪掉
            if (queued is not null && IsInstalledFolder(queued)) Remove(queued);
            changed = !pending.SequenceEqual(Pending) || !removals.SequenceEqual(Removals);
        }

        if (changed) RaiseChanged();
        return mark;
    }

    /// <summary>
    /// 整理放插件的資料夾和 <c>plugins.json</c>，回傳要載入的插件。程式啟動時、載入插件之前呼叫。
    /// <list type="bullet">
    /// <item>
    /// 先刪 <see cref="InstalledPlugin.Discard"/> 裡的資料夾，刪掉的從清單拿掉，刪不掉的記 log 後留到下次啟動。資料夾是連結的話只刪連結本身。
    /// 排定移除的那一筆刪完就拿掉。還沒刪完的不載入，留在 <see cref="Removals"/>。
    /// </item>
    /// <item>刪掉安裝流程自己建、沒有用到的資料夾：<c>.stage-</c> 開頭的，和名稱是 32 個十六進位字、<c>plugins.json</c> 卻沒有記錄的。</item>
    /// <item>其他開頭是 <c>.</c> 的資料夾不是安裝流程建的，不載入也不刪。</item>
    /// <item><c>plugins.json</c> 指到不存在的資料夾時，拿掉那一份。</item>
    /// <item>
    /// <c>plugins.json</c> 不見或壞掉時，從 32 個十六進位字的資料夾裡的說明檔重建紀錄。同一個識別碼版本最新的是排隊的新版，第二新的是現在用的，
    /// 只有一份的話是現在用的。版本一樣的只留資料夾名稱排前面的。其他的和說明檔讀不了的資料夾當成沒有記錄，刪掉。
    /// </item>
    /// <item>
    /// 其他名稱的資料夾是手動放的，主檔是「資料夾名稱.dll」。<c>plugins.json</c> 沒有指到它的話記成 <see cref="InstalledPlugin.Current"/>，
    /// 識別碼和版本要載入後才知道，先記 null。記在 <see cref="InstalledPlugin.Discard"/> 裡的也算有指到，不會再加回來。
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
                plugins = Discarded(plugins, folders);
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
            _latest = plugins;

            // 重建的紀錄存進去之後，plugins.json 才算有記錄這些資料夾
            if (Save(plugins) && folders is not null) _rebuild = false;
            return [.. plugins.Where(p => !p.IsRemoving && (p.Current is not null || p.Pending is not null)).Select(Candidate)];
        }
    }

    /// <summary>
    /// 照載入的結果更新 <c>plugins.json</c>，再刪掉不用的資料夾。<see cref="PluginManager.LoadAll"/> 之後呼叫。
    /// <list type="bullet">
    /// <item>排隊的新版載入了：新版變成現在用的，刪掉舊的那一份。</item>
    /// <item>排隊的新版沒有載入：拿掉排隊，刪掉新版，下次啟動不再試。</item>
    /// <item>手動放的資料夾載入了：記下識別碼、名稱和版本。開發時會直接換掉資料夾裡的檔案，所以每次都要記。</item>
    /// <item>排定移除的，和還有資料夾要在下次啟動刪的那幾筆留著，其他沒有現在用也沒有排隊的拿掉。</item>
    /// </list>
    /// <c>plugins.json</c> 有變才存。存不進去的話什麼都不刪，下次啟動照舊再來一次。刪不掉的資料夾只記 log，不重試。
    /// </summary>
    /// <param name="results"><see cref="PluginManager.LoadAll"/> 的結果。</param>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> 是 null。</exception>
    public void Commit(IReadOnlyList<CandidateResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        bool changed;
        lock (_gate)
        {
            var (pending, removals) = (Pending, Removals);
            var plugins = Latest().ToList();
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

            plugins.RemoveAll(p => p.Current is null && p.Pending is null && !p.IsRemoving && !Discards(p).Any());

            // 存不進去的話，之後 Stage 從這一份接著改，存進去時一起記下這次的結果
            _latest = plugins;
            if (Save(plugins))
            {
                foreach (var folder in unused) Remove(folder);
            }

            changed = !pending.SequenceEqual(Pending) || !removals.SequenceEqual(Removals);
        }

        if (changed) RaiseChanged();
    }

    // Windows 的資料夾名稱不分大小寫
    private static bool IsSameFolder(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    /// <summary>是不是從插件檔裝的插件的資料夾名稱：Guid 的 N 格式，32 個小寫十六進位字。</summary>
    internal static bool IsInstalledFolder(string name) => name.Length == 32 && name.All(char.IsAsciiHexDigitLower);

    private static HashSet<string> Recorded(IEnumerable<InstalledPlugin> plugins) =>
        plugins.SelectMany(p => Discards(p).Append(p.Current?.Folder).Append(p.Pending?.Folder)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    // JsonStore 不替清單裡的項目檢查 null
    private IEnumerable<InstalledPlugin> Latest() => (_latest ?? _installed.Current.Plugins).OfType<InstalledPlugin>();

    // JsonStore 不替清單裡的項目補預設值，也不檢查清單裡的 null
    private static IEnumerable<string> Discards(InstalledPlugin plugin) => (plugin.Discard ?? []).OfType<string>();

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
        var copies = plugins.OfType<InstalledPlugin>().Select(p => p with { Current = Kept(p.Current), Pending = Kept(p.Pending) }).ToList();

        // 要刪的資料夾最後才看。和別的插件現在用或排隊的那一份是同一個資料夾的話，不能刪
        var usable = new List<InstalledPlugin>();
        foreach (var plugin in copies)
        {
            var kept = plugin with { Discard = [.. Discards(plugin).Where(KeptDiscard)] };
            if (kept.Discard.Count > 0 || (!kept.IsRemoving && (kept.Current is not null || kept.Pending is not null))) usable.Add(kept);
        }

        return usable;

        PluginCopy? Kept(PluginCopy? copy)
        {
            if (copy is null) return null;

            // JsonStore 不替清單裡的項目檢查 null，少了欄位的會讀成 null
            var isValid = copy is { Folder.Length: > 0, MainName: not null, Name: not null } && IsChildName(copy.Folder)
                && (IsInstalledFolder(copy.Folder) ? copy.Version is not null && PluginManifest.IsMainName(copy.MainName) : copy.MainName == copy.Folder);
            if (isValid && (folders?.Contains(copy.Folder) ?? true) && seen.Add(copy.Folder)) return copy;

            _log.Write(LogSource, $"{InstalledFileName} 記的「{Shown(copy.Folder ?? "")}」資料夾不見了或不能用，拿掉這一份。");
            return null;
        }

        // 已經不見的資料夾不用再刪，不記 log
        bool KeptDiscard(string name)
        {
            if (!IsChildName(name) || !seen.Add(name))
            {
                _log.Write(LogSource, $"{InstalledFileName} 記的要刪的「{Shown(name)}」不能用，不刪，拿掉這一份。");
                return false;
            }

            return folders?.Contains(name) ?? true;
        }
    }

    // 是 plugins 裡的資料夾的名稱。不能有路徑，也不能是 . 開頭：「..」會指到 plugins 外面，其他 . 開頭的不是插件
    private static bool IsChildName(string name) =>
        name.Length > 0 && name == Path.GetFileName(name) && !name.StartsWith('.') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    // 刪 Usable 整理過的 Discard。刪掉的名稱也從 folders 拿掉，後面才不會當成沒記錄的資料夾再刪一次或再加回來
    private List<InstalledPlugin> Discarded(List<InstalledPlugin> plugins, HashSet<string> folders)
    {
        var kept = new List<InstalledPlugin>();
        foreach (var plugin in plugins)
        {
            if (plugin.Discard.Count == 0)
            {
                kept.Add(plugin);
                continue;
            }

            var left = new List<string>();
            foreach (var name in plugin.Discard)
            {
                if (Remove(name)) folders.Remove(name);
                else
                {
                    left.Add(name);
                    _log.Write(LogSource, $"要刪的「{Shown(name)}」刪不掉，下次啟動再刪。");
                }
            }

            var next = plugin with { Discard = left };
            if (left.Count > 0 || (!next.IsRemoving && (next.Current is not null || next.Pending is not null))) kept.Add(next);
        }

        return kept;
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

    // 回傳 null 代表列不出來。IsListReady 不記 log，畫面每次更新選單都會讀
    private HashSet<string>? ListPlugins(bool writeLog = true)
    {
        try
        {
            return Directory.GetDirectories(_plugins).Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (DirectoryNotFoundException ex) when (File.Exists(_plugins))
        {
            // macOS 上 plugins 是檔案時也是這個錯誤，那是列不出來，不是還沒有資料夾
            if (writeLog) _log.Write(LogSource, ex);
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (writeLog) _log.Write(LogSource, ex);
            return null;
        }
    }

    // 沒有變就不寫，每次啟動都寫的話，防毒軟體鎖住檔案時每次都會記一筆 log
    private bool Save(List<InstalledPlugin> plugins)
    {
        if (plugins.SequenceEqual(_installed.Current.Plugins)) return true;

        try
        {
            Write(plugins);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return false;
        }
    }

    // plugins.json 不見或壞掉、還沒重建好的話，先從說明檔補上清單還沒記到的資料夾。列不出放插件的資料夾時是 null。
    // 識別碼已經在清單裡的不補，plugins.json 一個識別碼只能有一筆，沒補的資料夾下次啟動 Prepare 會刪掉
    private List<InstalledPlugin>? Complete()
    {
        var plugins = Latest().ToList();
        if (!_rebuild) return plugins;

        var folders = ListPlugins();
        if (folders is null) return null;

        var recorded = Recorded(plugins);
        var ids = plugins.Select(p => p.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        plugins.AddRange(Rebuilt(folders.Where(n => IsInstalledFolder(n) && !recorded.Contains(n))).Where(p => !ids.Contains(p.Id!)));
        return plugins;
    }

    private void Write(List<InstalledPlugin> plugins)
    {
        Directory.CreateDirectory(_data);
        _installed.Update(_ => new InstalledPlugins(plugins));
    }

    // 解到一半當掉的話，留下的是 .stage- 開頭的資料夾，下次啟動 Prepare 會刪掉，不會被當成插件
    private void Unpack(PluginPackage package, string folder)
    {
        try
        {
            package.ExtractTo(Path.Combine(_plugins, folder), Path.Combine(_plugins, StagePrefix + folder), _move);
        }
        catch (AggregateException ex)
        {
            // ExtractTo 解壓失敗，暫時資料夾也刪不掉。對呼叫的人來說一樣是寫不進硬碟，暫時資料夾下次啟動再刪
            throw new IOException("插件檔解壓失敗，暫時資料夾也刪不掉。", ex);
        }
    }

    private PluginInstallException Failed(Exception error)
    {
        _log.Write(LogSource, error);
        return new PluginInstallException(
            InstallErrors.Reason(error) is { } reason ? $"插件存不進去：{reason}" : "插件存不進去，詳細內容在 log", error);
    }

    // 先改成 .stage- 開頭再刪。載入過的 DLL 被這個程式鎖到結束，刪不完的留著，下次 Prepare 刪掉，不會被當成插件。
    // 回傳原本名稱的資料夾是不是已經不在了。改名之後就算刪不完，也不會再被當成插件
    private bool Remove(string folderName)
    {
        var trash = Path.Combine(_plugins, $"{StagePrefix}{folderName}-{Guid.NewGuid():N}");
        try
        {
            _move(Path.Combine(_plugins, folderName), trash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return false;
        }

        TryDelete(trash);
        return true;
    }

    private PluginInstallException CannotRemove(Exception error)
    {
        _log.Write(LogSource, error);
        return new PluginInstallException("沒辦法移除，已安裝的插件紀錄存不進去。可能有別的程式正開著這個檔案，關掉之後再試一次", error);
    }

    private static string Shown(string folderName) =>
        DisplayText.Clean(folderName, MaxFolderNameLength) is { Length: > 0 } cleaned ? cleaned : NoName;

    // plugins.json 可能被改過，名稱顯示前要整理
    private static string ShownName(string name, string id) =>
        DisplayText.Clean(name, PluginInspection.MaxPluginNameLength) is { Length: > 0 } cleaned ? cleaned : id;

    // 刪不掉的話記到 log，下次啟動時 Prepare 再刪
    private void TryDelete(string folder)
    {
        try
        {
            // 開發時會用 junction 或 symbolic link 把建置輸出接進 plugins。連結只刪連結本身，不能跟進去刪到連結指到的檔案
            var isLink = File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint);
            Directory.Delete(folder, recursive: !isLink);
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
