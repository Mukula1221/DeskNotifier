using DeskKit.Forms;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Tests;

public sealed class ChoiceNamesTests
{
    [Fact]
    public void WithAncestors_AddsParents()
    {
        var all = new Dictionary<string, FieldChoice>
        {
            ["a"] = new("a", "公司"),
            ["b"] = new("b", "部門") { Parent = "a" },
            ["c"] = new("c", "小組") { Parent = "b" },
        };

        var names = ChoiceNames.WithAncestors([all["c"]], all.GetValueOrDefault);

        Assert.Equal(["c", "b", "a"], names.Select(c => c.Value));
    }

    [Fact]
    public void WithAncestors_StopsAtALoop()
    {
        var all = new Dictionary<string, FieldChoice>
        {
            ["a"] = new("a", "甲") { Parent = "b" },
            ["b"] = new("b", "乙") { Parent = "a" },
        };

        var names = ChoiceNames.WithAncestors([all["a"]], all.GetValueOrDefault);

        Assert.Equal(["a", "b"], names.Select(c => c.Value));
    }

    [Fact]
    public void Selected_BrokenList_IsEmpty()
    {
        var field = new SettingField("folders", "資料夾", FieldKind.MultiChoice);

        Assert.Empty(ChoiceNames.Selected(field, new Dictionary<string, string> { ["folders"] = "[壞掉" }));
    }
}
