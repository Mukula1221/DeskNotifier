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
    public void Update_IsRemembered_AndWinsOverLaterChoices()
    {
        var choice = new ExitChoice();
        Assert.False(choice.Updates);

        Assert.True(choice.TryUpdate());
        Assert.True(choice.Updates);
        Assert.False(choice.Restarts);

        choice.MarkExiting();
        Assert.False(choice.TryRestart());
        Assert.False(choice.TryUpdate());
        Assert.True(choice.Updates);
        Assert.False(choice.Restarts);
    }

    [Fact]
    public void RestartThatCameFirst_DoesNotTurnIntoAnUpdate()
    {
        var choice = new ExitChoice();

        Assert.True(choice.TryRestart());

        Assert.False(choice.TryUpdate());
        Assert.False(choice.Updates);
        Assert.True(choice.Restarts);
    }

    [Fact]
    public void ExitThatAlreadyStarted_DoesNotTurnIntoAnUpdate()
    {
        var choice = new ExitChoice();

        choice.MarkExiting();

        Assert.False(choice.TryUpdate());
        Assert.False(choice.Updates);
    }

    [Fact]
    public void RestartAndUpdateAtOnce_OnlyOneCounts()
    {
        var choice = new ExitChoice();

        var accepted = Enumerable.Range(0, 8).AsParallel().Count(i => i % 2 == 0 ? choice.TryRestart() : choice.TryUpdate());

        Assert.Equal(1, accepted);
        Assert.NotEqual(choice.Restarts, choice.Updates);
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
