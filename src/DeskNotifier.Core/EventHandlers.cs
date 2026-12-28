namespace DeskNotifier.Core;

/// <summary>呼叫事件的 handler。</summary>
internal static class EventHandlers
{
    /// <summary>每個 handler 分開呼叫，一個壞掉時其他的還是收得到。</summary>
    /// <param name="handlers">事件。沒有人訂閱是 null，什麼都不做。</param>
    /// <param name="call">怎麼呼叫一個 handler，例如 <c>handler => handler()</c>。</param>
    /// <param name="onFailure">有一個 handler 丟了例外。不能丟例外，丟了的話後面的收不到。</param>
    public static void RaiseEach<T>(T? handlers, Action<T> call, Action<Exception> onFailure) where T : Delegate
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                call(handler);
            }
            catch (Exception ex)
            {
                onFailure(ex);
            }
        }
    }
}
