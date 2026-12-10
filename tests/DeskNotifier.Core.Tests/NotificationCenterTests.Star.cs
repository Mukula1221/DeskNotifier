using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

// 星號
public sealed partial class NotificationCenterTests
{
    [Fact]
    public void SetStarred_ChangesTheInbox()
    {
        PublishMail(1, 2);
        var changes = _changes;

        _center.SetStarred([InboxMail(1)], true);

        Assert.True(InboxMail(1).IsStarred);
        Assert.False(InboxMail(2).IsStarred);
        Assert.Equal(changes + 1, _changes);

        _center.SetStarred([InboxMail(1)], false);

        Assert.False(InboxMail(1).IsStarred);
    }
}
