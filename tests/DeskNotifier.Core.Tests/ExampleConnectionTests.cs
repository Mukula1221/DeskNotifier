using System.Reflection;
using Announcements;

namespace DeskNotifier.Core.Tests;

public class ExampleConnectionTests
{
    /// <summary>
    /// docs/writing-plugins.md 的例子會被照抄，所以連線的設定要安全。假的伺服器會換掉這個 handler，其他測試看不到。
    /// </summary>
    [Fact]
    public void Example_FollowsNoRedirects_AndSharesNoCookies()
    {
        var http = typeof(AnnouncementPlugin).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(new AnnouncementPlugin());
        var handler = typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(http);

        var settings = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(settings.AllowAutoRedirect);
        Assert.False(settings.UseCookies);
    }
}
