namespace DeskNotifier.App;

/// <summary>macOS 上在背景啟動時，把最前面還給使用者原本在用的程式。</summary>
/// <remarks>
/// Avalonia 啟動完一定會把程式切到最前面，沒有打開視窗也一樣，使用者正在打的字就打不進去了。
/// 而且 macOS 對最前面的程式會先問過才跳通知，同時收進通知中心。收得比較快的話，就不會跳出橫幅。
/// </remarks>
/// <param name="hasWindow">有沒有打開的視窗。</param>
/// <param name="giveBack">隱藏程式，換原本在用的程式到最前面。</param>
/// <param name="time">看啟動多久了用這個時間。</param>
internal sealed class MacFocus(Func<bool> hasWindow, Action giveBack, TimeProvider time)
{
    // 啟動之後一秒內就會切到最前面。再晚的是使用者自己按的，例如點了通知，視窗接著就會打開
    private static readonly TimeSpan StartingUp = TimeSpan.FromSeconds(5);

    private readonly long _started = time.GetTimestamp();
    private bool _isStarted;

    /// <summary>程式切到最前面了。在畫面執行緒上呼叫。</summary>
    public void OnActivated()
    {
        if (_isStarted) return;
        _isStarted = true;
        if (time.GetElapsedTime(_started) < StartingUp && !hasWindow()) giveBack();
    }
}
