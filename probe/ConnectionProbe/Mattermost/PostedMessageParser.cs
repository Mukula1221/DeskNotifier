using System.Text.Json;

namespace DeskNotifier.Probe.Mattermost;

public sealed record PostedMessage(string ChannelId, string ChannelType, string SenderId, bool MentionsMe);

public static class PostedMessageParser
{
    public static bool IsHello(string eventJson)
    {
        using var json = JsonDocument.Parse(eventJson);
        return EventName(json) == "hello";
    }

    public static PostedMessage? Parse(string eventJson, string myUserId)
    {
        using var json = JsonDocument.Parse(eventJson);
        if (EventName(json) != "posted")
        {
            return null;
        }

        var data = json.RootElement.GetProperty("data");

        // post 和 mentions 的值是字串，裡面才是 JSON，所以要再解一次
        using var post = JsonDocument.Parse(data.GetProperty("post").GetString()!);
        return new PostedMessage(
            post.RootElement.GetProperty("channel_id").GetString()!,
            data.GetProperty("channel_type").GetString()!,
            post.RootElement.GetProperty("user_id").GetString()!,
            MentionsMe(data, myUserId));
    }

    private static bool MentionsMe(JsonElement data, string myUserId)
    {
        if (!data.TryGetProperty("mentions", out var mentions))
        {
            return false;
        }

        var userIds = JsonSerializer.Deserialize<string[]>(mentions.GetString()!);
        return userIds is not null && userIds.Contains(myUserId);
    }

    private static string? EventName(JsonDocument json) =>
        json.RootElement.TryGetProperty("event", out var name) ? name.GetString() : null;
}
