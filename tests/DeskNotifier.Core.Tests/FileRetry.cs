namespace DeskNotifier.Core.Tests;

/// <summary>防毒軟體還在掃剛寫好的檔案時，不能改名也不能刪，會丟例外。等掃完再做一次。</summary>
internal static class FileRetry
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static T WhenNobodyHoldsTheFile<T>(Func<T> act)
    {
        var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        while (true)
        {
            try
            {
                return act();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < giveUp)
            {
                Thread.Sleep(20);
            }
        }
    }

    public static void WhenNobodyHoldsTheFile(Action act) => WhenNobodyHoldsTheFile(() =>
    {
        act();
        return true;
    });
}
