using Avalonia.Controls;
using Avalonia.Media;
using DeskKit.Core.Text;
using DeskNotifier.App.Views;

namespace DeskNotifier.App.Tests;

/// <summary>假的播放元件，記下拿到的影片。測試沒有真的瀏覽器元件可以用。</summary>
internal sealed class FakeVideoPlayer : IVideoPlayer
{
    public event Action? EscapePressed;

    // 要在畫面執行緒上建立，測試類別的建構式不是
    public Control View => field ??= new Border { Name = "FakePlayer" };

    public byte[]? Played { get; private set; }

    public bool CanPlay { get; set; } = true;

    /// <summary>不是 null 的話，要等測試放行才準備好。</summary>
    public TaskCompletionSource? Hold { get; set; }

    public bool IsPlaying { get; private set; }

    public bool IsDisposed { get; private set; }

    public async Task<VideoReady?> LoadAsync(ReadOnlyMemory<byte> file, Color background, CancellationToken ct)
    {
        Played = file.ToArray();
        if (Hold is { } hold) await hold.Task.WaitAsync(ct);
        return CanPlay ? new VideoReady(new RichImage("", 2, 1, new byte[8])) : null;
    }

    public void Play() => IsPlaying = true;

    public void PressEscape() => EscapePressed?.Invoke();

    public void Dispose() => IsDisposed = true;
}

/// <summary>假的「另存新檔」，記下建議的檔名。</summary>
internal sealed class FakeSavePicker(string? path) : DeskNotifier.App.ViewModels.ISavePicker
{
    public List<string> Suggested { get; } = [];

    public Task<string?> PickAsync(string suggestedName)
    {
        Suggested.Add(suggestedName);
        return Task.FromResult(path);
    }
}
