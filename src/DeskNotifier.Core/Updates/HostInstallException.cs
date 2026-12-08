namespace DeskNotifier.Core.Updates;

/// <summary>新版準備不起來的原因。</summary>
public enum HostInstallFailure
{
    /// <summary>更新套件的大小或雜湊不對。</summary>
    Tampered,

    /// <summary>組回完整版或其他準備的步驟失敗。</summary>
    Prepare,
}

/// <summary>新版準備不起來。App 把 Velopack 自己的例外換成這個，<c>DeskNotifier.Core</c> 才不用認識 Velopack。</summary>
/// <param name="failure">準備不起來的原因。</param>
/// <param name="detail">寫進 log 的說明。</param>
/// <param name="inner">原本的例外。</param>
public sealed class HostInstallException(HostInstallFailure failure, string detail, Exception? inner = null) : Exception(detail, inner)
{
    /// <summary>準備不起來的原因。</summary>
    public HostInstallFailure Failure { get; } = failure;
}
