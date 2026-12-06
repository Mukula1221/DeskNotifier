namespace DeskNotifier.Core.Plugins;

/// <summary>一組連線的插件現在怎麼樣。</summary>
public enum PluginCondition
{
    /// <summary>使用者停用，或還沒開始。</summary>
    Disabled,

    /// <summary>開始了，插件還沒說連上。重試的時候也會短暫變成這個。</summary>
    Connecting,

    /// <summary>連上了，正常運作。</summary>
    Ok,

    /// <summary>連不上或插件出錯，正在等下一次重試。</summary>
    Unreachable,

    /// <summary>服務不接受帳號或密碼，不會自己重試，要使用者重新輸入。</summary>
    SignInNeeded,

    /// <summary>插件一直出錯，已經停下來，要使用者重新啟動。</summary>
    Stopped,

    /// <summary>使用者已經移除，但這次執行還載著，重新啟動後才會真的消失。不算連不上，不跳提醒。</summary>
    Removing,
}

/// <summary>插件的狀態，以及給使用者看的原因。不可變，可以從多個執行緒讀。</summary>
/// <param name="Condition">現在怎麼樣。</param>
/// <param name="Reason">給使用者看的原因，已經用 <c>DisplayText.Clean</c> 整理過。沒有原因是 null。</param>
public sealed record PluginState(PluginCondition Condition, string? Reason = null)
{
    /// <summary>要讓使用者知道：連不上、需要重新登入、出錯已停止。使用者自己停用的不算。</summary>
    public bool NeedsAttention => Condition is PluginCondition.Unreachable or PluginCondition.SignInNeeded or PluginCondition.Stopped;

    /// <summary>畫面上顯示的狀態名稱。</summary>
    public string Label => Condition switch
    {
        PluginCondition.Connecting => "連線中",
        PluginCondition.Ok => "正常",
        PluginCondition.Unreachable => "連不上",
        PluginCondition.SignInNeeded => "需要重新登入",
        PluginCondition.Stopped => "出錯已停止",
        PluginCondition.Removing => "重新啟動後移除",
        _ => "已停用",
    };

    /// <summary>狀態名稱，有原因時接「：原因」，例如「需要重新登入：帳號或密碼錯誤」。</summary>
    public string Text => Reason is { } reason ? $"{Label}：{reason}" : Label;
}
