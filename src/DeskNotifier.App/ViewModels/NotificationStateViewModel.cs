using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>一則通知的狀態，和已讀未讀、星號、刪除、移回收件夾按鈕要用的東西。清單的一列和閱讀畫面共用。</summary>
public abstract class NotificationStateViewModel : ObservableObject
{
    private bool _isRead;
    private bool _isInTrash;
    private bool _isSnoozed;
    private bool _isStarred;

    /// <summary>讀過了。通知中心變了才會跟著變，按下按鈕的當下還不會變。</summary>
    public bool IsRead
    {
        get => _isRead;
        private set
        {
            if (SetProperty(ref _isRead, value)) OnPropertyChanged(nameof(ReadToggleText));
        }
    }

    /// <summary>在回收桶裡。</summary>
    public bool IsInTrash
    {
        get => _isInTrash;
        private set
        {
            if (!SetProperty(ref _isInTrash, value)) return;
            OnPropertyChanged(nameof(ShowsReadToggle));
            OnPropertyChanged(nameof(ShowsStar));
            OnPropertyChanged(nameof(ShowsStarMark));
        }
    }

    /// <summary>在等稍後提醒。</summary>
    public bool IsSnoozed
    {
        get => _isSnoozed;
        private set
        {
            if (SetProperty(ref _isSnoozed, value)) OnPropertyChanged(nameof(ShowsReadToggle));
        }
    }

    /// <summary>有星號。</summary>
    public bool IsStarred
    {
        get => _isStarred;
        private set
        {
            if (!SetProperty(ref _isStarred, value)) return;
            OnPropertyChanged(nameof(StarText));
            OnPropertyChanged(nameof(ShowsStarMark));
        }
    }

    /// <summary>有已讀未讀按鈕。回收桶和稍後提醒的沒有。</summary>
    public bool ShowsReadToggle => !IsInTrash && !IsSnoozed;

    /// <summary>已讀未讀按鈕的名稱，滑鼠移上去和螢幕報讀程式都用這個。</summary>
    public string ReadToggleText => IsRead ? "標成未讀" : "標成已讀";

    /// <summary>有星號按鈕。回收桶的沒有。</summary>
    public bool ShowsStar => !IsInTrash;

    /// <summary>清單上時間左邊的星號：有星號，而且不在回收桶。</summary>
    public bool ShowsStarMark => IsStarred && !IsInTrash;

    /// <summary>星號按鈕的提示和螢幕報讀：「加星號」或「移除星號」。</summary>
    public string StarText => IsStarred ? "移除星號" : "加星號";

    /// <summary>標成已讀或標成未讀。</summary>
    public abstract IRelayCommand ToggleReadCommand { get; }

    /// <summary>加星號或移除星號。</summary>
    public abstract IRelayCommand ToggleStarCommand { get; }

    /// <summary>移到回收桶。</summary>
    public abstract IRelayCommand DeleteCommand { get; }

    /// <summary>從回收桶移回收件夾。</summary>
    public abstract IRelayCommand RestoreCommand { get; }

    /// <summary>換成通知中心現在的狀態。</summary>
    /// <param name="stored">通知中心的那一則。</param>
    /// <param name="isRead">要顯示成已讀還是未讀。等稍後提醒的一律存成未讀，清單和閱讀畫面顯示的不一樣。</param>
    private protected void ShowState(StoredItem stored, bool isRead)
    {
        IsRead = isRead;
        IsInTrash = stored.IsInTrash;
        IsSnoozed = stored.IsSnoozed;
        IsStarred = stored.IsStarred;
    }
}
