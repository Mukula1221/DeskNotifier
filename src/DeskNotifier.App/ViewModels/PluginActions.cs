using System.ComponentModel;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>一個操作現在能不能用。不能用時 <see cref="Reason"/> 是滑鼠移上去看到的原因，能用時是 null。</summary>
/// <param name="IsEnabled">能用。</param>
/// <param name="Reason">不能用的原因，例如「插件出錯停止時才能重新啟動」。</param>
public sealed record ActionState(bool IsEnabled, string? Reason);

/// <summary>決定「…」選單哪些項目能用時要看的事。</summary>
/// <param name="IsLoaded">插件有載入。</param>
/// <param name="IsRemoving">已經排定移除，重新啟動後才會真的刪掉。</param>
/// <param name="IsPendingInstall">剛從檔案安裝，還沒重新啟動。</param>
/// <param name="IsPlugin">false 代表「讀不了放插件的資料夾」那一列，不是插件。</param>
/// <param name="IsListReady"><c>plugins.json</c> 讀得到，移除時才知道要刪哪個資料夾。</param>
/// <param name="IsBusy">正在儲存或測試連線。</param>
/// <param name="Condition">插件的狀態，沒有載入的是 null。</param>
public sealed record PluginActionContext(bool IsLoaded, bool IsRemoving, bool IsPendingInstall, bool IsPlugin, bool IsListReady, bool IsBusy, PluginCondition? Condition)
{
    /// <summary>正在忙的時候顯示的原因。null 是「正在儲存，完成後才能操作」。</summary>
    public string? BusyReason { get; init; }
}

/// <summary>
/// 「插件」畫面右欄「…」選單的項目什麼時候能用。不能用的原因有好幾個時，照設計文件的順序取第一個：
/// 排定移除、還沒裝好、讀不到已安裝的插件紀錄、正在儲存、沒有載入、沒有出錯停止。
/// </summary>
public static class PluginActions
{
    internal const string Removing = "重新啟動後就會移除";
    private const string PendingInstall = "重新啟動後才能使用";
    private const string NoList = "讀不到已安裝的插件紀錄，重新啟動後再試";
    internal const string Busy = "正在儲存，完成後才能操作";
    internal const string SavingAndEnabling = "正在儲存並啟用，完成後才能操作";
    internal const string Enabling = "正在啟用，完成後才能操作";
    private const string NotLoaded = "插件沒有載入，不能啟用";
    private const string NotLoadedToAdd = "插件沒有載入，不能新增連線";
    private const string NotLoadedToRemove = "插件沒有載入，不能移除連線";
    private const string NotLoadedToMute = "插件沒有載入，不能設定通知";
    private const string NotStopped = "插件出錯停止時才能重新啟動";

    private static readonly ActionState Usable = new(true, null);

    /// <summary>「啟用」或「停用」。</summary>
    public static ActionState Toggle(PluginActionContext c) => WhenLoaded(c, NotLoaded);

    /// <summary>「新增一組連線」，原因和「啟用」一樣。</summary>
    public static ActionState AddConnection(PluginActionContext c) => WhenLoaded(c, NotLoadedToAdd);

    /// <summary>「不跳 Windows 通知」或「恢復跳 Windows 通知」，原因和「啟用」一樣。</summary>
    public static ActionState MuteToasts(PluginActionContext c) => WhenLoaded(c, NotLoadedToMute);

    /// <summary>「移除這組連線…」。不會動到 <c>plugins.json</c>，讀不到也能用。</summary>
    public static ActionState RemoveConnection(PluginActionContext c) => WhenLoaded(c, NotLoadedToRemove);

    /// <summary>「重新啟動」，只有出錯停止的插件能用。</summary>
    public static ActionState Restart(PluginActionContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.IsRemoving) return Off(Removing);
        if (c.IsPendingInstall) return Off(PendingInstall);
        if (c.IsBusy) return Off(c.BusyReason ?? Busy);
        return c.IsLoaded && c.Condition == PluginCondition.Stopped ? Usable : Off(NotStopped);
    }

    /// <summary>「移除…」。還沒裝好的也能移除，等於取消安裝。</summary>
    public static ActionState Remove(PluginActionContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.IsRemoving) return Off(Removing);
        if (c.IsPendingInstall) return Usable;
        if (!c.IsPlugin || !c.IsListReady) return Off(NoList);
        return c.IsBusy ? Off(c.BusyReason ?? Busy) : Usable;
    }

    private static ActionState WhenLoaded(PluginActionContext c, string notLoaded)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.IsRemoving) return Off(Removing);
        if (c.IsPendingInstall) return Off(PendingInstall);
        if (c.IsBusy) return Off(c.BusyReason ?? Busy);
        return c.IsLoaded ? Usable : Off(notLoaded);
    }

    private static ActionState Off(string reason) => new(false, reason);
}

/// <summary>
/// 「…」選單綁定的內容。載入好的插件（<see cref="PluginDetailViewModel"/>）和左欄其他的項目（<see cref="PluginItemViewModel"/>）共用同一份選單。
/// </summary>
public interface IPluginMenu : INotifyPropertyChanged
{
    /// <summary>第一個項目的文字，「啟用」或「停用」。</summary>
    string EnableText { get; }

    /// <summary>「啟用」或「停用」能不能用。</summary>
    ActionState ToggleState { get; }

    /// <summary>「重新啟動」能不能用。</summary>
    ActionState RestartState { get; }

    /// <summary>跳不跳 Windows 通知的項目，顯示按下去會做的事：「不跳 Windows 通知」或「恢復跳 Windows 通知」。</summary>
    string MuteText { get; }

    /// <summary>選單有跳不跳 Windows 通知的項目：載入好的插件才有。</summary>
    bool ShowsMute { get; }

    /// <summary>跳不跳 Windows 通知的項目能不能用。</summary>
    ActionState MuteState { get; }

    /// <summary>「新增一組連線」能不能用。</summary>
    ActionState AddConnectionState { get; }

    /// <summary>選單有「移除這組連線…」：同一個插件有兩組以上的連線才有。</summary>
    bool ShowsRemoveConnection { get; }

    /// <summary>「移除這組連線…」能不能用。</summary>
    ActionState RemoveConnectionState { get; }

    /// <summary>「移除…」能不能用。</summary>
    ActionState RemoveState { get; }
}
