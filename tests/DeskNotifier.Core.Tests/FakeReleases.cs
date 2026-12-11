using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

/// <summary>假的 GitHub Releases：發布簽過章的插件索引和插件檔，記下每一個請求。</summary>
/// <remarks>Downloader 會 Dispose 給它的 handler，所以這裡不在 Dispose 收掉金鑰，同一份可以給好幾個 Downloader 用。</remarks>
internal sealed class FakeReleases : HttpMessageHandler
{
    public static readonly Uri Source = new("https://github.com/owner/desk-notifier-plugins/releases");

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _responses = new();
    private readonly ConcurrentQueue<Uri> _requests = new();
    private readonly ConcurrentQueue<string> _userAgents = new();

    public ReadOnlyMemory<byte>[] Keys => [_key.ExportSubjectPublicKeyInfo()];

    public IReadOnlyList<Uri> Requests => [.. _requests];

    public IReadOnlyList<string> UserAgents => [.. _userAgents];

    public int IndexRequests => Requests.Count(uri => uri == PluginReleases.IndexAddress(Source));

    /// <summary>設了之後，每個請求都要等這個完成才回應。</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>取消也繼續等 <see cref="Hold"/>，像是取消之前就已經下載完、取消來不及了。</summary>
    public bool HoldIgnoresCancel { get; set; }

    public static JsonObject Plugin(string id, string version = "0.2.0", string minimumHostVersion = "0.1.0", string sha256 = "", long size = 100) => new()
    {
        ["id"] = id,
        ["name"] = id,
        ["description"] = $"{id} 的說明",
        ["version"] = version,
        ["minimumHostVersion"] = minimumHostVersion,
        ["file"] = $"{id}-{version}.dnplugin",
        ["size"] = size,
        ["sha256"] = sha256.Length > 0 ? sha256 : new string('a', 64),
    };

    /// <summary>第 <paramref name="serial"/> 次發布的標籤：第 1 次是 2026.01.01，第 5 次是 2026.01.05。</summary>
    public static string TagOf(long serial) =>
        new DateOnly(2026, 1, 1).AddDays(checked((int)serial - 1)).ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);

    /// <summary>發布一個新的 Release，插件索引的網址改指到這一份。</summary>
    /// <returns>插件索引的原始 bytes。</returns>
    public byte[] Publish(long serial, params JsonObject[] plugins) => Publish(serial, TagOf(serial), extra: null, plugins);

    public byte[] Publish(long serial, string? extra, params JsonObject[] plugins) => Publish(serial, TagOf(serial), extra, plugins);

    /// <summary>用指定的標籤發布，例如和今天同一天。</summary>
    public byte[] PublishTagged(long serial, string tag, params JsonObject[] plugins) => Publish(serial, tag, extra: null, plugins);

    private byte[] Publish(long serial, string tag, string? extra, JsonObject[] plugins)
    {
        var index = new JsonObject
        {
            ["format"] = 1,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["plugins"] = new JsonArray([.. plugins]),
        };
        if (extra is not null) index["extra"] = extra;
        var json = Encoding.UTF8.GetBytes(index.ToJsonString());
        Serve(PluginReleases.IndexAddress(Source), json);
        Serve(PluginReleases.SignatureAddress(Source, tag), Sign(json));
        return json;
    }

    public byte[] Sign(byte[] json) =>
        Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

    public void Serve(Uri address, byte[] content) => _responses[address.AbsoluteUri] = () => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(content),
    };

    public void Fail(Uri address, HttpStatusCode status) => _responses[address.AbsoluteUri] = () => new HttpResponseMessage(status);

    public void Throw(Uri address, Exception error) => _responses[address.AbsoluteUri] = () => throw error;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _userAgents.Enqueue(request.Headers.UserAgent.ToString());
        _requests.Enqueue(request.RequestUri!);
        if (Hold is { } hold) await (HoldIgnoresCancel ? hold.Task : hold.Task.WaitAsync(cancellationToken));
        return _responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
