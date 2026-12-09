namespace DeskNotifier.Core.Plugins.Remote;

/// <summary>開一支插件執行程式要的資料。</summary>
/// <param name="PluginKey">插件鍵：插件的識別碼，手動放的資料夾還沒有識別碼時用資料夾名稱。每個插件鍵有自己的沙箱。</param>
/// <param name="Folder">插件資料夾的完整路徑。</param>
/// <param name="MainName">主檔名稱，不含 <c>.dll</c>。</param>
public sealed record PluginHostRequest(string PluginKey, string Folder, string MainName);

/// <summary>一支開著的插件執行程式。</summary>
public interface IPluginProcess : IAsyncDisposable
{
    /// <summary>連到插件執行程式的資料流。</summary>
    Stream Stream { get; }

    /// <summary>程式結束時完成，值是結束代碼。</summary>
    Task<int> Exited { get; }

    /// <summary>馬上結束程式，不等插件。</summary>
    void Kill();
}

/// <summary>開插件執行程式。Windows 上會關進沙箱。</summary>
public interface IPluginProcessLauncher
{
    /// <summary>開一支插件執行程式，連上之後回傳。</summary>
    /// <exception cref="PluginSandboxException">沙箱開不起來，或程式在沙箱裡開不起來。</exception>
    Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct);

    /// <summary>刪掉不在清單裡的插件的沙箱。</summary>
    /// <param name="keepKeys">還在的插件的插件鍵。</param>
    void ForgetExcept(IReadOnlyCollection<string> keepKeys);
}
