using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using DeskKit.Core.SignIn;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 保管用瀏覽器登入拿到的東西。長期的登入資料只有主程式拿得到，存在密碼庫。插件拿到的是用它換來的通行碼，大約一小時失效，
/// 執行中快失效時換新的再交一次。
/// </summary>
/// <remarks>換來的通行碼只放在記憶體。log 和例外訊息都沒有通行碼、登入資料和帳號。可以從多個執行緒呼叫。</remarks>
internal sealed class SignIns(ConnectionSecrets secrets, FileLog log, TimeProvider time, Func<SignInService, BrowserSignIn> create)
{
    private const string NeedsSignIn = "登入失效了";
    private const string Renewing = "登入的通行碼過期了，正在換新的";
    private const string Unreachable = "連不到登入的網站，請確認網路";
    private const int MaxReason = 300;

    // 換新之後，以前的登入資料還認得幾個。使用者登入後先測試再儲存，存的會是換新之前的
    private const int KnownLogins = 4;

    private static readonly TimeSpan RenewAhead = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    // 拿到這麼久的通行碼被拒絕，先換一份再試，還是不行才請使用者重新登入
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    /// <summary>
    /// 登入的網站說過這份登入資料不能用了。只記在記憶體，不刪掉存著的：使用者在網站上恢復之後，重新啟動插件就好。
    /// </summary>
    public bool IsExpired(string login) => _sessions.TryGetValue(login, out var session) && session.IsExpired;

    /// <summary>請使用者在瀏覽器登入。</summary>
    /// <returns>長期的登入資料，當成那個欄位的密碼存起來。</returns>
    /// <exception cref="InvalidOperationException">沒有登入成功，訊息可以直接給使用者看。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    public async Task<string> SignInAsync(PluginEntry entry, SettingField field, IReadOnlyDictionary<string, string> values, Action<Uri> openBrowser, CancellationToken ct)
    {
        if (ServiceOf(field, values) is not { } service)
        {
            var label = entry.Fields.FirstOrDefault(f => f.Key == field.SignIn!.ClientIdKey)?.Label ?? "程式編號";
            throw new InvalidOperationException($"請先填「{label}」");
        }

        try
        {
            using var signIn = create(service);
            var account = field.SignIn!.AccountKey is { } key ? values.GetValueOrDefault(key)?.Trim() : null;
            var tokens = await signIn.SignInAsync(openBrowser, string.IsNullOrEmpty(account) ? null : account, ct).ConfigureAwait(false);
            if (tokens.RefreshToken is not { } login) throw new InvalidOperationException("登入的網站沒有給可以長期使用的登入資料");

            _sessions[login] = new Session(login) { Tokens = tokens, ObtainedAt = time.GetUtcNow() };
            return login;
        }
        catch (SignInException ex)
        {
            log.Write(entry.LogSource, ex);
            throw new InvalidOperationException(ex.Failure switch
            {
                SignInFailure.Declined => "沒有同意登入",
                SignInFailure.TimedOut => "沒有完成登入，請再按一次",
                SignInFailure.Network => Unreachable,
                _ => $"登入的網站不接受：{DisplayText.Clean(ex.Description ?? ex.Code ?? "沒有說明原因", MaxReason)}",
            }, ex);
        }
        catch (ArgumentException ex)
        {
            // 插件寫的網址不是 https
            log.Write(entry.LogSource, ex);
            throw new InvalidOperationException(PluginCall.Crashed, ex);
        }
    }

    /// <summary>把登入資料換成插件可以用的通行碼，其他的密碼不變。</summary>
    /// <param name="given">欄位的 key 和密碼，可能還沒存。</param>
    /// <exception cref="PluginUnreachableException">連不到登入的網站，等一下再試就好。</exception>
    /// <exception cref="PluginSignInException">登入資料不能用了，要使用者重新登入。</exception>
    public async Task<IReadOnlyDictionary<string, string>> ExchangeAsync(
        PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> given, CancellationToken ct) =>
        (await ExchangeAllAsync(entry, values, given, ct).ConfigureAwait(false)).Ready;

    /// <summary>執行插件，通行碼快失效時換新的。</summary>
    /// <param name="context">這一次執行的 context，裡面還是長期的登入資料。</param>
    public async Task RunAsync(PluginEntry entry, IReadOnlyDictionary<string, string> values, PluginContext context, CancellationToken ct)
    {
        if (context.Secrets is not { } latest || FieldsOf(entry, values).Count == 0)
        {
            await entry.Plugin.RunAsync(context, ct).ConfigureAwait(false);
            return;
        }

        var (ready, logins, expiresAt) = await ExchangeAllAsync(entry, values, latest.Current, ct).ConfigureAwait(false);
        latest.Replace(ready);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewing = KeepFreshAsync();
        var running = entry.Plugin.RunAsync(context, stop.Token);
        var first = await Task.WhenAny(running, renewing).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        if (first == renewing)
        {
            // 換不到新的。先等插件停下來，再把原因丟出去，主程式才不會同時有兩次在執行
            await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await renewing.ConfigureAwait(false);
        }

        await renewing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            await running.ConfigureAwait(false);
        }
        catch (PluginSignInException ex) when (ForgetOldTokens(logins.Values))
        {
            // 電腦睡醒時，插件可能比換新的早一步，拿過期的去登入
            throw new PluginUnreachableException(Renewing, ex);
        }

        async Task KeepFreshAsync()
        {
            while (true)
            {
                // 有的服務給的時間很短，至少等一下，才不會一直換
                var wait = expiresAt - RenewAhead - time.GetUtcNow();
                await Task.Delay(wait > RetryAfter ? wait : RetryAfter, time, stop.Token).ConfigureAwait(false);
                try
                {
                    // 每次都用上一次換到的登入資料，有的服務換過之後舊的就不能用了
                    (ready, logins, expiresAt) = await ExchangeAllAsync(entry, values, logins, stop.Token).ConfigureAwait(false);
                    latest.Replace(ready);
                }
                catch (PluginUnreachableException) when (time.GetUtcNow() < expiresAt)
                {
                    // 現在的還能用，等一下再試
                }
            }
        }
    }

    // 有丟掉的話是 true，下次執行會換新的
    private bool ForgetOldTokens(IEnumerable<string> logins)
    {
        var hasForgotten = false;
        foreach (var login in logins)
        {
            if (!_sessions.TryGetValue(login, out var session) || session.Tokens is null || time.GetUtcNow() - session.ObtainedAt < FreshFor) continue;
            session.Tokens = null;
            hasForgotten = true;
        }

        return hasForgotten;
    }

    private static List<SettingField> FieldsOf(PluginEntry entry, IReadOnlyDictionary<string, string> values) =>
        [.. entry.PluginFields.Where(f => f is { Kind: FieldKind.Secret, SignIn: not null } && f.IsVisible(values))];

    private static SignInService? ServiceOf(SettingField field, IReadOnlyDictionary<string, string> values) =>
        values.GetValueOrDefault(field.SignIn!.ClientIdKey)?.Trim() is { Length: > 0 } client
            ? new SignInService(field.SignIn.AuthorizeAddress, field.SignIn.TokenAddress, client, field.SignIn.Scopes)
            : null;

    // Ready 是給插件的，Logins 是下次要拿來換的。好幾個欄位都要登入時，最早失效的那一個決定什麼時候要換
    private async Task<(IReadOnlyDictionary<string, string> Ready, IReadOnlyDictionary<string, string> Logins, DateTimeOffset ExpiresAt)> ExchangeAllAsync(
        PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> given, CancellationToken ct)
    {
        var (ready, logins, expiresAt) = (new Dictionary<string, string>(given), new Dictionary<string, string>(given), DateTimeOffset.MaxValue);
        foreach (var field in FieldsOf(entry, values))
        {
            if (!given.TryGetValue(field.Key, out var login)) continue;
            var tokens = await TokensOfAsync(entry, field, values, login, ct).ConfigureAwait(false);
            ready[field.Key] = tokens.AccessToken;
            logins[field.Key] = tokens.RefreshToken ?? login;
            if (tokens.ExpiresAt < expiresAt) expiresAt = tokens.ExpiresAt;
        }

        return (ready, logins, expiresAt);
    }

    private async Task<SignInTokens> TokensOfAsync(
        PluginEntry entry, SettingField field, IReadOnlyDictionary<string, string> values, string login, CancellationToken ct)
    {
        var session = _sessions.GetOrAdd(login, known => new Session(known));

        // 執行中的插件和使用者按的「測試連線」可能同時要，只換一次
        await session.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.Tokens is not { } tokens || tokens.ExpiresAt - RenewAhead <= time.GetUtcNow())
            {
                if (ServiceOf(field, values) is not { } service) throw new PluginSignInException(NeedsSignIn);
                using var signIn = create(service);
                tokens = session.Tokens = await signIn.RenewAsync(session.Login, ct).ConfigureAwait(false);
                session.ObtainedAt = time.GetUtcNow();
                session.IsExpired = false;
                if (tokens.RefreshToken is { } renewed && renewed != session.Login) Remember(session, renewed);
            }

            SaveIfOurs(entry, field, values, session);
            return tokens;
        }
        catch (SignInException ex)
        {
            if (ex.Failure != SignInFailure.Network) session.IsExpired = true;
            throw ex.Failure == SignInFailure.Network ? new PluginUnreachableException(Unreachable, ex) : new PluginSignInException(NeedsSignIn, ex);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private void Remember(Session session, string renewed)
    {
        session.Login = renewed;
        session.Known.Enqueue(renewed);
        _sessions[renewed] = session;
        while (session.Known.Count > KnownLogins) _sessions.TryRemove(session.Known.Dequeue(), out _);
    }

    // 存著的是同一次登入比較舊的那一份才換掉。使用者可能正在測試另一個帳號，或已經刪掉這組連線
    private void SaveIfOurs(PluginEntry entry, SettingField field, IReadOnlyDictionary<string, string> values, Session session)
    {
        if (entry.ReadSecret(field.Key, values) is not { } stored || stored == session.Login) return;
        if (!_sessions.TryGetValue(stored, out var owner) || owner != session || entry.SecretName(field.Key, values) is not { } name) return;
        if (secrets.Write(entry, new Dictionary<string, string> { [field.Key] = session.Login }, new Dictionary<string, string> { [field.Key] = name }) is { } problem)
            log.Write(entry.LogSource, $"換新的登入資料沒有存起來。{problem}");
    }

    // 一次登入。換新之後登入資料會變，還是同一次
    [SuppressMessage("Design", "CA1001", Justification = "沒有用到 SemaphoreSlim 的 AvailableWaitHandle，不用 Dispose")]
    private sealed class Session
    {
        public Session(string login)
        {
            Login = login;
            Known.Enqueue(login);
        }

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public Queue<string> Known { get; } = [];

        public string Login { get; set; }

        public SignInTokens? Tokens { get; set; }

        public DateTimeOffset ObtainedAt { get; set; }

        // 畫面執行緒會讀
        public volatile bool IsExpired;
    }
}
