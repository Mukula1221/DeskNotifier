using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace DeskNotifier.Probe.Mattermost;

public static class WebSocketText
{
    public static async IAsyncEnumerable<string> ReadAsync(
        WebSocket socket, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var frame = await ReceiveAsync(socket, buffer, ct);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                yield break;
            }

            message.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage)
            {
                // 一個中文字可能被切到兩段，要接完整才能解碼
                yield return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
            }
        }
    }

    private static async Task<WebSocketReceiveResult> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        try
        {
            return await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // 主機太久沒回應時，.NET 丟的是「取消」，但使用者並沒有取消
            throw new WebSocketException("主機沒有回應", ex);
        }
    }
}
