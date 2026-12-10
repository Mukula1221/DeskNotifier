using DeskNotifier.App.ViewModels;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.Tests;

public sealed class PluginActionsTests
{
    private const string Removing = "重新啟動後就會移除";
    private const string PendingInstall = "重新啟動後才能使用";
    private const string NoList = "讀不到已安裝的插件紀錄，重新啟動後再試";
    private const string Busy = "正在儲存，完成後才能操作";
    private const string NotLoaded = "插件沒有載入，不能啟用";
    private const string NotStopped = "插件出錯停止時才能重新啟動";
    private const string Enabling = "正在啟用，完成後才能操作";

    // 出錯停止、什麼都沒在做的插件，三個項目都能用。每個測試從這裡改一個條件
    private static readonly PluginActionContext Stopped = new(
        IsLoaded: true, IsRemoving: false, IsPendingInstall: false, IsPlugin: true, IsListReady: true, IsBusy: false, Condition: PluginCondition.Stopped);

    private static readonly ActionState Usable = new(true, null);

    [Fact]
    public void StoppedPlugin_CanDoEverything() => Expect(Stopped, Usable, Usable, Usable);

    [Fact]
    public void Removing_DisablesEverything() =>
        Expect(Stopped with { IsRemoving = true, IsPendingInstall = true, IsListReady = false, IsBusy = true }, Off(Removing), Off(Removing), Off(Removing));

    [Fact]
    public void PendingInstall_CanOnlyBeRemoved() =>
        Expect(Stopped with { IsLoaded = false, IsPendingInstall = true, Condition = null }, Off(PendingInstall), Off(PendingInstall), Usable);

    [Fact]
    public void FolderProblemRow_CannotBeRemoved() =>
        Expect(Stopped with { IsLoaded = false, IsPlugin = false, Condition = null }, Off(NotLoaded), Off(NotStopped), Off(NoList));

    [Fact]
    public void ListNotReady_OnlyBlocksRemove() => Expect(Stopped with { IsListReady = false, IsBusy = false }, Usable, Usable, Off(NoList));

    [Fact]
    public void Busy_DisablesEverything() => Expect(Stopped with { IsBusy = true, IsLoaded = false }, Off(Busy), Off(Busy), Off(Busy));

    [Fact]
    public void NotLoaded_CanOnlyBeRemoved() => Expect(Stopped with { IsLoaded = false, Condition = null }, Off(NotLoaded), Off(NotStopped), Usable);

    [Theory]
    [InlineData(PluginCondition.Disabled)]
    [InlineData(PluginCondition.Connecting)]
    [InlineData(PluginCondition.Ok)]
    [InlineData(PluginCondition.Unreachable)]
    [InlineData(PluginCondition.SignInNeeded)]
    public void NotStopped_CannotBeRestarted(PluginCondition condition) => Expect(Stopped with { Condition = condition }, Usable, Off(NotStopped), Usable);

    [Fact]
    public void AddConnection_HasTheSameReasonsAsToggle()
    {
        Assert.Equal(Usable, PluginActions.AddConnection(Stopped));
        Assert.Equal(Usable, PluginActions.AddConnection(Stopped with { IsListReady = false, Condition = PluginCondition.Disabled }));
        Assert.Equal(Off(Removing), PluginActions.AddConnection(Stopped with { IsRemoving = true, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(PendingInstall), PluginActions.AddConnection(Stopped with { IsLoaded = false, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(Busy), PluginActions.AddConnection(Stopped with { IsBusy = true, IsLoaded = false }));
        Assert.Equal(Off(Enabling), PluginActions.AddConnection(Stopped with { IsBusy = true, BusyReason = Enabling }));
        Assert.Equal(Off("插件沒有載入，不能新增連線"), PluginActions.AddConnection(Stopped with { IsLoaded = false, IsPlugin = false, Condition = null }));
    }

    [Fact]
    public void MuteToasts_HasTheSameReasonsAsToggle()
    {
        Assert.Equal(Usable, PluginActions.MuteToasts(Stopped));
        Assert.Equal(Usable, PluginActions.MuteToasts(Stopped with { IsListReady = false, Condition = PluginCondition.Disabled }));
        Assert.Equal(Off(Removing), PluginActions.MuteToasts(Stopped with { IsRemoving = true, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(PendingInstall), PluginActions.MuteToasts(Stopped with { IsLoaded = false, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(Busy), PluginActions.MuteToasts(Stopped with { IsBusy = true, IsLoaded = false }));
        Assert.Equal(Off("插件沒有載入，不能設定通知"), PluginActions.MuteToasts(Stopped with { IsLoaded = false, IsPlugin = false, Condition = null }));
    }

    [Fact]
    public void RemoveConnection_NotWhileRemovingInstallingOrBusy()
    {
        // 不會動到 plugins.json，讀不到也能移除一組連線
        Assert.Equal(Usable, PluginActions.RemoveConnection(Stopped with { IsListReady = false, Condition = PluginCondition.Ok }));
        Assert.Equal(Off(Removing), PluginActions.RemoveConnection(Stopped with { IsRemoving = true, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(PendingInstall), PluginActions.RemoveConnection(Stopped with { IsLoaded = false, IsPendingInstall = true, IsBusy = true }));
        Assert.Equal(Off(Busy), PluginActions.RemoveConnection(Stopped with { IsBusy = true }));
        Assert.Equal(Off("插件沒有載入，不能移除連線"), PluginActions.RemoveConnection(Stopped with { IsLoaded = false, Condition = null }));
    }

    private static ActionState Off(string reason) => new(false, reason);

    private static void Expect(PluginActionContext context, ActionState toggle, ActionState restart, ActionState remove)
    {
        Assert.Equal(toggle, PluginActions.Toggle(context));
        Assert.Equal(restart, PluginActions.Restart(context));
        Assert.Equal(remove, PluginActions.Remove(context));
    }
}
