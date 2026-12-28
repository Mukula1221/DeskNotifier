namespace DeskNotifier.Core.Tests;

public class EventHandlersTests
{
    [Fact]
    public void NobodyListens_DoesNothing() =>
        EventHandlers.RaiseEach((Action?)null, handler => handler(), ex => Assert.Fail(ex.ToString()));

    [Fact]
    public void OneFails_TheOthersAreStillCalled_AndTheFailureIsReported()
    {
        var called = new List<string>();
        var failures = new List<Exception>();
        var broken = new InvalidOperationException("broken handler");
        Action handlers = () => called.Add("first");
        handlers += () => throw broken;
        handlers += () => called.Add("last");

        EventHandlers.RaiseEach(handlers, handler => handler(), failures.Add);

        Assert.Equal(["first", "last"], called);
        Assert.Same(broken, Assert.Single(failures));
    }

    [Fact]
    public void ArgumentsArePassedToEveryHandler()
    {
        var got = new List<int>();
        Action<int> handlers = got.Add;
        handlers += number => got.Add(number * 10);

        EventHandlers.RaiseEach(handlers, handler => handler(7), ex => Assert.Fail(ex.ToString()));

        Assert.Equal([7, 70], got);
    }
}
