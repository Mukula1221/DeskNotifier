namespace DeskNotifier.Probe.Tests;

public class QuestionsTests
{
    [Theory]
    [InlineData("y", true)]
    [InlineData("YES", true)]
    [InlineData("ｙ", true)]
    [InlineData("是", true)]
    [InlineData("n", false)]
    [InlineData("No", false)]
    public void YesNo_UnderstandsCommonAnswers(string answer, bool expected) =>
        Assert.Equal(expected, new Questions(new ScriptedPrompt(answer)).YesNo("要測信箱嗎？"));

    [Fact]
    public void YesNo_AsksAgain_WhenTheAnswerIsUnclear()
    {
        var prompt = new ScriptedPrompt("", "yy", "y");

        Assert.True(new Questions(prompt).YesNo("要測信箱嗎？"));
        Assert.Equal(0, prompt.AnswersLeft);
    }

    [Fact]
    public void SignIn_AsksAgain_WhenAccountOrPasswordIsEmpty()
    {
        var prompt = new ScriptedPrompt("", "amy", "", "pw");

        Assert.Equal(("amy", "pw"), new Questions(prompt).SignIn());
    }

    [Fact]
    public void UntilValid_AsksAgain_WhenTheAddressMakesNoSense()
    {
        var prompt = new ScriptedPrompt("not a host", "mail.example.com");

        Assert.Equal("mail.example.com", new Questions(prompt).UntilValid("信箱", InputAddress.MailHost));
    }

    private sealed class ScriptedPrompt(params string[] answers) : IPrompt
    {
        private readonly Queue<string> _answers = new(answers);

        public int AnswersLeft => _answers.Count;

        public string Ask(string label) => _answers.Dequeue();
        public string AskSecret(string label) => _answers.Dequeue();
        public void Say(string message) { }
    }
}
