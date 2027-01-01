namespace DeskNotifier.Release;

/// <summary>發布做不下去的原因，分成畫面上要寫的幾個部分。</summary>
/// <param name="reason">一行，寫哪裡不對。</param>
/// <param name="help">怎麼處理。沒有的話用那一步平常的說法。</param>
/// <param name="details">只寫進紀錄檔，例如編譯的全部輸出。</param>
/// <param name="isTemporary">馬上再試一次可能就好，例如網路斷了一下。</param>
/// <param name="failedTests">沒過的測試。</param>
/// <param name="inner">原本的錯誤。</param>
internal sealed class ReleaseProblem(
    string reason, string? help = null, string? details = null, bool isTemporary = false, IReadOnlyList<string>? failedTests = null, Exception? inner = null)
    : InvalidOperationException(help is null ? reason : $"{reason}{Environment.NewLine}{help}", inner)
{
    public string Reason => reason;

    public string? Help => help;

    public string? Details => details;

    public bool IsTemporary => isTemporary;

    public IReadOnlyList<string> FailedTests => failedTests ?? [];
}
