using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Transfer;

/// <summary>
/// 把設定匯出成一個檔案，在別台電腦匯入。檔案裡有程式的設定和每組連線的設定，沒有密碼、通知和「上次看到哪裡」。
/// </summary>
/// <remarks>
/// <para>
/// 匯入檔可能被人改過，例如把網址換成假的主機來騙密碼。所以匯入前先用 <see cref="Preview"/> 列出每個網址和主機給使用者確認，
/// 伺服器、帳號或插件換掉的連線，舊的密碼會刪掉。整份檔案檢查過才會改設定，有一個地方不對就整份拒絕。
/// </para>
/// <para>
/// 檔案裡列到的連線，設定整組換成檔案的內容，只有檔案裡沒有的身分欄位（例如帳號）沿用現在的值，
/// 所以別人匯出時沒有包含帳號的檔案，匯入之後還是自己的帳號和密碼。沒有列到的連線、這台電腦沒有安裝的插件都不動。
/// 顯示名稱也一樣：檔案裡沒有 <c>displayName</c> 的話（例如舊版匯出的檔案），沿用現在的。
/// 左側選單的群組和順序換成檔案的，檔案沒有列到的插件留在原本的群組。
/// </para>
/// <para>可以從多個執行緒呼叫，但是同一時間只能有一個 <see cref="ApplyAsync"/>，也不要和存連線設定同時進行。</para>
/// </remarks>
public sealed class SettingsTransfer
{
    private const int MaxAddressLength = 2000;

    private readonly JsonStore<AppSettings> _settings;
    private readonly PluginManager _plugins;
    private readonly ISecretStore _secrets;
    private readonly PluginChangeLock _changeLock;

    /// <summary>準備好匯出和匯入。</summary>
    /// <param name="settings">程式的設定。</param>
    /// <param name="plugins">載入好的插件，匯入後由它照新的設定重新啟動。</param>
    /// <param name="secrets">存密碼的地方，匯入時刪掉用不到的舊密碼。</param>
    /// <param name="changeLock">套用新設定時和安裝、移除、下載好的插件排隊。null 的話用自己的。</param>
    /// <exception cref="ArgumentNullException"><paramref name="settings"/>、<paramref name="plugins"/> 或 <paramref name="secrets"/> 是 null。</exception>
    public SettingsTransfer(JsonStore<AppSettings> settings, PluginManager plugins, ISecretStore secrets, PluginChangeLock? changeLock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(secrets);

        _settings = settings;
        _changeLock = changeLock ?? new PluginChangeLock();
        _plugins = plugins;
        _secrets = new LongSecretStore(secrets);
    }

    /// <summary>
    /// 匯出程式的設定和存過設定的連線。只匯出有安裝的插件的連線，因為沒有安裝的插件看不出哪些欄位是密碼和帳號。
    /// 選項的名稱整理過。不會讀密碼庫。
    /// </summary>
    /// <param name="includeIdentity">包含帳號這類身分欄位。要發給同事時用 false，同事匯入後填自己的帳號密碼。</param>
    /// <returns>匯出檔的內容，JSON 格式。</returns>
    public string Export(bool includeIdentity) => SettingsFile.Write(_settings.Current, _plugins.Plugins, includeIdentity);

    /// <summary>檢查匯入檔，列出匯入後會怎麼樣。什麼都不改。</summary>
    /// <param name="json">匯入檔的內容。</param>
    /// <returns>檔案裡的每一組連線。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> 是 null。</exception>
    /// <exception cref="ImportException">檔案不能用，例如壞掉、版本太新、網址不是 https 或同一組連線出現兩次。</exception>
    public ImportPreview Preview(string json) => new(Plan(json).Plugins);

    /// <summary>這組連線少了必填的密碼，要到「插件」畫面輸入。沒有這組連線時是 false。</summary>
    /// <param name="connectionId">連線的識別碼。</param>
    public bool NeedsSignIn(string connectionId) => _plugins.Plugins.FirstOrDefault(p => p.ConnectionId == connectionId) is { } plugin && LacksSecret(plugin, plugin.Values);

    /// <summary>
    /// 套用匯入檔：先檢查整份檔案，存進設定，刪掉換了伺服器、帳號或插件的連線的舊密碼，最後照新的設定重新啟動插件。
    /// </summary>
    /// <param name="json">匯入檔的內容，和給 <see cref="Preview"/> 的一樣。</param>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> 是 null。</exception>
    /// <exception cref="ImportException">檔案不能用，什麼都沒有改。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有改。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有改。</exception>
    /// <exception cref="AggregateException">
    /// <b>設定已經存好</b>，但是後面的步驟有錯，<see cref="AggregateException.InnerExceptions"/> 照順序列出：
    /// 設定的 <c>Changed</c> handler 丟的例外、刪不掉的舊密碼（每個一筆）、重新啟動插件失敗。
    /// 每個步驟都做過了，一個失敗不會跳過後面的。只有一個錯誤也包成這一種，才分得出和存檔失敗的 <see cref="IOException"/>。
    /// </exception>
    public async Task ApplyAsync(string json)
    {
        var plan = Plan(json);
        using var held = await _changeLock.EnterAsync().ConfigureAwait(false);
        var errors = new List<Exception>();

        AppSettings? next = null;
        try
        {
            _settings.Update(s => next = WithLayout(plan.Layout, s with
            {
                Appearance = plan.Options.Appearance,
                GroupBySource = plan.Options.GroupBySource,
                StartWithSystem = plan.Options.StartWithSystem,
                AlertWhenDisconnected = plan.Options.AlertWhenDisconnected,
                HideToastContent = plan.Options.HideToastContent,
                ToastRules = plan.Options.ToastRules,
                Connections = Merge(s.Connections, plan.Connections),
            }));
        }
        // Changed 的 handler 是在存好之後才丟例外。這時候不刪舊密碼、不重新啟動的話，執行中的插件和設定檔就對不上了
        catch (Exception ex) when (next is not null && ReferenceEquals(_settings.Current, next))
        {
            errors.Add(ex);
        }

        // 設定存好才刪，存不進去的話，舊的設定還找得到密碼
        foreach (var name in plan.OldSecrets)
        {
            try
            {
                _secrets.Delete(name);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        try
        {
            await _plugins.ReloadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            errors.Add(ex);
        }

        if (errors.Count > 0) throw new AggregateException("匯入的設定已經存好，但是後面的步驟有錯誤。", errors);
    }

    private static bool LacksSecret(PluginEntry plugin, IReadOnlyDictionary<string, string> values) =>
        plugin.PluginFields.Any(f => f.Kind == FieldKind.Secret && f.IsRequired && f.IsVisible(values) && !plugin.HasSecret(f.Key, values));

    // 檔案裡沒有列到的插件留在原本的群組，排在後面
    private AppSettings WithLayout(NavLayout? layout, AppSettings settings) =>
        layout?.SaveTo(settings, _plugins.Plugins.Select(p => p.ConnectionId)) ?? settings;

    private static IReadOnlyList<ConnectionSettings> Merge(IReadOnlyList<ConnectionSettings> current, IReadOnlyList<ConnectionSettings> imported)
    {
        var byId = imported.ToDictionary(c => c.ConnectionId);
        var merged = current.Select(c => byId.Remove(c.ConnectionId, out var replacement) ? replacement : c).ToList();
        merged.AddRange(imported.Where(c => byId.ContainsKey(c.ConnectionId)));
        return merged;
    }

    // 檔案沒有的欄位用預設值，只有身分欄位沿用自己的，插件沒有的欄位和密碼不存
    private static Dictionary<string, string> Values(
        IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> fromFile, IReadOnlyDictionary<string, string>? mine) =>
        fields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f =>
            fromFile.GetValueOrDefault(f.Key) ?? (f.IsIdentity ? mine?.GetValueOrDefault(f.Key) : null) ?? f.Default);

    // 和存檔時一樣，只留選到的選項和它們的上層
    private static Dictionary<string, IReadOnlyList<FieldChoice>> Choices(
        IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, IReadOnlyList<FieldChoice>> fromFile, IReadOnlyDictionary<string, string> values)
    {
        var known = new Dictionary<string, IReadOnlyList<FieldChoice>>();
        foreach (var field in fields.Where(f => f.LoadsChoices && f.Kind is FieldKind.Choice or FieldKind.MultiChoice))
        {
            if (!fromFile.TryGetValue(field.Key, out var listed)) continue;

            var selected = ChoiceNames.Selected(field, values);
            var all = listed.DistinctBy(c => c.Value)
                .Select(c => c with { Label = DisplayText.Clean(c.Label, PluginEntry.MaxChoiceLength) })
                .ToDictionary(c => c.Value);
            var names = ChoiceNames.WithAncestors(all.Values.Where(c => selected.Contains(c.Value)), value => all.GetValueOrDefault(value));
            if (names.Count > 0) known[field.Key] = names;
        }

        return known;
    }

    // 插件說會連過去的欄位：網址，和標了 IsHost 的主機
    private static IEnumerable<SettingField> AddressFields(PluginEntry plugin, IReadOnlyDictionary<string, string> values) =>
        plugin.PluginFields.Where(f => f is { Kind: FieldKind.Url } or { Kind: FieldKind.Text, IsHost: true } && !string.IsNullOrWhiteSpace(values[f.Key]));

    // 網址欄位都要是 https，不能有帳號。回傳的主機用 IdnHost，西里爾字母的 е 冒充 e 的主機會變成 xn-- 開頭
    private static List<string> Addresses(PluginEntry plugin, IReadOnlyDictionary<string, string> values)
    {
        var addresses = new List<string>();
        foreach (var field in AddressFields(plugin, values))
        {
            // 看不到的欄位 FormRules 不檢查，但是一樣不能放 http 的網址
            if (FormRules.Check([field with { IsRequired = false, VisibleWhen = null }], values, _ => true) is [var problem, ..])
            {
                // 看不到又讀不出來的主機連不出去，以後要用時存檔會檢查。以前的插件不檢查，使用者可能留著打錯的，不能因此整份不收
                if (field.Kind != FieldKind.Url && !field.IsVisible(values)) continue;

                var label = plugin.Fields.Single(f => f.Key == field.Key).Label;
                throw new ImportException($"{plugin.DisplayName}的「{label}」：{problem.Message}，檔案可能被改過");
            }

            var read = new FieldValues(values, _ => null);
            addresses.Add(field.Kind == FieldKind.Url ? Shown(read.Url(field.Key)) : Shown(read.Host(field.Key)));
        }

        return addresses;
    }

    // 沒有插件，不知道哪些欄位是網址。能匯入的網址都要過得了 FieldValues.Url，所以每個值都用它試，過得了的全部列出來
    private static List<string> PossibleAddresses(IReadOnlyDictionary<string, string> values)
    {
        var fields = new FieldValues(values, _ => null);
        var addresses = new List<string>();
        foreach (var key in values.Keys)
        {
            try
            {
                addresses.Add(Shown(fields.Url(key)));
            }
            catch (FormatException)
            {
                // 不是網址
            }
        }

        return [.. addresses.Distinct()];
    }

    // 現在存的網址不一定檢查過，設定檔可能被改過，所以不能丟例外。看不懂的照原樣比
    private static List<string> CurrentAddresses(PluginEntry plugin, IReadOnlyDictionary<string, string> values) =>
    [
        .. AddressFields(plugin, values).Select(f =>
        {
            try
            {
                if (f.Kind != FieldKind.Url) return Shown(new FieldValues(values, _ => null).Host(f.Key));
                return Uri.TryCreate(values[f.Key], UriKind.Absolute, out var uri) ? Shown(uri) : values[f.Key];
            }
            // .NET 的 Uri 讀某些文字的時候，丟的是 IndexOutOfRangeException，例如 // 後面接一個改變文字方向的字元
            catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException)
            {
                return values[f.Key];
            }
        }),
    ];

    private static string Shown((string Name, int? Port) host) => DisplayText.Clean(host.Port is null ? host.Name : $"{host.Name}:{host.Port}", MaxAddressLength);

    private static string Shown(Uri uri) => DisplayText.Clean(new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri, MaxAddressLength);

    // 換了伺服器、帳號或插件，舊的密碼就用不到了。插件換掉時新舊名稱可能一樣，所以一律刪。
    // 舊插件沒有安裝的話，看不出哪些欄位是密碼，沒辦法刪
    private static IEnumerable<string> OldSecrets(
        ConnectionSettings stored, IReadOnlyList<PluginEntry> installed, string pluginId, IReadOnlyDictionary<string, string> values)
    {
        if (installed.FirstOrDefault(p => p.Info.Id == stored.PluginId) is not { } old) yield break;

        // 設定檔裡的連線少了 Values 時，JsonStore 讀出來是 null。SecretNames 會替沒有的值補預設值
        var oldValues = stored.Values ?? new Dictionary<string, string>();
        foreach (var field in old.PluginFields.Where(f => f.Kind == FieldKind.Secret))
        {
            var oldName = SecretNames.ForConnection(stored.ConnectionId, field.Key, old.PluginFields, oldValues);
            var newName = pluginId == old.Info.Id ? SecretNames.ForConnection(stored.ConnectionId, field.Key, old.PluginFields, values) : null;
            if (oldName is not null && oldName != newName) yield return oldName;
        }
    }

    // 整份檔案檢查完才回傳，Preview 和 ApplyAsync 看到的一定一樣
    private ImportPlan Plan(string json)
    {
        var current = _settings.Current;
        var file = SettingsFile.Read(json, current);
        var installed = _plugins.Plugins;

        var plugins = new List<ImportedPlugin>();
        var connections = new List<ConnectionSettings>();
        var oldSecrets = new List<string>();
        foreach (var connection in file.Connections)
        {
            // 同一個插件新的一組連線，用那個插件的任何一組取欄位，匯入後 PluginManager.ReloadAsync 會建出來。
            // 識別碼已經是別的插件的連線或識別碼的話，存進去也沒有人執行，畫面上也看不到，所以當作沒有安裝
            var plugin = installed.FirstOrDefault(e => e.ConnectionId == connection.Id && e.Info.Id == connection.PluginId)
                ?? (installed.Any(e => e.ConnectionId == connection.Id || e.Info.Id == connection.Id)
                    ? null
                    : installed.FirstOrDefault(e => e.Info.Id == connection.PluginId));
            if (plugin is null)
            {
                // 插件裝著卻不能用這個識別碼的話，永遠不會匯入，不用列網址
                IReadOnlyList<string> possible = installed.Any(e => e.Info.Id == connection.PluginId) ? [] : PossibleAddresses(connection.Values);
                plugins.Add(new(connection.Id, connection.PluginId, connection.Name ?? connection.PluginId, false, false, false, false, possible));
                continue;
            }

            // 密碼存在連線底下，新的一組要用自己的識別碼查，不然查到的是借來取欄位的那一組的密碼
            if (plugin.ConnectionId != connection.Id) plugin = plugin.WithConnection(connection.Id, null);

            var stored = current.Connections.FirstOrDefault(c => c.ConnectionId == connection.Id);
            var isSamePlugin = stored?.PluginId == connection.PluginId;

            // 設定檔裡的連線少了 Values 時，JsonStore 讀出來是 null
            var values = Values(plugin.PluginFields, connection.Values, isSamePlugin ? stored!.Values : null);
            var addresses = Addresses(plugin, values);
            var displayName = connection.HasDisplayName ? plugin.StoredName(connection.DisplayName) : isSamePlugin ? stored!.DisplayName : null;
            connections.Add(new(connection.Id, connection.PluginId, connection.IsEnabled, values)
            {
                KnownChoices = Choices(plugin.PluginFields, connection.Choices, values),
                DisplayName = displayName,
                MuteToasts = connection.MuteToasts ?? (isSamePlugin && stored!.MuteToasts),
            });

            if (stored is not null) oldSecrets.AddRange(OldSecrets(stored, installed, connection.PluginId, values));

            var needsSignIn = (stored is not null && !isSamePlugin) || LacksSecret(plugin, values);
            var changesAddress = stored is not null
                && (!isSamePlugin || !CurrentAddresses(plugin, plugin.Complete(stored.Values)).SequenceEqual(addresses));
            // 讓使用者確認的是匯入之後會看到的名稱
            plugins.Add(new(connection.Id, connection.PluginId, plugin.StoredName(displayName) ?? plugin.Info.Name, true, stored is not null, needsSignIn, changesAddress, addresses));
        }

        // 插件多了新的一組連線時，那個插件還沒存過的連線也一起存，和「新增一組連線」一樣。
        // 設定檔裡有插件的連線時，載入只建存起來的那幾組，沒存的重新啟動後會不見
        var gaining = connections.Where(c => !installed.Any(e => e.ConnectionId == c.ConnectionId)).Select(c => c.PluginId).ToHashSet(StringComparer.Ordinal);
        connections.AddRange(installed
            .Where(e => gaining.Contains(e.Info.Id) && e.Connection is null && e.State.Condition != PluginCondition.Removing
                && !current.Connections.Any(c => c.ConnectionId == e.ConnectionId) && !connections.Any(c => c.ConnectionId == e.ConnectionId))
            .Select(PluginManager.NewConnection));

        return new(file.Options, file.Layout, connections, oldSecrets, plugins);
    }

    private sealed record ImportPlan(
        AppSettings Options, NavLayout? Layout, IReadOnlyList<ConnectionSettings> Connections, IReadOnlyList<string> OldSecrets, IReadOnlyList<ImportedPlugin> Plugins);
}
