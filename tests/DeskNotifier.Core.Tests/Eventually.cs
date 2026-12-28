using System.Runtime.CompilerServices;

namespace DeskNotifier.Core.Tests;

/// <summary>等背景的工作。不是等固定的時間，電腦很忙的時候才不會失敗。程式卡住時測試自己會失敗，不會永遠等下去。</summary>
internal static class Eventually
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>等到 <paramref name="condition"/> 成立。</summary>
    /// <param name="condition">要成立的條件。</param>
    /// <param name="because">失敗時顯示的話，沒有給的話是條件的程式碼。</param>
    public static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string because = "")
    {
        var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < giveUp, $"等了 {Patience.TotalSeconds:0} 秒：{because}");
            await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
        }
    }

    /// <summary>等 <paramref name="work"/> 做完。</summary>
    /// <param name="work">背景的工作。</param>
    /// <param name="what">失敗時顯示的話，沒有給的話是 <paramref name="work"/> 的程式碼。</param>
    public static async Task Done(Task work, [CallerArgumentExpression(nameof(work))] string what = "")
    {
        Assert.True(await Task.WhenAny(work, Task.Delay(Patience, Token)) == work, $"等了 {Patience.TotalSeconds:0} 秒還沒做完：{what}");
        await work;
    }
}
