using DeskNotifier.App.ViewModels;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.Tests;

public sealed class StatusKindsTests
{
    [Fact]
    public void Removing_IsNotLoaded()
    {
        Assert.Equal(StatusKind.NotLoaded, StatusKinds.Of(new PluginState(PluginCondition.Removing)));
    }
}
