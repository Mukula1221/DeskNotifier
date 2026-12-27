using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.App.Tests;

public sealed class MacFocusTests
{
    private readonly FakeTimeProvider _time = new();
    private int _givenBack;
    private bool _hasWindow;

    // Avalonia 啟動完會把程式切到最前面，使用者可能正在別的程式打字
    [Fact]
    public void StartingInTheBackground_GivesTheFocusBack()
    {
        var focus = Create();
        _time.Advance(TimeSpan.FromSeconds(1));

        focus.OnActivated();

        Assert.Equal(1, _givenBack);
    }

    [Fact]
    public void StartingWithAWindow_KeepsTheFocus()
    {
        var focus = Create();
        _hasWindow = true;

        focus.OnActivated();

        Assert.Equal(0, _givenBack);
    }

    // 之後切到最前面的是使用者，例如點了通知，視窗接著就會打開
    [Fact]
    public void LaterOn_TheUserDecides()
    {
        var focus = Create();
        focus.OnActivated();
        focus.OnActivated();
        Assert.Equal(1, _givenBack);

        // 啟動時 macOS 沒有讓程式切到最前面，隔了很久使用者才點通知
        var later = Create();
        _time.Advance(TimeSpan.FromSeconds(6));
        later.OnActivated();
        Assert.Equal(1, _givenBack);
    }

    private MacFocus Create() => new(() => _hasWindow, () => _givenBack++, _time);
}
