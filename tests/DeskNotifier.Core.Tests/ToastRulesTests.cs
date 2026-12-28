using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

public sealed class ToastRulesTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    // 2026-12-08 是星期二，2026-12-12 是星期六
    private static DateTimeOffset Tuesday(int hour) => new(2026, 12, 8, hour, 0, 0, Taipei);

    private static DateTimeOffset Saturday(int hour) => new(2026, 12, 12, hour, 0, 0, Taipei);

    private static readonly ToastRules Quiet = new() { QuietOutsideWorkHours = true };

    [Fact]
    public void None_AllowsEverything()
    {
        Assert.True(ToastRules.None.Allows("陳大華", "本週電子報", Saturday(23)));
    }

    [Fact]
    public void MutedWord_InBody_Blocks()
    {
        var rules = new ToastRules { MutedWords = ["電子報"] };

        Assert.False(rules.Allows("陳大華", "本週電子報", Tuesday(10)));
        Assert.True(rules.Allows("陳大華", "明天開會", Tuesday(10)));
    }

    [Fact]
    public void MutedWord_IgnoresCase()
    {
        var rules = new ToastRules { MutedWords = ["newsletter"] };

        Assert.False(rules.Allows("Weekly NewsLetter", "", Tuesday(10)));
    }

    [Fact]
    public void OnlyWithWords_NoMatch_Blocks()
    {
        var rules = new ToastRules { OnlyWithWords = ["緊急", "當機"] };

        Assert.False(rules.Allows("陳大華", "明天開會", Tuesday(10)));
    }

    [Fact]
    public void OnlyWithWords_MatchInTitle_Allows()
    {
        var rules = new ToastRules { OnlyWithWords = ["緊急", "當機"] };

        Assert.True(rules.Allows("【緊急】主機", "請看一下", Tuesday(10)));
    }

    [Fact]
    public void QuietHours_Evening_Blocks()
    {
        Assert.True(Quiet.Allows("陳大華", "明天開會", Tuesday(9)));
        Assert.True(Quiet.Allows("陳大華", "明天開會", Tuesday(17)));
        Assert.False(Quiet.Allows("陳大華", "明天開會", Tuesday(18)));
        Assert.False(Quiet.Allows("陳大華", "明天開會", Tuesday(8)));
    }

    [Fact]
    public void QuietHours_Weekend_Blocks()
    {
        Assert.False(Quiet.Allows("陳大華", "明天開會", Saturday(11)));
    }

    [Fact]
    public void QuietHours_Off_AllowsEvening()
    {
        Assert.True(ToastRules.None.Allows("陳大華", "明天開會", Tuesday(20)));
    }

    [Fact]
    public void QuietHours_Overnight_22To6()
    {
        var rules = Quiet with { WorkStartHour = 22, WorkEndHour = 6 };

        // 從 22 點整算到 5 點 59 分
        Assert.False(rules.Allows("陳大華", "交班", Tuesday(21)));
        Assert.True(rules.Allows("陳大華", "交班", Tuesday(22)));
        Assert.True(rules.Allows("陳大華", "交班", Tuesday(5)));
        Assert.False(rules.Allows("陳大華", "交班", Tuesday(6)));
        Assert.False(rules.Allows("陳大華", "交班", Tuesday(12)));
    }

    [Fact]
    public void QuietHours_SameStartAndEnd_AllDayOnWeekdays()
    {
        var rules = Quiet with { WorkStartHour = 9, WorkEndHour = 9 };

        Assert.True(rules.Allows("陳大華", "明天開會", Tuesday(3)));
        Assert.False(rules.Allows("陳大華", "明天開會", Saturday(11)));
    }

    [Theory]
    [InlineData(-1, 18)]
    [InlineData(9, 25)]
    public void QuietHours_BrokenHours_TreatedAsAllDay(int start, int end)
    {
        var rules = Quiet with { WorkStartHour = start, WorkEndHour = end };

        Assert.True(rules.Allows("陳大華", "明天開會", Tuesday(3)));
    }

    [Fact]
    public void AlwaysFrom_BeatsQuietHoursAndMutedWords()
    {
        var rules = Quiet with { AlwaysFrom = ["王小明"], MutedWords = ["電子報"], OnlyWithWords = ["緊急"] };

        Assert.True(rules.Allows("王小明 私訊你", "電子報有錯字", Saturday(11)));
    }

    [Fact]
    public void AlwaysFrom_OnlyChecksTitle()
    {
        var rules = Quiet with { AlwaysFrom = ["王小明"] };

        Assert.False(rules.Allows("陳大華", "王小明說明天開會", Saturday(11)));
    }

    [Fact]
    public void Words_SplitsAndCleans()
    {
        Assert.Equal(["緊急", "當機", "故障", "Build"], ToastRules.Words(" 緊急、當機,  緊急 ;\n故障；Build，build"));
    }

    [Fact]
    public void Words_Empty_IsEmpty()
    {
        Assert.Empty(ToastRules.Words(" 、 ,\n"));
    }

    [Fact]
    public void Words_LimitsCountAndLength()
    {
        var words = ToastRules.Words(string.Join('、', Enumerable.Range(1, 60).Select(i => $"詞{i}")) + "、" + new string('長', 80));

        Assert.Equal(ToastRules.MaxWords, words.Count);
        Assert.Equal("詞50", words[^1]);
        Assert.Equal(ToastRules.MaxWordLength, ToastRules.Words(new string('長', 80)).Single().Length);
    }

    [Fact]
    public void Allows_NullWordsFromABrokenFile_AreIgnored()
    {
        var rules = new ToastRules { MutedWords = [null!, ""], OnlyWithWords = [null!], AlwaysFrom = [null!] };

        Assert.True(rules.Allows("陳大華", "明天開會", Tuesday(10)));
    }
}
