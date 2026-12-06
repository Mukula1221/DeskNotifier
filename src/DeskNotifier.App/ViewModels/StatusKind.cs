using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 插件的狀態圖示畫哪一種，對到 DeskKit 的 <c>Path.status</c> 樣式。「插件」畫面左欄和主視窗左側下方用同一套，同一個插件兩邊的圖示一樣。
/// </summary>
public enum StatusKind
{
    /// <summary>正常：綠色實心圓。</summary>
    Ok,

    /// <summary>連線中、已停用：空心圓，次要文字色。</summary>
    Idle,

    /// <summary>連不上、需要重新登入、出錯已停止：驚嘆號，錯誤色。</summary>
    Attention,

    /// <summary>沒有載入，或已經移除、重新啟動後才消失：叉叉，錯誤色。</summary>
    NotLoaded,
}

/// <summary>從插件的狀態決定 <see cref="StatusKind"/>。</summary>
public static class StatusKinds
{
    /// <summary>
    /// 正常是 <see cref="StatusKind.Ok"/>。要讓使用者知道的和常駐圖示用同一套規則（<see cref="PluginState.NeedsAttention"/>），是 <see cref="StatusKind.Attention"/>。
    /// 已經移除、等重新啟動的是 <see cref="StatusKind.NotLoaded"/>，和移除後的樣子一致。
    /// 剩下的連線中和已停用是 <see cref="StatusKind.Idle"/>。
    /// </summary>
    public static StatusKind Of(PluginState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Condition == PluginCondition.Removing) return StatusKind.NotLoaded;
        return state.Condition == PluginCondition.Ok ? StatusKind.Ok : state.NeedsAttention ? StatusKind.Attention : StatusKind.Idle;
    }
}
