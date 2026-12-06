using DeskNotifier.App.ViewModels;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.Tests;

public sealed class PluginActionsTests
{
    private const string Removing = "重新啟動後就會移除";
    private const string PendingInstall = "重新啟動後才能使用";
    private const string NoList = "讀不到插件清單，重新啟動後再試";
    private const string Busy = "正在儲存，完成後才能操作";
    private const string NotLoaded = "插件沒有載入，不能啟用";
    private const string NotStopped = "插件出錯停止時才能重新啟動";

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
    public void ListNotReady_OnlyBlocksRemove() => Expect(Stopped with { IsListReady = false, IsBusy = true }, Off(Busy), Off(Busy), Off(NoList));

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

    private static ActionState Off(string reason) => new(false, reason);

    private static void Expect(PluginActionContext context, ActionState toggle, ActionState restart, ActionState remove)
    {
        Assert.Equal(toggle, PluginActions.Toggle(context));
        Assert.Equal(restart, PluginActions.Restart(context));
        Assert.Equal(remove, PluginActions.Remove(context));
    }
}
