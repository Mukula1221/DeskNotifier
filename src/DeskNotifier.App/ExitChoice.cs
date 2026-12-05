namespace DeskNotifier.App;

/// <summary>
/// 程式關掉之後要不要重新啟動。「重新啟動」和常駐圖示的「結束」幾乎同時按的時候，先開始的那一個算數。
/// 所有成員都可以從多個執行緒呼叫。
/// </summary>
internal sealed class ExitChoice
{
    private const int Running = 0;
    private const int Exiting = 1;
    private const int Restarting = 2;

    private int _state;

    /// <summary>使用者選了重新啟動，而且在那之前程式還沒開始結束。</summary>
    public bool Restarts => Volatile.Read(ref _state) == Restarting;

    /// <summary>記下要重新啟動。</summary>
    /// <returns>記下了，接著要關掉程式。已經在重新啟動或結束的話是 false，不用再關一次。</returns>
    public bool TryRestart() => Interlocked.CompareExchange(ref _state, Restarting, Running) == Running;

    /// <summary>程式開始結束。之後的 <see cref="TryRestart"/> 都不算數，已經記下的重新啟動不變。</summary>
    public void MarkExiting() => Interlocked.CompareExchange(ref _state, Exiting, Running);
}
