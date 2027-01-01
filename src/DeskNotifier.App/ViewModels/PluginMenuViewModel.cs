using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄「…」選單綁定的內容。載入好的插件（<see cref="PluginDetailViewModel"/>）和左欄其他的項目（<see cref="PluginItemViewModel"/>）共用同一份選單。
/// </summary>
public abstract class PluginMenuViewModel : ObservableObject
{
    private ActionState _toggleState = PluginActions.Usable;
    private ActionState _restartState = PluginActions.Usable;
    private ActionState _addConnectionState = PluginActions.Usable;
    private ActionState _muteState = PluginActions.Usable;
    private ActionState _removeConnectionState = PluginActions.Usable;
    private ActionState _removeState = PluginActions.Usable;
    private bool _showsRemoveConnection;

    /// <summary>第一個項目的文字，顯示按下去會做的事：「啟用」或「停用」。</summary>
    public virtual string EnableText => "啟用";

    /// <summary>「啟用」或「停用」能不能用。</summary>
    public ActionState ToggleState
    {
        get => _toggleState;
        private set => SetProperty(ref _toggleState, value);
    }

    /// <summary>「重新啟動」能不能用。</summary>
    public ActionState RestartState
    {
        get => _restartState;
        private set => SetProperty(ref _restartState, value);
    }

    /// <summary>「新增一組連線」能不能用。</summary>
    public ActionState AddConnectionState
    {
        get => _addConnectionState;
        private set => SetProperty(ref _addConnectionState, value);
    }

    /// <summary>選單有跳不跳通知的項目：載入好的插件才有。</summary>
    public virtual bool ShowsMute => false;

    /// <summary>跳不跳通知的項目，顯示按下去會做的事：「不跳通知」或「恢復跳通知」。</summary>
    public virtual string MuteText => "不跳通知";

    /// <summary>跳不跳通知的項目前面的鈴鐺，和常駐圖示同一個。</summary>
    public Geometry MuteIcon => PluginLook.Of(null, null).Icon;

    /// <summary>跳不跳通知的項目能不能用。</summary>
    public ActionState MuteState
    {
        get => _muteState;
        private set => SetProperty(ref _muteState, value);
    }

    /// <summary>選單有「移除這組連線…」：同一個插件有兩組以上的連線才有。</summary>
    public bool ShowsRemoveConnection
    {
        get => _showsRemoveConnection;
        private protected set => SetProperty(ref _showsRemoveConnection, value);
    }

    /// <summary>「移除這組連線…」能不能用。</summary>
    public ActionState RemoveConnectionState
    {
        get => _removeConnectionState;
        private set => SetProperty(ref _removeConnectionState, value);
    }

    /// <summary>「移除整個插件…」能不能用。</summary>
    public ActionState RemoveState
    {
        get => _removeState;
        private set => SetProperty(ref _removeState, value);
    }

    /// <summary>重新決定每個項目能不能用。藏起來的項目也照樣算。</summary>
    private protected void ShowActions(PluginActionContext context)
    {
        ToggleState = PluginActions.Toggle(context);
        RestartState = PluginActions.Restart(context);
        AddConnectionState = PluginActions.AddConnection(context);
        MuteState = PluginActions.MuteToasts(context);
        RemoveConnectionState = PluginActions.RemoveConnection(context);
        RemoveState = PluginActions.Remove(context);
    }
}
