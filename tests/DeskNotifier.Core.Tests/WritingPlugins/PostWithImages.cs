using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Chat;

public abstract class ChatWithFiles : PollingNotifierPlugin
{
    // address 要和 Markdown 裡寫的一模一樣，圖片沒有顯示時，使用者可以點它
    public static MessageContent ToContent(string message, string address, string fileId, string fileName) =>
        new($"{message}\n\n![截圖]({address})", ContentFormat.Markdown)
        {
            Media = [new ContentMedia(address, fileId, fileName, ContentMediaKind.Image)],
        };

    public override async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(values.Url("server"), $"/files/{Uri.EscapeDataString(reference)}"));
        request.Headers.Authorization = new("Bearer", values.Secret("token"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return false;

        await response.Content.CopyToAsync(destination, ct);
        return true;
    }
}
