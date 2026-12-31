using Avalonia.Controls;
using Avalonia.Media;
using DeskKit.Core.Text;

namespace DeskNotifier.App.Views;

/// <summary>播一部影片的元件，播完就丟。只能在畫面執行緒上使用。</summary>
internal interface IVideoPlayer : IDisposable
{
    /// <summary>要放進畫面的控制項。放進去之後才能呼叫 <see cref="LoadAsync"/>。</summary>
    Control View { get; }

    /// <summary>焦點在影片裡時按了 Esc。元件自己收走鍵盤，外面收不到。</summary>
    event Action? EscapePressed;

    /// <summary>準備好第一格畫面，還不播。</summary>
    /// <param name="file">整個影片檔。</param>
    /// <param name="background">影片旁邊空的地方的顏色。</param>
    /// <param name="ct">不播了。</param>
    /// <returns>格式不支援，或這台電腦沒有播放元件是 null。</returns>
    Task<VideoReady?> LoadAsync(ReadOnlyMemory<byte> file, Color background, CancellationToken ct);

    /// <summary>開始播放。</summary>
    void Play();
}

/// <summary>影片準備好了。</summary>
/// <param name="FirstFrame">第一格畫面，元件出現之前和離開時顯示。拿不到是 null。</param>
internal sealed record VideoReady(RichImage? FirstFrame);
