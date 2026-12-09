namespace DeskNotifier.Core.Plugins.Remote;

/// <summary>沙箱開不起來的原因。</summary>
public enum SandboxProblem
{
    /// <summary>電腦的設定不允許建立 AppContainer。</summary>
    NotAllowed,

    /// <summary>沒辦法讓沙箱讀取主程式或插件的資料夾。</summary>
    FolderAccess,

    /// <summary>插件執行程式開不起來、沒有連上，或沒有送出介紹。</summary>
    HostFailed,
}

/// <summary>沙箱開不起來，插件沒有啟動。<see cref="Exception.Message"/> 是給使用者看的狀態文字。</summary>
public sealed class PluginSandboxException(SandboxProblem problem, Exception? inner = null) : Exception(TextOf(problem), inner)
{
    /// <summary>開不起來的原因。</summary>
    public SandboxProblem Problem { get; } = problem;

    private static string TextOf(SandboxProblem problem) => problem switch
    {
        SandboxProblem.NotAllowed => "這台電腦不允許建立沙箱，插件沒有啟動。",
        SandboxProblem.FolderAccess => "沒辦法讓沙箱讀取插件資料夾，插件沒有啟動。",
        SandboxProblem.HostFailed => "插件沒辦法在沙箱裡啟動。",
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
    };
}
