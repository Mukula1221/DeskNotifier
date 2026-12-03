namespace DeskNotifier.Probe.Tests;

public class ProbeReportTests
{
    [Fact]
    public void Render_HidesSensitiveValues_IgnoringCase()
    {
        var report = new ProbeReport();
        report.Hide("mail.example.com");
        report.Add("信箱登入", CheckOutcome.Failed, "No such host: MAIL.example.com:993");

        Assert.Equal("[失敗] 信箱登入：No such host: <已遮蔽>:993", report.Render().Trim());
    }

    [Fact]
    public void Render_HidesLongerValueFirst()
    {
        var report = new ProbeReport();
        report.Hide("amy");
        report.Hide("amy@example.com");
        report.Add("x", CheckOutcome.Info, "amy@example.com");

        Assert.Equal("[資訊] x：<已遮蔽>", report.Render().Trim());
    }

    [Fact]
    public void Hide_IgnoresEmptyValue()
    {
        var report = new ProbeReport();
        report.Hide("");
        report.Add("x", CheckOutcome.Passed, "ok");

        Assert.Equal("[通過] x：ok", report.Render().Trim());
    }

    [Fact]
    public void AllPassed_IsFalse_OnlyWhenSomethingFailed()
    {
        var report = new ProbeReport();
        report.Add("a", CheckOutcome.Passed, "");
        report.Add("b", CheckOutcome.Info, "");
        Assert.True(report.AllPassed);

        report.Add("c", CheckOutcome.Failed, "");
        Assert.False(report.AllPassed);
    }
}
