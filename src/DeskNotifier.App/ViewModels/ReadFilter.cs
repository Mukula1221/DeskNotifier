namespace DeskNotifier.App.ViewModels;

/// <summary>「通知」畫面清單上方的「全部／未讀／已讀」。</summary>
public enum ReadFilter
{
    /// <summary>全部列出來。</summary>
    All,

    /// <summary>只列未讀的。</summary>
    Unread,

    /// <summary>只列已讀的。</summary>
    Read,
}
