using System.Text;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.Tests;

public sealed class TrayPresenterTests
{
    private static readonly PluginState Ok = new(PluginCondition.Ok);

    [Fact]
    public void Tray_ShowsTheCount()
    {
        Assert.Equal(new TrayAppearance("3", false, "3 則還沒看"), TrayPresenter.Describe(3, [("示範插件", Ok)], null));
        Assert.Equal(new TrayAppearance(null, false, "沒有新通知"), TrayPresenter.Describe(0, [("示範插件", Ok)], null));
        Assert.Equal("9", TrayPresenter.Describe(9, [], null).Badge);
        Assert.Equal(new TrayAppearance("9+", false, "12 則還沒看"), TrayPresenter.Describe(12, [], null));
    }

    [Fact]
    public void Tray_ShowsWhichPluginHasAProblem()
    {
        var plugins = new[] { ("示範插件", new PluginState(PluginCondition.Unreachable, "連不到主機")), ("郵件", Ok) };

        Assert.Equal(new TrayAppearance(null, true, "示範插件：連不上"), TrayPresenter.Describe(0, plugins, null));
        Assert.Equal(new TrayAppearance("2", true, "示範插件：連不上\n2 則還沒看"), TrayPresenter.Describe(2, plugins, null));
        Assert.Equal(
            new TrayAppearance(null, true, "郵件：需要重新登入\n聊天：出錯已停止"),
            TrayPresenter.Describe(0, [("郵件", new PluginState(PluginCondition.SignInNeeded)), ("聊天", new PluginState(PluginCondition.Stopped))], null));
    }

    // 使用者自己停用的不是異常，停用的原因也不用一直掛在圖示上
    [Fact]
    public void Tray_IgnoresDisabledPlugins()
    {
        var plugins = new[] { ("示範插件", new PluginState(PluginCondition.Disabled, "還沒輸入密碼")), ("郵件", new PluginState(PluginCondition.Connecting)) };

        Assert.Equal(new TrayAppearance("2", false, "2 則還沒看"), TrayPresenter.Describe(2, plugins, null));
    }

    [Fact]
    public void Tray_ToolTip_IsNeverLongerThan127()
    {
        var plugins = Enumerable.Range(1, 30)
            .Select(i => ($"插件 {i} " + string.Concat(Enumerable.Repeat("👍名稱", 20)), new PluginState(PluginCondition.SignInNeeded)))
            .ToList();

        foreach (var count in new[] { 0, 5, 1234 })
        {
            foreach (var problem in new[] { null, "系統通知跳不出來" })
            {
                for (var shown = 0; shown <= plugins.Count; shown++)
                {
                    var toolTip = TrayPresenter.Describe(count, plugins.Take(shown).ToList(), problem).ToolTip;

                    Assert.InRange(toolTip.Length, 1, 127);
                    // 切到 emoji 的一半會變成亂碼
                    Assert.Equal(toolTip, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(toolTip)));
                    if (problem is not null) Assert.StartsWith(problem, toolTip);
                }
            }
        }

        Assert.EndsWith("…", TrayPresenter.Describe(1234, plugins, null).ToolTip);
    }

    [Fact]
    public void Tray_SaysWhenToastsDoNotWork()
    {
        Assert.Equal(new TrayAppearance("3", true, "系統通知跳不出來\n3 則還沒看"), TrayPresenter.Describe(3, [("示範插件", Ok)], "系統通知跳不出來"));
        Assert.Equal(new TrayAppearance(null, true, "系統通知跳不出來"), TrayPresenter.Describe(0, [], "系統通知跳不出來"));
    }
}
