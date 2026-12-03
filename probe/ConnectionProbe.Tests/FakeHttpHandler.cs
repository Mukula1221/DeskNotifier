using System.Net;
using System.Text;

namespace DeskNotifier.Probe.Tests;

// 沒有設定的路徑會回 200 和 HTML，跟真的 Mattermost 一樣
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _replies = [];

    public List<HttpRequestMessage> Requests { get; } = [];

    public int CountOf(string path) => Requests.Count(r => r.RequestUri!.AbsolutePath == path);

    public FakeHttpHandler Json(string path, string body, HttpStatusCode status = HttpStatusCode.OK, string? token = null)
    {
        _replies[path] = () =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token is not null)
            {
                response.Headers.Add("Token", token);
            }

            return response;
        };
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        var response = _replies.TryGetValue(request.RequestUri!.AbsolutePath, out var reply)
            ? reply()
            : new HttpResponseMessage { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") };
        return Task.FromResult(response);
    }
}
