using System.Net;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>把檢查更新、下載和安裝時的錯誤換成給使用者看的原因，接在「檢查更新失敗：」「更新沒有完成：」這些字後面。</summary>
public static class UpdateErrors
{
    /// <summary>連不上、太久沒有進度、整次逾時都用這一句。</summary>
    public const string Unreachable = "連不到 GitHub，請確認網路";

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
            DownloadException { Failure: DownloadFailure.Network } => Unreachable,
            DownloadException { Failure: DownloadFailure.Certificate } => "GitHub 的憑證有問題，沒有連線",
            DownloadException { Failure: DownloadFailure.Http, StatusCode: (int)HttpStatusCode.ProxyAuthenticationRequired } => "公司的 proxy 擋住了連線",
            DownloadException { Failure: DownloadFailure.Http, StatusCode: (int)HttpStatusCode.NotFound } => "GitHub 上找不到插件的資料",
            DownloadException { Failure: DownloadFailure.Http, StatusCode: { } status } => $"GitHub 回應錯誤（{status}）",
            DownloadException { Failure: DownloadFailure.Http } => "GitHub 回應錯誤",
            DownloadException { Failure: DownloadFailure.UnsafeAddress } => "下載的網址不安全，沒有下載",
            DownloadException => Tampered,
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

    /// <summary>主程式的更新套件大小或 SHA-256 不對，或 Velopack 說雜湊不對。</summary>
    public const string HostTampered = "下載的更新檔不完整或被改過，沒有使用";

    /// <summary>主程式索引的格式比較新。整句單獨顯示，不接在「檢查更新失敗：」後面。</summary>
    public const string HostNewerFormat = "這一版沒辦法自動更新，請到 GitHub 下載新版";

    /// <summary>檢查、下載或準備主程式新版時，給使用者看的原因。網路、憑證、proxy、HTTP 和 <see cref="Reason"/> 一樣。</summary>
    /// <param name="error">檢查、下載或準備時丟的例外。</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static string HostReason(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error switch
        {
            DownloadException { Failure: DownloadFailure.Http, StatusCode: (int)HttpStatusCode.NotFound } => "GitHub 上找不到主程式的更新資料",
            DownloadException { Failure: DownloadFailure.HashMismatch or DownloadFailure.TooLarge } => HostTampered,
            HostInstallException { Failure: HostInstallFailure.Tampered } => HostTampered,
            HostInstallException => "更新檔準備不起來，詳細內容在 log",
            HostIndexException { Problem: IndexProblem.NewerFormat } => HostNewerFormat,
            HostIndexException => "下載的資料沒有正確的簽章，沒有使用",
            IOException or UnauthorizedAccessException => InstallErrors.Reason(error) ?? "更新檔存不進去，詳細內容在 log",
            _ => Reason(error),
        };
    }

    /// <summary>是不是網路失敗：連不上、太久沒有進度、整次逾時。網路失敗不算進連續失敗的次數。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static bool IsNetwork(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error is DownloadException { Failure: DownloadFailure.Network };
    }
}
