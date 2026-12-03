using System.Net.WebSockets;
using System.Text;
using DeskNotifier.Probe.Mattermost;

namespace DeskNotifier.Probe.Tests;

public class WebSocketTextTests
{
    [Fact]
    public async Task SplitChineseText_IsJoinedBeforeDecoding()
    {
        var bytes = Encoding.UTF8.GetBytes("測試");
        var socket = new FakeWebSocket((bytes[..2], false), (bytes[2..], true), (Encoding.UTF8.GetBytes("b"), true));

        var messages = await WebSocketText.ReadAsync(socket, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["測試", "b"], messages);
    }

    private sealed class FakeWebSocket(params (byte[] Data, bool End)[] frames) : WebSocket
    {
        private int _next;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            if (_next == frames.Length)
            {
                return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
            }

            var (data, end) = frames[_next++];
            data.CopyTo(buffer.AsSpan());
            return Task.FromResult(new WebSocketReceiveResult(data.Length, WebSocketMessageType.Text, end));
        }

        public override void Abort() { }
        public override void Dispose() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override Task SendAsync(ArraySegment<byte> b, WebSocketMessageType t, bool e, CancellationToken ct) => Task.CompletedTask;
    }
}
