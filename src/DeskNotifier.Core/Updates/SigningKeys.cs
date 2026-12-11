namespace DeskNotifier.Core.Updates;

/// <summary>主程式信任的簽章公鑰。插件索引要由其中一把對應的私鑰簽過，主程式才會用。</summary>
/// <remarks>
/// 維護者用 <c>dotnet run --project src/DeskNotifier.Release -- keygen --out 金鑰檔路徑</c> 產生金鑰，
/// 把印出來的公鑰 Base64 加進 <see cref="Keys"/>。最多兩把，換鑰時新舊兩把並存。
/// 清單是空的時候，主程式不接受任何插件索引。
/// </remarks>
public static class SigningKeys
{
    // SubjectPublicKeyInfo 的 DER 轉成 Base64，只能是 P-256 的公鑰
    private static readonly string[] Keys = ["MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEJyM+OkBXduOJyYfKOtse+HdzUW5NYBtY8K2mMfhptcnHWLx0AOVZpdqd9KV4d5KYASqbcBrwahawEIszMlXEvA=="];

    /// <summary>信任的公鑰，SubjectPublicKeyInfo 的 DER。</summary>
    public static IReadOnlyList<ReadOnlyMemory<byte>> Trusted { get; } =
        Array.AsReadOnly(Keys.Select(key => (ReadOnlyMemory<byte>)Convert.FromBase64String(key)).ToArray());
}
