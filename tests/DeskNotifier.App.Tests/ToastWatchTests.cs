using DeskKit.Core.Toasts;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

public sealed class ToastWatchTests
{
    private static readonly Toast Toast = new("item|demo|1", "標題", "內文");

    private readonly FakeToastService _toasts = new();
    private readonly List<(ToastCall Call, Exception? Error)> _reports = [];

    // 真的 ToastService 在畫面執行緒上照順序執行，排在後面的 Post 會在那一次呼叫做完之後才執行。測試直接執行，順序一樣
    private ToastWatch Watch(bool isAvailable = true) =>
        new(_toasts, isAvailable, afterQueued: action => action(), report: (call, error) => _reports.Add((call, error)));

    [Fact]
    public void ToastThatShows_IsReportedAsWorking()
    {
        var watch = Watch();

        watch.Show(Toast);
        watch.Withdraw(Toast.Id);

        Assert.Equal([(ToastCall.Show, (Exception?)null), (ToastCall.Withdraw, null)], _reports);
        Assert.Equal(["show item|demo|1", "withdraw item|demo|1"], _toasts.Calls);
    }

    [Fact]
    public void Failure_IsReportedForTheCallThatFailed()
    {
        var watch = Watch();
        var error = new InvalidOperationException("收不回來");
        _toasts.BeforeCall = call =>
        {
            // ToastService 失敗時在那一次呼叫裡觸發 Failed
            if (call.StartsWith("withdraw", StringComparison.Ordinal)) watch.OnFailed(error);
        };

        watch.Show(Toast);
        watch.Withdraw(Toast.Id);
        watch.Show(Toast);

        Assert.Equal([(ToastCall.Show, null), (ToastCall.Withdraw, error), (ToastCall.Show, (Exception?)null)], _reports);
    }

    // 不能用的時候 ToastService 什麼都不做，不能當成跳出來了
    [Fact]
    public void UnavailableToasts_AreNeverReportedAsWorking()
    {
        var watch = Watch(isAvailable: false);

        watch.Show(Toast);
        watch.Withdraw(Toast.Id);

        Assert.Empty(_reports);
    }

    [Fact]
    public void Clicks_AreForwarded()
    {
        var watch = Watch();
        var clicked = new List<string>();
        watch.Clicked += clicked.Add;

        _toasts.Click(Toast.Id);

        Assert.Equal([Toast.Id], clicked);
    }

    [Fact]
    public void ButtonClicks_AreForwarded()
    {
        var watch = Watch();
        var pressed = new List<(string, string)>();
        Action<string, string> handler = (id, button) => pressed.Add((id, button));
        watch.ButtonClicked += handler;

        _toasts.ClickButton(Toast.Id, "read");
        watch.ButtonClicked -= handler;
        _toasts.ClickButton(Toast.Id, "open");

        Assert.Equal([(Toast.Id, "read")], pressed);
    }
}
