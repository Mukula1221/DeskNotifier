using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 怎麼顯示一個可以更新或安裝的插件：已安裝的是「插件」畫面說明下面的橫條，還沒裝的是「可安裝插件」小視窗的「安裝」按鈕和說明下面那行字。
/// </summary>
/// <param name="Text">橫條的第一行，或「安裝」下面的字。沒有的話是 null。</param>
/// <param name="Notes">橫條的第二行，這一版改了什麼。只有可以按「更新」時才有。</param>
/// <param name="ButtonText">「更新」「安裝」或「再試一次」，不顯示按鈕是 null。</param>
/// <param name="CanPress">按鈕能按。</param>
/// <param name="ButtonTip">按鈕不能按的原因，能按時是 null。</param>
/// <param name="IsProblem"><paramref name="Text"/> 是失敗的原因，用錯誤色。</param>
/// <param name="NeedsNewerHost">要更新主程式才能裝，安裝版在旁邊放「更新主程式」。</param>
internal sealed record OfferLook(string? Text, string? Notes, string? ButtonText, bool CanPress, string? ButtonTip, bool IsProblem, bool NeedsNewerHost = false)
{
    private const string Retry = "再試一次";

    /// <summary>照設計第 8.3、8.4 節的表決定。</summary>
    public static OfferLook Of(PluginOffer offer)
    {
        var isUpdate = offer.Kind == JobKind.Update;
        var version = offer.Latest.Version;
        var press = isUpdate ? "更新" : "安裝";
        var busy = isUpdate ? "正在更新" : "正在安裝";
        return offer.State switch
        {
            OfferState.Available when isUpdate => new(
                offer.Current is { } current ? $"有新版 {version}，現在是 {current}" : $"有新版 {version}", offer.Latest.Notes, press, true, null, false),
            OfferState.Available => new(null, null, press, true, null, false),
            OfferState.NeedsNewerHost => new(isUpdate ? $"有新版 {version}，需要更新主程式才能安裝" : PluginPackage.NeedsNewerHost, null, null, false, null, false, NeedsNewerHost: true),
            OfferState.Waiting => new("等待中…", null, press, false, busy, false),
            OfferState.Downloading => new($"下載中… {offer.Percent ?? 0}%", null, press, false, busy, false),
            OfferState.Installing => new("安裝中…", null, press, false, busy, false),
            OfferState.Failed => new($"{press}沒有完成：{offer.Problem}。之後會自動再試", null, Retry, true, null, true),
            OfferState.StoppedRetrying => new($"上次{press}沒有完成：{offer.Problem}", null, Retry, true, null, true),

            // 新裝的插件沒有舊版可以退，設計第 8.4 節不給「再試一次」
            _ => new($"{version} 裝不上去：{offer.Problem}", null, isUpdate ? Retry : null, isUpdate, null, true),
        };
    }
}
