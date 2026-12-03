namespace DeskNotifier.Probe.Mattermost;

public sealed record MattermostSettings(Uri Address, string Account, string Password)
{
    // record 預設的 ToString 會印出密碼
    public override string ToString() => nameof(MattermostSettings);
}

public sealed record MattermostUser(string Id, string Roles);

public sealed class MattermostSignInException(string message) : Exception(message);

public interface IMattermostClient : IAsyncDisposable
{
    Task<Uri> FindServerAsync(Uri address, CancellationToken ct);
    Task<MattermostUser> SignInAsync(string account, string password, CancellationToken ct);
    Task<bool> CanCreateAccessTokenAsync(MattermostUser user, CancellationToken ct);
    Task<string> GetStatusAsync(CancellationToken ct);
    Task<int> GetUnreadCountAsync(string channelId, CancellationToken ct);
    IAsyncEnumerable<string> ListenAsync(CancellationToken ct);
    Task SignOutAsync(CancellationToken ct);
}
