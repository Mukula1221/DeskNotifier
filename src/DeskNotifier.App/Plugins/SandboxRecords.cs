using DeskKit.Core.Storage;

namespace DeskNotifier.App.Plugins;

/// <summary>
/// 記住這個資料資料夾建過哪些插件的 AppContainer，存在 <c>plugin-sandboxes.json</c>。
/// 插件移除之後和解除安裝時，靠這份記錄找出要刪的 AppContainer。
/// </summary>
internal sealed class SandboxRecords
{
    internal const string FileName = "plugin-sandboxes.json";

    private readonly JsonStore<Contents> _store;

    /// <exception cref="IOException">讀不到記錄檔。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀取記錄檔。</exception>
    public SandboxRecords(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        _store = new JsonStore<Contents>(Path.Combine(dataFolder, FileName), new Contents(new Dictionary<string, string>()));
    }

    /// <summary>AppContainer 的名稱對到插件鍵。</summary>
    public IReadOnlyDictionary<string, string> Containers => _store.Current.Containers;

    /// <exception cref="IOException">寫不進記錄檔。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫記錄檔。</exception>
    public void Add(string containerName, string pluginKey)
    {
        // 每次開插件執行程式都會記一次，已經記過就不重寫檔案
        if (Containers.TryGetValue(containerName, out var known) && known == pluginKey) return;
        _store.Update(current => new Contents(new Dictionary<string, string>(current.Containers, StringComparer.Ordinal) { [containerName] = pluginKey }));
    }

    /// <exception cref="IOException">寫不進記錄檔。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫記錄檔。</exception>
    public void Remove(string containerName) => _store.Update(current =>
    {
        var left = new Dictionary<string, string>(current.Containers, StringComparer.Ordinal);
        left.Remove(containerName);
        return new Contents(left);
    });

    internal sealed record Contents(IReadOnlyDictionary<string, string> Containers);
}
