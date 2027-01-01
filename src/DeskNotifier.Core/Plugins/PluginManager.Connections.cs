using DeskKit.Core.Text;
using DeskKit.Forms;

namespace DeskNotifier.Core.Plugins;

// 連線設定畫面用的操作：啟用停用、不跳通知、儲存、測試連線、載入選項、新增和刪除連線
public sealed partial class PluginManager
{
    /// <summary>
    /// 啟用或停用一組連線，存進設定檔。停用會保留設定和密碼。
    /// 啟用時，沒有在執行或執行失敗停下來的（需要重新登入、出錯已停止）會重新啟動；正在執行的不動。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="isEnabled">要不要啟用。</param>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有變。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task SetEnabledAsync(string connectionId, bool isEnabled)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var entry = Find(connectionId);
            Store(entry, c => c with { IsEnabled = isEnabled });

            if (!isEnabled)
            {
                await StopAsync(entry).ConfigureAwait(false);
                entry.Sync.Clear();
            }
            else if (entry.State.Condition is PluginCondition.Disabled or PluginCondition.SignInNeeded or PluginCondition.Stopped)
            {
                await StopAsync(entry).ConfigureAwait(false);
                StartAll([entry]);
            }
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>設定一組連線跳不跳系統通知，存進設定檔，馬上生效。插件不用重新開始。</summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="isMuted">true 是不跳。</param>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有變。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task SetToastsMutedAsync(string connectionId, bool isMuted)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        // 和儲存表單排隊，不然儲存拿到的是改之前的那一份，存回去就蓋掉了
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            Store(Find(connectionId), c => c with { MuteToasts = isMuted });
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 檢查並存好一組連線的設定。先存密碼，再存設定，最後刪掉舊伺服器或舊帳號的密碼。
    /// 正在執行的會用新的設定重新開始。換了伺服器或帳號的話，從現在開始算：忘掉 checkpoint 和收過的通知。
    /// 欄位都沒改、也沒輸入密碼，只改了 <paramref name="displayName"/> 的話，只存名稱：不檢查欄位，也不重新開始。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="values">畫面上的值，不含密碼。沒有給的欄位用預設值，插件沒有的欄位不存。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的沿用存過的，看不到的欄位不存。</param>
    /// <param name="displayName">
    /// 使用者取的名稱，整理過再存，最長 50 字。null 代表不改。空字串、只有空白、整理完是空的，或跟插件自己的名稱一樣，都代表恢復成插件自己的名稱。
    /// </param>
    /// <returns>
    /// 空的清單代表存好了。有問題的話照欄位列出，什麼都沒有變。
    /// 存檔失敗也回傳問題，<see cref="FieldProblem.FieldKey"/> 是空字串，這時候設定還是舊的。
    /// </returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<IReadOnlyList<FieldProblem>> SaveAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return await SaveLockedAsync(Find(connectionId), values, secrets, displayName).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>用畫面上還沒存的值測試連線，什麼都不存。最多等 30 秒，插件不理會取消也一樣。</summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的用存過的，換了伺服器或帳號就沒有。</param>
    /// <param name="ct">使用者離開畫面時取消。</param>
    /// <returns>成功是 null，失敗是給使用者看的原因。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<string?> TestAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        var call = PrepareCall(connectionId, values, secrets, skip: _ => false);
        if (call.Problem is not null) return call.Problem;

        var (_, failure) = await PluginCall.RunAsync<bool>(
            async cancelled =>
            {
                await call.Entry.Plugin.TestConnectionAsync(await ReadyAsync(call, cancelled).ConfigureAwait(false), cancelled).ConfigureAwait(false);
                return true;
            },
            _time, _log, call.Entry.LogSource, ct).ConfigureAwait(false);
        return failure;
    }

    /// <summary>
    /// 用畫面上還沒存的值，向插件要 <see cref="SettingField.LoadsChoices"/> 欄位的選項，名稱整理過。最多等 30 秒。
    /// 結果會記住，存檔時用來存選到的選項名稱。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="fieldKey">哪一個欄位。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的用存過的，換了伺服器或帳號就沒有。</param>
    /// <param name="ct">使用者離開畫面時取消。</param>
    /// <returns>選項，順序照插件給的。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線，或 <paramref name="fieldKey"/> 不是要載入選項的欄位。</exception>
    /// <exception cref="InvalidOperationException">
    /// 載入失敗，或插件已經排定移除。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(
        string connectionId, string fieldKey, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        var field = Find(connectionId).PluginFields.FirstOrDefault(f => f.Key == fieldKey && f.LoadsChoices);
        if (field is null) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        // 要載入選項的欄位還沒選是正常的
        var call = PrepareCall(connectionId, values, secrets, skip: f => f.LoadsChoices);
        if (call.Problem is not null) throw new InvalidOperationException(call.Problem);

        var entry = call.Entry;
        var (loaded, failure) = await PluginCall.RunAsync(
            async cancelled => await entry.Plugin.LoadChoicesAsync(fieldKey, await ReadyAsync(call, cancelled).ConfigureAwait(false), cancelled).ConfigureAwait(false), _time, _log, entry.LogSource, ct).ConfigureAwait(false);
        if (failure is not null) throw new InvalidOperationException(failure);

        if (loaded is null || loaded.Any(c => c?.Value is null || c.Label is null))
        {
            _log.Write(entry.LogSource, $"欄位 {fieldKey} 的選項清單有 null");
            throw new InvalidOperationException(PluginCall.Crashed);
        }

        IReadOnlyList<FieldChoice> cleaned = [.. loaded.Select(c => c with { Label = DisplayText.Clean(c.Label, PluginEntry.MaxChoiceLength) })];
        _choiceNames.Remember(entry.ConnectionId, fieldKey, cleaned);
        return cleaned;
    }

    /// <summary>
    /// 在這些內容下，這個密碼欄位有沒有可以用的密碼。和 <see cref="PluginEntry.HasSecret"/> 一樣，但是登入的網站說已經失效的登入資料不算，
    /// 畫面才不會一邊說要重新登入，一邊說已登入。很快返回，不會丟例外。
    /// </summary>
    /// <param name="connectionId">哪一組連線。沒有這組連線是 false。</param>
    /// <param name="fieldKey">密碼欄位的 key。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool HasSecret(string connectionId, string fieldKey, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(values);
        return _plugins.FirstOrDefault(e => e.ConnectionId == connectionId)?.ReadSecret(fieldKey, values) is { } secret && !_signIns.IsExpired(secret);
    }

    /// <summary>
    /// 請使用者在瀏覽器登入 <see cref="SettingField.SignIn"/> 欄位的服務，什麼都不存。程式編號和帳號用畫面上還沒存的值。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="fieldKey">哪一個欄位。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <param name="openBrowser">用使用者的瀏覽器打開登入的網頁。</param>
    /// <param name="ct">使用者按取消或離開畫面時取消。</param>
    /// <returns>長期的登入資料，當成那個欄位的密碼交給 <see cref="SaveAsync"/>、<see cref="TestAsync"/>。插件拿不到它，只拿得到短期的通行碼。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線，或 <paramref name="fieldKey"/> 不是要用瀏覽器登入的欄位。</exception>
    /// <exception cref="InvalidOperationException">沒有登入成功，或插件已經排定移除。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public Task<string> SignInAsync(
        string connectionId, string fieldKey, IReadOnlyDictionary<string, string> values, Action<Uri> openBrowser, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(openBrowser);
        var entry = Find(connectionId);
        var field = entry.PluginFields.FirstOrDefault(f => f.Key == fieldKey && f is { Kind: FieldKind.Secret, SignIn: not null })
            ?? throw new ArgumentException($"欄位 {fieldKey} 不是用瀏覽器登入的。", nameof(fieldKey));
        return _signIns.SignInAsync(entry, field, entry.Complete(values), openBrowser, ct);
    }

    /// <summary>
    /// 替插件多加一組連線：停用，欄位是預設值，名稱是「插件名稱 2」，已經有同名的就換下一個數字。馬上存進設定檔。
    /// </summary>
    /// <param name="pluginId">插件的識別碼。</param>
    /// <returns>新連線的識別碼。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pluginId"/> 是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="pluginId"/> 是空字串，或沒有載入這個插件。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有變。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<string> AddConnectionAsync(string pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var siblings = _plugins.Where(e => e.Info.Id == pluginId).ToList();
            if (siblings.Count == 0) throw new ArgumentException($"沒有載入插件 {pluginId}。", nameof(pluginId));
            if (siblings.Any(IsRemoving)) throw new InvalidOperationException(RemovingMessage);

            // 插件和連線的識別碼格式一樣。用插件識別碼加數字的話，可能撞到之後裝的另一個插件，例如 mail-2
            var id = Guid.NewGuid().ToString("N");
            var entry = siblings[0].WithConnection(id, null);
            var connection = NewConnection(entry) with { DisplayName = entry.StoredName(FreeName(entry.Info.Name, siblings)) };

            // 還沒存過的那組也一起存。設定檔裡有這個插件的連線時，載入時只建存起來的那幾組，沒存的會不見
            var unsaved = siblings.Where(e => e.Connection is null).Select(e => (Entry: e, Connection: NewConnection(e))).ToList();
            _settings.Update(s => s with { Connections = [.. unsaved.Aggregate(s.Connections, (all, u) => Replace(all, u.Connection)), connection] });

            foreach (var (sibling, saved) in unsaved) sibling.Apply(saved);
            entry.Apply(connection);
            _plugins = Sorted([.. _plugins, entry]);
            return id;
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 移除插件的一組連線：停下來，刪掉設定、密碼、「上次看到哪裡」和通知，再從 <see cref="Plugins"/> 拿掉。同一個插件的其他連線不受影響。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <returns>密碼全部刪掉是 true。有密碼刪不掉的話記到 log，其他照樣刪完，回傳 false。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">這是插件只剩的一組連線，或插件已經排定移除。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有變，連線照原本的設定恢復執行。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有變，連線照原本的設定恢復執行。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<bool> ForgetConnectionAsync(string connectionId)
    {
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            var entry = Find(connectionId);
            if (_plugins.Count(e => e.Info.Id == entry.Info.Id) < 2)
                throw new InvalidOperationException("這是插件只剩的一組連線，要移除的話請移除整個插件。");

            // 要等舊的執行真的停下來，不然通知中心忘掉之後，它又送通知進來
            await StopAsync(entry).ConfigureAwait(false);
            if (_settings.Current.Connections.Any(c => c.ConnectionId == connectionId))
            {
                try
                {
                    _settings.Update(s => NavLayout.Forget(s, [connectionId]) with { Connections = [.. s.Connections.Where(c => c.ConnectionId != connectionId)] });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    StartAgain(entry);
                    throw;
                }
            }

            _plugins = [.. _plugins.Where(e => !ReferenceEquals(e, entry))];
            var allDeleted = _connectionSecrets.DeleteAll(entry.Info.Id, [connectionId]);

            // 刪不掉的話，留下的檔案沒有連線會再讀到，不影響別的連線
            TryForgetCheckpoint(connectionId);
            _center.ForgetConnection(connectionId);
            return allDeleted;
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }
}
