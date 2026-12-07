using DeskNotifier.PluginSdk;

namespace Chat;

public sealed record ChatFile(string Name, long? Size);

public sealed record ChatPost(string Id, string Sender, string Message, IReadOnlyList<ChatFile> Files);

public static class PostItems
{
    public static NotificationItem ToItem(ChatPost post, DateTimeOffset time, Uri openUri, bool isCatchUp) =>
        new(post.Id, post.Sender, post.Message.Split('\n', 2)[0], time, openUri, new NotificationKind("則", "訊息"), isCatchUp)
        {
            // 清單上只看得到 Body 這一行，整篇放在 Content
            Content = new MessageContent(post.Message, ContentFormat.Markdown)
            {
                Attachments = [.. post.Files.Select(f => new ContentAttachment(f.Name, f.Size))],
            },
        };
}
