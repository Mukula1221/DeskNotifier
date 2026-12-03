namespace DeskNotifier.Probe;

public sealed record WaitOptions(TimeSpan PollInterval, TimeSpan Timeout);
