using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeskNotifier.Core.Notifications;

/// <summary>太長的通知 Id 改記 SHA-256，前面加 <c>#</c>。</summary>
/// <remarks>結果會存進檔案，也是系統通知的 Id，所以算法不能改。</remarks>
internal static class HashedId
{
    public static string Of(string id) => $"#{Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(id.AsSpan())))}";

    /// <summary>
    /// 看起來已經是 <see cref="Of"/> 的結果。這種 Id 也要再算一次，這樣 # 開頭的一定是 SHA-256，
    /// 沒有人能取一個 Id，剛好和另一個 Id 的 SHA-256 一樣。
    /// </summary>
    public static bool LooksHashed(string id) => id.StartsWith('#');
}
