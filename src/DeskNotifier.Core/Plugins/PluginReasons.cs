using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>連不上、登入失敗時給使用者看的原因。插件有寫就用插件寫的，整理過。</summary>
internal static class PluginReasons
{
    private const int MaxLength = 200;

    public static string Unreachable(Exception? error) => Of(error, "連不到服務");

    public static string SignIn(Exception? error) => Of(error, "帳號或密碼錯誤");

    // 只有約定裡的兩種例外會讀訊息。這兩種是 sealed，讀 Message 不會執行插件的程式
    private static string Of(Exception? error, string fallback) =>
        error is PluginUnreachableException or PluginSignInException ? CleanText.Or(error.Message, MaxLength, fallback) : fallback;
}
