using DeskKit.Core.Secrets;
using DeskKit.Core.Toasts;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class StatusAlertsTests : IDisposable
{
    private const string MailPlugin = "信\u200B箱";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly NotificationCenter _center;
    private readonly StatusAlerts _alerts;
    private bool _alertWhenDisconnected = true;

    public StatusAlertsTests()
    {
        var store = new NotificationStore(Path.Combine(_folder.FullName, "notifications.dat"), new MemorySecretStore(), _time);
        _center = new NotificationCenter(store, _toasts, _time);
        _alerts = new StatusAlerts(_center, () => _alertWhenDisconnected, _time);
    }

    public void Dispose()
    {
        _alerts.Dispose();
        _center.Dispose();
        FileRetry.WhenNobodyHoldsTheFile(() => _folder.Delete(recursive: true));
    }

    [Fact]
    public void DisconnectedFor10Minutes_AlertsOnce()
    {
        Update(PluginCondition.Ok);
        Update(PluginCondition.Unreachable, "連不到主機");

        Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, _toasts.ShownCount);
        Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new Toast("status|mail", "信箱 已經 10 分鐘連不上", "連不到主機"), Assert.Single(_toasts.Visible));

        Update(PluginCondition.Connecting);
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void ReconnectedBefore10Minutes_DoesNotAlert()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(9));
        Update(PluginCondition.Connecting);
        Update(PluginCondition.Ok);

        Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void NextDisconnection_AlertsAgain()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(10));
        Update(PluginCondition.Ok);
        Update(PluginCondition.Unreachable, "伺服器回傳 503");

        Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(2, _toasts.ShownCount);
        Assert.Equal(new Toast("status|mail", "信箱 已經 10 分鐘連不上", "伺服器回傳 503"), Assert.Single(_toasts.Visible));
    }

    [Fact]
    public void DisconnectAlert_CanBeTurnedOff()
    {
        _alertWhenDisconnected = false;
        Update(PluginCondition.Unreachable, "連不到主機");

        Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void SignInNeededAndStopped_AlertAtOnce_EvenWhenTurnedOff()
    {
        _alertWhenDisconnected = false;

        Update(PluginCondition.SignInNeeded, "帳號或密碼錯誤");
        Assert.Equal(new Toast("status|mail", "信箱 需要重新登入", "帳號或密碼錯誤"), Assert.Single(_toasts.Visible));
        Update(PluginCondition.SignInNeeded, "帳號或密碼錯誤");
        Assert.Equal(1, _toasts.ShownCount);

        Update(PluginCondition.Connecting);
        Update(PluginCondition.Stopped, "插件發生錯誤，已經試了 5 次");
        Assert.Equal(new Toast("status|mail", "信箱 出錯，已經停止", "插件發生錯誤，已經試了 5 次"), Assert.Single(_toasts.Visible));
        Update(PluginCondition.Stopped, "插件發生錯誤，已經試了 5 次");
        Assert.Equal(2, _toasts.ShownCount);
    }

    // 斷線到一半變成要使用者處理的狀態，不能之後又跳「已經 10 分鐘連不上」蓋掉它
    [Theory]
    [InlineData(PluginCondition.SignInNeeded, "信箱 需要重新登入")]
    [InlineData(PluginCondition.Stopped, "信箱 出錯，已經停止")]
    public void ProblemDuringADisconnection_ReplacesTheDisconnectAlert(PluginCondition problem, string title)
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(5));
        Update(problem, "原因");

        Advance(TimeSpan.FromHours(1));

        Assert.Equal(new Toast("status|mail", title, "原因"), Assert.Single(_toasts.Visible));
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void RetryingWhileUnreachable_DoesNotRestartThe10Minutes()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(4));
        Update(PluginCondition.Connecting);
        Advance(TimeSpan.FromMinutes(1));
        Update(PluginCondition.Unreachable, "連不到主機");

        Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, _toasts.ShownCount);
        Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void RetryingAtThe10MinuteMark_StillShowsTheReason()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Update(PluginCondition.Connecting);

        Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new Toast("status|mail", "信箱 已經 10 分鐘連不上", "連不到主機"), Assert.Single(_toasts.Visible));
    }

    [Fact]
    public void Disabling_EndsTheDisconnection()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(5));
        Update(PluginCondition.Disabled);
        Update(PluginCondition.Connecting);

        Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, _toasts.ShownCount);
    }

    // 例如使用者重新輸入密碼之後連上了，「需要重新登入」不能還留在通知中心
    [Fact]
    public void Recovering_WithdrawsTheAlert()
    {
        Update(PluginCondition.SignInNeeded, "帳號或密碼錯誤");
        Update(PluginCondition.Connecting);
        Assert.Single(_toasts.Visible);

        Update(PluginCondition.Ok);
        Assert.Empty(_toasts.Visible);

        Update(PluginCondition.Unreachable, "連不到主機");
        Advance(TimeSpan.FromMinutes(10));
        Assert.Single(_toasts.Visible);

        Update(PluginCondition.Disabled);
        Assert.Empty(_toasts.Visible);

        // 沒有跳過就不用收
        var calls = _toasts.Calls.Count;
        Update(PluginCondition.Ok);
        Update(PluginCondition.Disabled);
        Assert.Equal(calls, _toasts.Calls.Count);
    }

    [Fact]
    public void AfterDispose_NothingIsShown()
    {
        Update(PluginCondition.Unreachable, "連不到主機");
        _alerts.Dispose();

        Advance(TimeSpan.FromHours(1));
        Update(PluginCondition.SignInNeeded, "帳號或密碼錯誤");

        Assert.Equal(0, _toasts.ShownCount);
    }

    private void Update(PluginCondition condition, string? reason = null) => _alerts.Update("mail", MailPlugin, new PluginState(condition, reason));

    private void Advance(TimeSpan length) => _time.Advance(length);
}
