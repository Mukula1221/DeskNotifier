using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>把檢查插件更新、下載和安裝時的錯誤換成給使用者看的原因，接在「檢查更新失敗：」「更新沒有完成：」這些字後面。主程式的在 DeskKit.Updates 的 <c>HostUpdateErrors</c>。</summary>
public static class UpdateErrors
{
    /// <summary>連不上、太久沒有進度、整次逾時都用這一句。</summary>
    public const string Unreachable = DownloadErrors.Unreachable;

    /// <summary>插件檔大小或 SHA-256 不對，或說明檔和插件索引寫的不一樣。</summary>
    public const string Tampered = "下載的插件檔不完整或被改過，沒有使用";

    /// <summary>給使用者看的原因。</summary>
    /// <param name="error">檢查、下載或安裝時丟的例外。</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static string Reason(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error switch
        {
            DownloadException download => DownloadErrors.Reason(download, "GitHub 上找不到插件的資料", Tampered),
            PluginIndexException { Problem: IndexProblem.NewerFormat } => "需要更新主程式才能檢查插件更新",
            PluginIndexException => "下載的資料沒有正確的簽章，沒有使用",
            PluginPackageException or PluginInstallException => error.Message,
            // 壓縮的資料壞了，檢查時只讀目錄看不出來
            InvalidDataException => PluginPackage.NotAPlugin,
            IOException or UnauthorizedAccessException =>
                InstallErrors.Reason(error) is { } reason ? $"插件存不進去：{reason}" : "插件存不進去，詳細內容在 log",
            _ => "發生沒有預期的錯誤，詳細內容在 log",
        };
    }

    /// <summary>是不是網路失敗：連不上、太久沒有進度、整次逾時。網路失敗不算進連續失敗的次數。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static bool IsNetwork(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return DownloadErrors.IsNetwork(error);
    }
}
