using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>內文裡的一個圖片或影片，現在要怎麼顯示。</summary>
/// <param name="Media">哪一個。</param>
/// <param name="Pixels">下載好的圖片。還沒下載、抓不到，或是影片的話是 null。</param>
/// <param name="IsLoading">圖片還在下載。</param>
public sealed record ShownMedia(ContentMedia Media, ImagePixels? Pixels, bool IsLoading);
