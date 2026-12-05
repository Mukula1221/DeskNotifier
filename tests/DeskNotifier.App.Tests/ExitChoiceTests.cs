namespace DeskNotifier.App.Tests;

// 「重新啟動」和常駐圖示的「結束」幾乎同時按的時候，先開始的那一個算數
public sealed class ExitChoiceTests
{
    [Fact]
    public void Restart_IsRemembered_RightAway()
    {
        var choice = new ExitChoice();
        Assert.False(choice.Restarts);

        Assert.True(choice.TryRestart());
        Assert.True(choice.Restarts);

        // 關程式的流程一定會走到結束，不能把重新啟動蓋掉
        choice.MarkExiting();
        Assert.True(choice.Restarts);
        Assert.False(choice.TryRestart());
    }

    [Fact]
    public void ExitThatAlreadyStarted_DoesNotTurnIntoARestart()
    {
        var choice = new ExitChoice();

        choice.MarkExiting();

        Assert.False(choice.TryRestart());
        Assert.False(choice.Restarts);
    }

    [Fact]
    public void ManyRestartsAtOnce_CloseTheAppOnlyOnce()
    {
        var choice = new ExitChoice();

        var accepted = Enumerable.Range(0, 8).AsParallel().Count(_ => choice.TryRestart());

        Assert.Equal(1, accepted);
        Assert.True(choice.Restarts);
    }
}
