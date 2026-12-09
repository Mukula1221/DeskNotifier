using DeskKit.Core.Toasts;

namespace DeskNotifier.App;

/// <summary>系統通知的哪一種呼叫。</summary>
public enum ToastCall
{
    /// <summary>跳出或換掉一則通知。</summary>
    Show,

    /// <summary>收回一則通知。</summary>
    Withdraw,
}

/// <summary>
/// 包住 <c>ToastService</c>，回報每一次呼叫成功還是失敗，常駐圖示才能在通知恢復正常時拿掉異常。
/// </summary>
/// <remarks>
/// <c>ToastService</c> 把每一次呼叫排到畫面執行緒照順序執行，失敗時在那一次裡面觸發 <c>Failed</c>，成功時沒有任何通知。
/// 所以每一次呼叫後面都再排一個檢查，輪到檢查時，前面那一次已經做完了。可以從多個執行緒呼叫。
/// </remarks>
/// <param name="inner">真的系統通知。</param>
/// <param name="isAvailable">系統通知能不能用。不能用的時候呼叫都不會執行，所以不回報。</param>
/// <param name="afterQueued">把檢查排在剛才的呼叫後面，正式執行時是 <c>Dispatcher.UIThread.Post</c>。</param>
/// <param name="report">回報結果，成功的話例外是 null。</param>
internal sealed class ToastWatch(IToastService inner, bool isAvailable, Action<Action> afterQueued, Action<ToastCall, Exception?> report)
    : IToastService
{
    // 呼叫和檢查要一起排進去，別的執行緒的呼叫才不會插在中間，失敗算到別人頭上
    private readonly object _gate = new();
    private Exception? _failure;

    public event Action<string>? Clicked
    {
        add => inner.Clicked += value;
        remove => inner.Clicked -= value;
    }

    public event Action<string, string>? ButtonClicked
    {
        add => inner.ButtonClicked += value;
        remove => inner.ButtonClicked -= value;
    }

    public void Show(Toast toast) => Run(ToastCall.Show, () => inner.Show(toast));

    public void Withdraw(string id) => Run(ToastCall.Withdraw, () => inner.Withdraw(id));

    /// <summary>接 <c>ToastService.Failed</c>。在失敗的那一次呼叫裡觸發，所以記下來，交給排在後面的檢查。</summary>
    public void OnFailed(Exception error) => Interlocked.Exchange(ref _failure, error);

    private void Run(ToastCall call, Action action)
    {
        lock (_gate)
        {
            action();
            if (isAvailable) afterQueued(() => report(call, Interlocked.Exchange(ref _failure, null)));
        }
    }
}
