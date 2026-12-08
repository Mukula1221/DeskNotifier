using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

public sealed class UpdateErrorsTests
{
    public static TheoryData<string, string> HostErrors => new()
    {
        { "連不上", "連不到 GitHub，請確認網路" },
        { "憑證", "GitHub 的憑證有問題，沒有連線" },
        { "407", "公司的 proxy 擋住了連線" },
        { "404", "GitHub 上找不到主程式的更新資料" },
        { "503", "GitHub 回應錯誤（503）" },
        { "不是 https", "下載的網址不安全，沒有下載" },
        { "簽章", "下載的資料沒有正確的簽章，沒有使用" },
        { "新格式", "這一版沒辦法自動更新，請到 GitHub 下載新版" },
        { "太大", "下載的更新檔不完整或被改過，沒有使用" },
        { "雜湊", "下載的更新檔不完整或被改過，沒有使用" },
        { "Velopack 雜湊", "下載的更新檔不完整或被改過，沒有使用" },
        { "Velopack 其他", "更新檔準備不起來，詳細內容在 log" },
        { "磁碟滿了", "磁碟空間不夠" },
        { "認不得的硬碟錯誤", "更新檔存不進去，詳細內容在 log" },
        { "其他", "發生沒有預期的錯誤，詳細內容在 log" },
    };

    [Theory]
    [MemberData(nameof(HostErrors))]
    public void HostReason_ExplainsEachProblem(string what, string reason)
    {
        Exception error = what switch
        {
            "連不上" => new DownloadException(DownloadFailure.Network, "x", network: NetworkProblem.Unreachable),
            "憑證" => new DownloadException(DownloadFailure.Certificate, "x"),
            "407" => new DownloadException(DownloadFailure.Http, "x", 407),
            "404" => new DownloadException(DownloadFailure.Http, "x", 404),
            "503" => new DownloadException(DownloadFailure.Http, "x", 503),
            "不是 https" => new DownloadException(DownloadFailure.UnsafeAddress, "x"),
            "簽章" => new HostIndexException(IndexProblem.BadSignature, "x"),
            "新格式" => new HostIndexException(IndexProblem.NewerFormat, "x"),
            "太大" => new DownloadException(DownloadFailure.TooLarge, "x"),
            "雜湊" => new DownloadException(DownloadFailure.HashMismatch, "x"),
            "Velopack 雜湊" => new HostInstallException(HostInstallFailure.Tampered, "x"),
            "Velopack 其他" => new HostInstallException(HostInstallFailure.Prepare, "x", new InvalidOperationException("y")),
            "磁碟滿了" => new IOException("磁碟滿了", unchecked((int)0x80070070)),
            "認不得的硬碟錯誤" => new IOException("x"),
            "其他" => new InvalidOperationException("x"),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, null),
        };

        Assert.Equal(reason, UpdateErrors.HostReason(error));
    }

    [Fact]
    public void HostReason_DoesNotChangeThePluginReasons()
    {
        var error = new DownloadException(DownloadFailure.Http, "x", 404);

        Assert.Equal("GitHub 上找不到插件的資料", UpdateErrors.Reason(error));
    }

    [Fact]
    public void HostInstallException_KeepsWhatWentWrong()
    {
        var inner = new InvalidOperationException("y");
        var error = new HostInstallException(HostInstallFailure.Prepare, "x", inner);

        Assert.Equal(HostInstallFailure.Prepare, error.Failure);
        Assert.Same(inner, error.InnerException);
    }
}
