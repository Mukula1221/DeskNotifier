using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using DeskKit.Core.Text;

namespace DeskNotifier.App.Views;

/// <summary>
/// 用系統內建的瀏覽器元件播影片。影片是別人給的，在瀏覽器自己的沙箱裡解開，主程式不碰內容。
/// 頁面是寫死的，只播手上這一份，連不到任何網路。無痕模式，不會留下紀錄。
/// </summary>
/// <param name="folder">瀏覽器元件放自己檔案的資料夾，不會有影片。</param>
internal sealed class WebVideoPlayer(string folder) : IVideoPlayer
{
    // 轉成 base64 剛好是 1 MB
    private const int PartBytes = 768 * 1024;

    // 第一格畫面最寬、最高，和頁面裡寫的一樣
    private const int FrameSize = 960;

    // 載入元件大約 1.5 秒，電腦很忙時會更久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private const string Page = """
        <!DOCTYPE html><html lang="zh-Hant"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; media-src blob:; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
        <style>html,body{margin:0;height:100%;overflow:hidden}video{width:100%;height:100%;outline:none}</style></head>
        <body><video id="v" controls controlslist="nodownload noremoteplayback" disablepictureinpicture preload="auto"></video><script>
        const parts = [], v = document.getElementById('v'), say = m => invokeCSharpAction(m);
        function add(text) { const s = atob(text), b = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) b[i] = s.charCodeAt(i); parts.push(b); return parts.length; }
        function frame() {
          const k = Math.min(1, 960 / v.videoWidth, 960 / v.videoHeight), c = document.createElement('canvas');
          c.width = Math.max(1, Math.round(v.videoWidth * k)); c.height = Math.max(1, Math.round(v.videoHeight * k));
          // 寬高不是 16 的倍數的影片（例如 960x540），邊緣會多一條綠線，所以少取兩個點
          const g = c.getContext('2d'), w = Math.max(1, v.videoWidth - 2), h = Math.max(1, v.videoHeight - 2); g.drawImage(v, 0, 0, w, h, 0, 0, c.width, c.height);
          const d = g.getImageData(0, 0, c.width, c.height).data; let s = '';
          for (let i = 0; i < d.length; i += 8192) s += String.fromCharCode(...d.subarray(i, i + 8192));
          return c.width + '|' + c.height + '|' + btoa(s);
        }
        function load(background) {
          document.body.style.background = background;
          v.onerror = () => say('cannot');
          v.onloadeddata = () => { let f = ''; if (!v.videoWidth) return say('cannot'); try { f = frame(); } catch { } say('ready|' + f); };
          v.src = URL.createObjectURL(new Blob(parts)); parts.length = 0; return 1;
        }
        function play() { v.play().catch(() => {}); v.focus(); return 1; }
        document.addEventListener('keydown', e => { if (e.key === 'Escape') say('escape'); });
        document.addEventListener('contextmenu', e => e.preventDefault());
        </script></body></html>
        """;

    private readonly TaskCompletionSource<bool> _loaded = new();
    private readonly TaskCompletionSource<VideoReady?> _answer = new();
    private NativeWebView? _web;

    public event Action? EscapePressed;

    public Control View => _web ??= Create();

    public async Task<VideoReady?> LoadAsync(ReadOnlyMemory<byte> file, Color background, CancellationToken ct)
    {
        if (_web is not { } web) return null;
        try
        {
            web.NavigateToString(Page);
            if (!await _loaded.Task.WaitAsync(Patience, ct)) return null;

            for (var at = 0; at < file.Length; at += PartBytes)
            {
                ct.ThrowIfCancellationRequested();
                await web.InvokeScript($"add('{Convert.ToBase64String(file.Span[at..Math.Min(at + PartBytes, file.Length)])}')");
            }

            await web.InvokeScript($"load('#{background.R:x2}{background.G:x2}{background.B:x2}')");
            return await _answer.Task.WaitAsync(Patience, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 舊的系統可能沒有這個元件，或公司的設定不讓它跑
            Trace.TraceError($"影片播放元件不能用：{ex}");
            return null;
        }
    }

    public async void Play()
    {
        try
        {
            if (_web is { } web) await web.InvokeScript("play()");
        }
        catch (Exception ex)
        {
            // 使用者還可以自己按播放
            Trace.TraceError($"影片沒有自動播放：{ex}");
        }
    }

    public void Dispose()
    {
        if (_web is not { } web) return;
        _web = null;
        web.WebMessageReceived -= OnMessage;
        _loaded.TrySetResult(false);
        _answer.TrySetResult(null);
    }

    private NativeWebView Create()
    {
        var web = new NativeWebView();
        web.EnvironmentRequested += (_, e) =>
        {
            switch (e)
            {
                case WindowsWebView2EnvironmentRequestedEventArgs windows:
                    (windows.UserDataFolder, windows.IsInPrivateModeEnabled) = (folder, true);
                    break;
                case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                    apple.NonPersistentDataStore = true;
                    break;
            }
        };
        web.NavigationCompleted += (_, e) => _loaded.TrySetResult(e.IsSuccess);
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.WebMessageReceived += OnMessage;
        return web;
    }

    private void OnMessage(object? sender, WebMessageReceivedEventArgs e)
    {
        switch (e.Body)
        {
            case "cannot":
                _answer.TrySetResult(null);
                break;
            case "escape":
                EscapePressed?.Invoke();
                break;
            case { } body when body.StartsWith("ready|", StringComparison.Ordinal):
                _answer.TrySetResult(new VideoReady(ParseFrame(body["ready|".Length..])));
                break;
        }
    }

    // 播放頁給的是已經解開的像素，不是圖檔。寬高和長度對不起來就不要
    private static RichImage? ParseFrame(string text)
    {
        if (text.Split('|') is not [var w, var h, var data] || !int.TryParse(w, out var width) || !int.TryParse(h, out var height)
            || width is < 1 or > FrameSize || height is < 1 or > FrameSize) return null;

        var pixels = new byte[width * height * 4];
        if (!Convert.TryFromBase64String(data, pixels, out var length) || length != pixels.Length) return null;

        // 瀏覽器給的是紅綠藍，畫面要藍綠紅
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return new RichImage("", width, height, pixels);
    }
}
