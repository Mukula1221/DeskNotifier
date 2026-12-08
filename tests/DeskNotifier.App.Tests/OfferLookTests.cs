using DeskNotifier.App.ViewModels;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.Tests;

public sealed class OfferLookTests
{
    private const string Offline = "連不到 GitHub，請確認網路";
    private const string Tampered = "下載的插件檔不完整或被改過，沒有使用";
    private const string LoadProblem = "插件建立時出錯";

    private static readonly IndexedPlugin Latest = new(
        "demo", "示範插件", "送假的通知", null, null, new Version(0, 2, 0), new Version(0, 1, 0), "修正私訊有時候不跳通知",
        "demo-0.2.0.dnplugin", 100, new string('a', 64));

    // 設計第 8.3 節的表：已安裝的插件有新版
    [Theory]
    [InlineData(OfferState.Available, null, null, "有新版 0.2.0，現在是 0.1.0", "修正私訊有時候不跳通知", "更新", true, null)]
    [InlineData(OfferState.NeedsNewerHost, null, null, "有新版 0.2.0，需要更新主程式才能安裝", null, null, false, null)]
    [InlineData(OfferState.Waiting, null, null, "等待中…", null, "更新", false, "正在更新")]
    [InlineData(OfferState.Downloading, null, 40, "下載中… 40%", null, "更新", false, "正在更新")]
    [InlineData(OfferState.Installing, null, null, "安裝中…", null, "更新", false, "正在更新")]
    [InlineData(OfferState.Failed, Tampered, null, "更新沒有完成：下載的插件檔不完整或被改過，沒有使用。之後會自動再試", null, "再試一次", true, null)]
    [InlineData(OfferState.Failed, Offline, null, "更新沒有完成：連不到 GitHub，請確認網路。之後會自動再試", null, "再試一次", true, null)]
    [InlineData(OfferState.StoppedRetrying, Tampered, null, "上次更新沒有完成：下載的插件檔不完整或被改過，沒有使用", null, "再試一次", true, null)]
    [InlineData(OfferState.LoadFailed, LoadProblem, null, "0.2.0 裝不上去：插件建立時出錯", null, "再試一次", true, null)]
    public void Update_ShowsTheTextAndButtonOfEachState(
        OfferState state, string? problem, int? percent, string text, string? notes, string? button, bool canPress, string? tip)
    {
        var look = OfferLook.Of(new PluginOffer(Latest, JobKind.Update, new Version(0, 1, 0), state, problem, percent));

        Assert.Equal(text, look.Text);
        Assert.Equal(notes, look.Notes);
        Assert.Equal(button, look.ButtonText);
        Assert.Equal(canPress, look.CanPress);
        Assert.Equal(tip, look.ButtonTip);
    }

    // 設計第 8.4 節的表：可以安裝的插件
    [Theory]
    [InlineData(OfferState.Available, null, null, null, "安裝", true, null, false)]
    [InlineData(OfferState.NeedsNewerHost, null, null, "需要更新主程式才能安裝這個插件", null, false, null, false)]
    [InlineData(OfferState.Waiting, null, null, "等待中…", "安裝", false, "正在安裝", false)]
    [InlineData(OfferState.Downloading, null, 40, "下載中… 40%", "安裝", false, "正在安裝", false)]
    [InlineData(OfferState.Installing, null, null, "安裝中…", "安裝", false, "正在安裝", false)]
    [InlineData(OfferState.Failed, Offline, null, "安裝沒有完成：連不到 GitHub，請確認網路。之後會自動再試", "再試一次", true, null, true)]
    [InlineData(OfferState.StoppedRetrying, Tampered, null, "上次安裝沒有完成：下載的插件檔不完整或被改過，沒有使用", "再試一次", true, null, true)]
    [InlineData(OfferState.LoadFailed, LoadProblem, null, "0.2.0 裝不上去：插件建立時出錯", null, false, null, true)]
    public void Install_ShowsTheTextAndButtonOfEachState(
        OfferState state, string? problem, int? percent, string? text, string? button, bool canPress, string? tip, bool isProblem)
    {
        var look = OfferLook.Of(new PluginOffer(Latest, JobKind.Install, null, state, problem, percent));

        Assert.Equal(text, look.Text);
        Assert.Null(look.Notes);
        Assert.Equal(button, look.ButtonText);
        Assert.Equal(canPress, look.CanPress);
        Assert.Equal(tip, look.ButtonTip);
        Assert.Equal(isProblem, look.IsProblem);
    }

    [Fact]
    public void Update_WithoutNotes_HasNoSecondLine()
    {
        var look = OfferLook.Of(new PluginOffer(Latest with { Notes = null }, JobKind.Update, new Version(0, 1, 0), OfferState.Available, null, null));

        Assert.Null(look.Notes);
    }

    // 排了比較舊的版本、還沒重新啟動的，不知道現在用哪一版
    [Fact]
    public void Update_WithoutCurrentVersion_OnlySaysTheNewOne()
    {
        var look = OfferLook.Of(new PluginOffer(Latest, JobKind.Update, null, OfferState.Available, null, null));

        Assert.Equal("有新版 0.2.0", look.Text);
    }

    // 剛開始下載還沒收到任何資料
    [Fact]
    public void Downloading_WithoutProgressYet_ShowsZero()
    {
        var look = OfferLook.Of(new PluginOffer(Latest, JobKind.Update, new Version(0, 1, 0), OfferState.Downloading, null, null));

        Assert.Equal("下載中… 0%", look.Text);
    }
}
