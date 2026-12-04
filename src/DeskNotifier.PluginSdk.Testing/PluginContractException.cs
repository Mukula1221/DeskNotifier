namespace DeskNotifier.PluginSdk.Testing;

/// <summary>插件違反了約定。訊息寫出違反哪一條和怎麼改，有好幾個問題時一個一行。</summary>
/// <param name="message">違反了什麼，以及怎麼改。</param>
/// <param name="inner">插件丟的例外。不是例外造成的，或例外裡有密碼，就是 null。</param>
public sealed class PluginContractException(string message, Exception? inner = null) : Exception(message, inner);
