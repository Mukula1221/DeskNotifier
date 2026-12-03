namespace DeskNotifier.Probe.Tests;

internal sealed class FakePrompt : IPrompt
{
    public string Ask(string label) => "";
    public string AskSecret(string label) => "";
    public void Say(string message) { }
}
