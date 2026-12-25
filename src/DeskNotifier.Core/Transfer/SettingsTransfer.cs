using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using DeskKit.Core.Look;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Transfer;

/// <summary>
/// 把設定匯出成一個檔案，在別台電腦匯入。檔案裡有程式的設定和每組連線的設定，沒有密碼、通知和「上次看到哪裡」。
/// </summary>
/// <remarks>
/// <para>
/// 匯入檔可能被人改過，例如把網址換成假的主機來騙密碼。所以匯入前先用 <see cref="Preview"/> 列出每個網址給使用者確認，
/// 伺服器、帳號或插件換掉的連線，舊的密碼會刪掉。整份檔案檢查過才會改設定，有一個地方不對就整份拒絕。
/// </para>
/// <para>
/// 檔案裡列到的連線，設定整組換成檔案的內容，只有檔案裡沒有的身分欄位（例如帳號）沿用現在的值，
/// 所以別人匯出時沒有包含帳號的檔案，匯入之後還是自己的帳號和密碼。沒有列到的連線、這台電腦沒有安裝的插件都不動。
/// 顯示名稱也一樣：檔案裡沒有 <c>displayName</c> 的話（例如舊版匯出的檔案），沿用現在的。
/// </para>
/// <para>可以從多個執行緒呼叫，但是同一時間只能有一個 <see cref="ApplyAsync"/>，也不要和存連線設定同時進行。</para>
/// </remarks>
public sealed class SettingsTransfer
{
    private const int Format = 1;
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxNameLength = 100;
    private const int MaxAddressLength = 2000;

    private const string NotOurFile = "這不是 Desk Notifier 的設定檔";
    private const string NewerFile = "這個檔案來自比較新的版本，請先更新程式";
    private const string TooLarge = "檔案超過 1 MB，這不是 Desk Notifier 的設定檔";
    private const string BadId = "連線或插件的識別碼格式不對，檔案可能被改過";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // 預設會把中文寫成 \uXXXX，使用者打開檔案看不懂
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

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
        _secrets = secrets;
    }

    /// <summary>
    /// 匯出程式的設定和存過設定的連線。只匯出有安裝的插件的連線，因為沒有安裝的插件看不出哪些欄位是密碼和帳號。
    /// 選項的名稱整理過。不會讀密碼庫。
    /// </summary>
    /// <param name="includeIdentity">包含帳號這類身分欄位。要發給同事時用 false，同事匯入後填自己的帳號密碼。</param>
    /// <returns>匯出檔的內容，JSON 格式。</returns>
    public string Export(bool includeIdentity)
    {
        var current = _settings.Current;
        var connections = new JsonArray();
        foreach (var entry in _plugins.Plugins)
        {
            if (entry.Connection is not { } connection) continue;

            // entry.Values 只有插件的欄位，而且不含密碼，設定檔被改過也一樣
            var exported = entry.PluginFields.Where(f => f.Kind != FieldKind.Secret && (includeIdentity || !f.IsIdentity)).ToList();
            var values = new JsonObject();
            foreach (var field in exported) values[field.Key] = entry.Values[field.Key];

            var choices = new JsonObject();
            foreach (var field in exported.Where(f => f.LoadsChoices))
            {
                if (connection.KnownChoices.GetValueOrDefault(field.Key) is not { } known) continue;
                choices[field.Key] = new JsonArray([
                    .. known.Where(c => c?.Value is not null && c.Label is not null)
                        .Select(c =>
                        {
                            var item = new JsonObject { ["value"] = c.Value, ["label"] = DisplayText.Clean(c.Label, PluginEntry.MaxChoiceLength) };
                            if (c.Parent is not null) item["parent"] = c.Parent;
                            return item;
                        }),
                ]);
            }

            connections.Add(new JsonObject
            {
                ["id"] = entry.ConnectionId,
                ["plugin"] = entry.Info.Id,
                ["name"] = entry.Info.Name,

                // 沒改過名稱也寫，寫 null。匯入時才分得出「用插件自己的名稱」和「舊版的檔案沒有這一項」
                ["displayName"] = entry.StoredName(connection.DisplayName),
                ["isEnabled"] = connection.IsEnabled,
                ["muteToasts"] = connection.MuteToasts,
                ["values"] = values,
                ["choices"] = choices,
            });
        }

        var file = new JsonObject
        {
            ["format"] = Format,
            ["appearance"] = new JsonObject
            {
                ["style"] = current.Appearance.Style.ToString(),
                ["mode"] = current.Appearance.Mode.ToString(),
                ["accent"] = current.Appearance.Accent.ToString(),
            },
            ["groupBySource"] = current.GroupBySource,
            ["startWithSystem"] = current.StartWithSystem,
            ["alertWhenDisconnected"] = current.AlertWhenDisconnected,
            ["hideToastContent"] = current.HideToastContent,
            ["toastRules"] = WriteToastRules(current.ToastRules),
            ["connections"] = connections,
        };
        return file.ToJsonString(WriteOptions);
    }

    private static JsonObject WriteToastRules(ToastRules rules) => new()
    {
        ["quietOutsideWorkHours"] = rules.QuietOutsideWorkHours,
        ["workStartHour"] = rules.WorkStartHour,
        ["workEndHour"] = rules.WorkEndHour,
        ["onlyWithWords"] = WordList(rules.OnlyWithWords),
        ["mutedWords"] = WordList(rules.MutedWords),
        ["alwaysFrom"] = WordList(rules.AlwaysFrom),
    };

    // 設定檔被改過的話，清單可能是 null 或有 null
    private static JsonArray WordList(IReadOnlyList<string>? words) => [.. (words ?? []).OfType<string>().Select(w => (JsonNode?)w)];

    /// <summary>檢查匯入檔，列出匯入後會怎麼樣。什麼都不改。</summary>
    /// <param name="json">匯入檔的內容。</param>
    /// <returns>檔案裡的每一組連線。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> 是 null。</exception>
    /// <exception cref="ImportException">檔案不能用，例如壞掉、版本太新、網址不是 https 或同一組連線出現兩次。</exception>
    public ImportPreview Preview(string json) => new(Plan(json).Plugins);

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
            _settings.Update(s => next = s with
            {
                Appearance = plan.Options.Appearance,
                GroupBySource = plan.Options.GroupBySource,
                StartWithSystem = plan.Options.StartWithSystem,
                AlertWhenDisconnected = plan.Options.AlertWhenDisconnected,
                HideToastContent = plan.Options.HideToastContent,
                ToastRules = plan.Options.ToastRules,
                Connections = Merge(s.Connections, plan.Connections),
            });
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

    // 網址欄位都要是 https，不能有帳號。回傳的網址用 IdnHost，西里爾字母的 е 冒充 e 的主機會變成 xn-- 開頭
    private static List<string> Addresses(PluginEntry plugin, IReadOnlyDictionary<string, string> values)
    {
        var addresses = new List<string>();
        foreach (var field in plugin.PluginFields.Where(f => f.Kind == FieldKind.Url && !string.IsNullOrWhiteSpace(values[f.Key])))
        {
            // 看不到的欄位 FormRules 不檢查，但是一樣不能放 http 的網址
            if (FormRules.Check([field with { IsRequired = false, VisibleWhen = null }], values, _ => true) is [var problem, ..])
            {
                var label = plugin.Fields.Single(f => f.Key == field.Key).Label;
                throw new ImportException($"{plugin.DisplayName}的「{label}」：{problem.Message}，檔案可能被改過");
            }

            addresses.Add(Shown(new FieldValues(values, _ => null).Url(field.Key)));
        }

        return addresses;
    }

    // 現在存的網址不一定檢查過，設定檔可能被改過，所以不能丟例外。看不懂的照原樣比
    private static List<string> CurrentAddresses(PluginEntry plugin, IReadOnlyDictionary<string, string> values) =>
    [
        .. plugin.PluginFields.Where(f => f.Kind == FieldKind.Url && !string.IsNullOrWhiteSpace(values[f.Key])).Select(f =>
        {
            try
            {
                return Uri.TryCreate(values[f.Key], UriKind.Absolute, out var uri) ? Shown(uri) : values[f.Key];
            }
            // .NET 的 Uri 讀某些文字的時候，丟的是 IndexOutOfRangeException，例如 // 後面接一個改變文字方向的字元
            catch (Exception ex) when (ex is UriFormatException or IndexOutOfRangeException)
            {
                return values[f.Key];
            }
        }),
    ];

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
        var file = ImportFile.Read(json, current);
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
                plugins.Add(new(connection.PluginId, connection.Name ?? connection.PluginId, false, false, false, false, []));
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

            var needsSignIn = (stored is not null && !isSamePlugin) || plugin.PluginFields.Any(
                f => f.Kind == FieldKind.Secret && f.IsRequired && f.IsVisible(values) && !plugin.HasSecret(f.Key, values));
            var changesAddress = stored is not null
                && (!isSamePlugin || !CurrentAddresses(plugin, Values(plugin.PluginFields, stored.Values ?? new Dictionary<string, string>(), null)).SequenceEqual(addresses));
            // 讓使用者確認的是匯入之後會看到的名稱
            plugins.Add(new(connection.PluginId, plugin.StoredName(displayName) ?? plugin.Info.Name, true, stored is not null, needsSignIn, changesAddress, addresses));
        }

        // 插件多了新的一組連線時，那個插件還沒存過的連線也一起存，和「新增一組連線」一樣。
        // 設定檔裡有插件的連線時，載入只建存起來的那幾組，沒存的重新啟動後會不見
        var gaining = connections.Where(c => !installed.Any(e => e.ConnectionId == c.ConnectionId)).Select(c => c.PluginId).ToHashSet(StringComparer.Ordinal);
        connections.AddRange(installed
            .Where(e => gaining.Contains(e.Info.Id) && e.Connection is null && e.State.Condition != PluginCondition.Removing
                && !current.Connections.Any(c => c.ConnectionId == e.ConnectionId) && !connections.Any(c => c.ConnectionId == e.ConnectionId))
            .Select(PluginManager.NewConnection));

        return new(file.Options, connections, oldSecrets, plugins);
    }

    private sealed record ImportPlan(
        AppSettings Options, IReadOnlyList<ConnectionSettings> Connections, IReadOnlyList<string> OldSecrets, IReadOnlyList<ImportedPlugin> Plugins);

    /// <summary>
    /// 匯入檔的一組連線，識別碼檢查過格式，名稱整理過。值和選項還沒有照插件的欄位挑過。
    /// 顯示名稱是檔案裡的原文，要跟插件自己的名稱比，所以等找到插件再用 <see cref="PluginEntry.StoredName"/> 整理。
    /// <see cref="HasDisplayName"/> 是 false、<see cref="MuteToasts"/> 是 null，代表檔案裡沒有這一項。
    /// </summary>
    private sealed record FileConnection(
        string Id, string PluginId, string? Name, bool HasDisplayName, string? DisplayName, bool IsEnabled, bool? MuteToasts,
        IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, IReadOnlyList<FieldChoice>> Choices);

    /// <summary>讀匯入檔。型別不對、重複的欄位或連線都算壞掉，不認得的欄位略過。</summary>
    private sealed record ImportFile(AppSettings Options, IReadOnlyList<FileConnection> Connections)
    {
        // Options 是現在的設定換上檔案裡有的選項，Connections 留給呼叫的人處理
        public static ImportFile Read(string json, AppSettings current)
        {
            ArgumentNullException.ThrowIfNull(json);

            // 先比字數，很大的檔案不用整份算過一次。一個字至少一個 byte
            if (json.Length > MaxFileBytes || Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new ImportException(TooLarge);

            JsonDocument document;
            try
            {
                // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
                document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            }
            // 檢查重複時，欄位名稱只剩一半的 surrogate 會丟 InvalidOperationException
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw Damaged();
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)) throw Damaged();
                if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version < Format) throw Damaged();
                if (version > Format) throw new ImportException(NewerFile);

                var options = current with
                {
                    Appearance = root.TryGetProperty("appearance", out var appearance) ? ReadAppearance(appearance, current.Appearance) : current.Appearance,
                    GroupBySource = Flag(root, "groupBySource", current.GroupBySource),
                    StartWithSystem = Flag(root, "startWithSystem", current.StartWithSystem),
                    AlertWhenDisconnected = Flag(root, "alertWhenDisconnected", current.AlertWhenDisconnected),
                    HideToastContent = Flag(root, "hideToastContent", current.HideToastContent),
                    ToastRules = root.TryGetProperty("toastRules", out var rules) ? ReadToastRules(rules, current.ToastRules) : current.ToastRules,
                };

                var connections = new List<FileConnection>();
                if (root.TryGetProperty("connections", out var list))
                {
                    if (list.ValueKind != JsonValueKind.Array) throw Damaged();
                    foreach (var item in list.EnumerateArray())
                    {
                        var connection = ReadConnection(item);
                        if (connections.Any(c => c.Id == connection.Id))
                            throw new ImportException($"連線 {connection.Id} 出現了兩次，檔案可能被改過");
                        connections.Add(connection);
                    }
                }

                return new(options, connections);
            }
        }

        private static ImportException Damaged() => new(NotOurFile);

        private static FileConnection ReadConnection(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) throw Damaged();

            var id = item.TryGetProperty("id", out var idValue) ? Text(idValue) : "";
            var pluginId = item.TryGetProperty("plugin", out var pluginValue) ? Text(pluginValue) : "";

            // 識別碼會變成檔名，"../evil" 這種會寫到別的資料夾
            if (!IdFormat.IsValid(id) || !IdFormat.IsValid(pluginId)) throw new ImportException(BadId);

            var name = item.TryGetProperty("name", out var nameValue) ? DisplayText.Clean(Text(nameValue), MaxNameLength) : "";
            var hasDisplayName = item.TryGetProperty("displayName", out var displayValue);
            var displayName = hasDisplayName && displayValue.ValueKind != JsonValueKind.Null ? Text(displayValue) : null;

            var values = new Dictionary<string, string>();
            if (item.TryGetProperty("values", out var valuesObject))
            {
                foreach (var property in Properties(valuesObject)) values[property.Name] = Text(property.Value);
            }

            var choices = new Dictionary<string, IReadOnlyList<FieldChoice>>();
            if (item.TryGetProperty("choices", out var choicesObject))
            {
                foreach (var property in Properties(choicesObject)) choices[property.Name] = ReadChoices(property.Value);
            }

            return new(id, pluginId, name.Length > 0 ? name : null, hasDisplayName, displayName, Flag(item, "isEnabled", false), MuteToasts(item), values, choices);
        }

        private static List<FieldChoice> ReadChoices(JsonElement list)
        {
            if (list.ValueKind != JsonValueKind.Array) throw Damaged();
            return
            [
                .. list.EnumerateArray().Select(choice => choice.ValueKind == JsonValueKind.Object
                    && choice.TryGetProperty("value", out var value) && choice.TryGetProperty("label", out var label)
                        ? new FieldChoice(Text(value), Text(label)) { Parent = Parent(choice) }
                        : throw Damaged()),
            ];
        }

        // 舊版的檔案沒有 parent，當成最上層
        private static string? Parent(JsonElement choice) =>
            !choice.TryGetProperty("parent", out var parent) || parent.ValueKind == JsonValueKind.Null ? null : Text(parent);

        private static Appearance ReadAppearance(JsonElement appearance, Appearance current)
        {
            if (appearance.ValueKind != JsonValueKind.Object) throw Damaged();
            return new(
                Choice(appearance, "style", current.Style),
                Choice(appearance, "mode", current.Mode),
                Choice(appearance, "accent", current.Accent));
        }

        private static T Choice<T>(JsonElement parent, string name, T current) where T : struct, Enum
        {
            if (!parent.TryGetProperty(name, out var value)) return current;

            // Enum.TryParse 也收 "7" 這種數字，會變成不存在的值
            var text = Text(value);
            return Enum.GetNames<T>().Contains(text, StringComparer.Ordinal) ? Enum.Parse<T>(text) : throw Damaged();
        }

        // 舊版匯出的檔案沒有這一項，是 null，由呼叫的人沿用現在的
        private static bool? MuteToasts(JsonElement item) => item.TryGetProperty("muteToasts", out _) ? Flag(item, "muteToasts", false) : null;

        private static bool Flag(JsonElement parent, string name, bool current) =>
            !parent.TryGetProperty(name, out var value) ? current : value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Damaged(),
            };

        // 少了的項目留著現在的。詞用畫面上的規則重新整理，設定檔被改過也不會存進超長或重複的詞
        private static ToastRules ReadToastRules(JsonElement rules, ToastRules current)
        {
            if (rules.ValueKind != JsonValueKind.Object) throw Damaged();
            return new ToastRules
            {
                QuietOutsideWorkHours = Flag(rules, "quietOutsideWorkHours", current.QuietOutsideWorkHours),
                WorkStartHour = Hour(rules, "workStartHour", current.WorkStartHour),
                WorkEndHour = Hour(rules, "workEndHour", current.WorkEndHour),
                OnlyWithWords = Words(rules, "onlyWithWords", current.OnlyWithWords),
                MutedWords = Words(rules, "mutedWords", current.MutedWords),
                AlwaysFrom = Words(rules, "alwaysFrom", current.AlwaysFrom),
            };
        }

        private static int Hour(JsonElement parent, string name, int current)
        {
            if (!parent.TryGetProperty(name, out var value)) return current;
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var hour) && hour is >= 0 and <= 23 ? hour : throw Damaged();
        }

        private static IReadOnlyList<string> Words(JsonElement parent, string name, IReadOnlyList<string> current)
        {
            if (!parent.TryGetProperty(name, out var value)) return current;
            if (value.ValueKind != JsonValueKind.Array) throw Damaged();
            return ToastRules.Words(string.Join('\n', value.EnumerateArray().Select(Text)));
        }

        private static JsonElement.ObjectEnumerator Properties(JsonElement element) =>
            element.ValueKind == JsonValueKind.Object ? element.EnumerateObject() : throw Damaged();

        private static string Text(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String) throw Damaged();
            try
            {
                return value.GetString()!;
            }
            // 只剩一半的 surrogate 變不成 string
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw Damaged();
            }
        }
    }
}
