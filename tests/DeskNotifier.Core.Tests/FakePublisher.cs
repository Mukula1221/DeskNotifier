using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

/// <summary>假的上傳：記下被叫了什麼、收到什麼，不碰 git 和 gh。</summary>
/// <param name="log">每次被叫就記一行。傳假 shell 的指令清單進來，就看得出和其他指令的先後。</param>
internal sealed class FakePublisher(List<string>? log = null) : IReleasePublisher
{
    public const string Prefix = "publisher: ";

    public List<string> Calls { get; } = log ?? [];

    public string Commit { get; set; } = "2222222222222222222222222222222222222222";

    public InvalidOperationException? SignInFailure { get; set; }

    public InvalidOperationException? PushedFailure { get; set; }

    public HostUpload? Host { get; private set; }

    public PluginUpload? Plugins { get; private set; }

    public void CheckSignedIn()
    {
        Calls.Add($"{Prefix}CheckSignedIn");
        if (SignInFailure is not null) throw SignInFailure;
    }

    public string PushedCommit(string repo)
    {
        Calls.Add($"{Prefix}PushedCommit {repo}");
        if (PushedFailure is not null) throw PushedFailure;
        return Commit;
    }

    public Task PublishHostAsync(HostUpload upload)
    {
        Calls.Add($"{Prefix}PublishHost");
        Host = upload;
        return Task.CompletedTask;
    }

    public Task PublishPluginsAsync(PluginUpload upload)
    {
        Calls.Add($"{Prefix}PublishPlugins");
        Plugins = upload;
        return Task.CompletedTask;
    }
}
