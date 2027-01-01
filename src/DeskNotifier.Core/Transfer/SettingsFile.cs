using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskKit.Core.Look;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Transfer;

/// <summary>
/// 匯入檔的一組連線，識別碼檢查過格式，名稱整理過。值和選項還沒有照插件的欄位挑過。
/// 顯示名稱是檔案裡的原文，要跟插件自己的名稱比，所以等找到插件再用 <see cref="PluginEntry.StoredName"/> 整理。
/// <see cref="HasDisplayName"/> 是 false、<see cref="MuteToasts"/> 是 null，代表檔案裡沒有這一項。
/// </summary>
internal sealed record SettingsFileConnection(
    string Id, string PluginId, string? Name, bool HasDisplayName, string? DisplayName, bool IsEnabled, bool? MuteToasts,
    IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, IReadOnlyList<FieldChoice>> Choices);

/// <summary>
/// 匯出檔的格式：怎麼寫、怎麼讀。只管檔案的內容對不對，套用到這台電腦是 <see cref="SettingsTransfer"/> 的事。
/// </summary>
/// <param name="Options">現在的設定換上檔案裡有的選項。<see cref="AppSettings.Connections"/> 沒有換，由呼叫的人處理。</param>
/// <param name="Connections">檔案裡的每一組連線，識別碼不重複。</param>
/// <param name="Layout">左側選單的群組和順序，檔案裡沒有的話是 null。</param>
internal sealed record SettingsFile(AppSettings Options, IReadOnlyList<SettingsFileConnection> Connections, NavLayout? Layout)
{
    private const int Format = 1;
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxNameLength = 100;

    private const string NotOurFile = "這不是 Desk Notifier 的設定檔";
    private const string NewerFile = "這個檔案來自比較新的版本，請先更新程式";
    private const string TooLarge = "檔案超過 1 MB，這不是 Desk Notifier 的設定檔";
    private const string BadGroup = "左側選單的群組格式不對，檔案可能被改過";
    private const string BadId = "連線或插件的識別碼格式不對，檔案可能被改過";

    /// <summary>寫成匯出檔。只寫有安裝的插件的連線，選項的名稱整理過，沒有密碼。</summary>
    /// <param name="settings">程式的設定。</param>
    /// <param name="plugins">載入好的插件。</param>
    /// <param name="includeIdentity">包含帳號這類身分欄位。</param>
    public static string Write(AppSettings settings, IReadOnlyList<PluginEntry> plugins, bool includeIdentity)
    {
        var connections = new JsonArray();
        foreach (var entry in plugins)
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
                ["style"] = settings.Appearance.Style.ToString(),
                ["mode"] = settings.Appearance.Mode.ToString(),
                ["accent"] = settings.Appearance.Accent.ToString(),
            },
            ["groupBySource"] = settings.GroupBySource,
            ["startWithSystem"] = settings.StartWithSystem,
            ["alertWhenDisconnected"] = settings.AlertWhenDisconnected,
            ["hideToastContent"] = settings.HideToastContent,
            ["toastRules"] = WriteToastRules(settings.ToastRules),
            ["connections"] = connections,
        };

        // 沒有排過的話不寫，匯入時別台電腦排好的才不會亂掉
        if (settings.NavGroups.Count > 0 || settings.NavOrder.Count > 0)
            file["sidebar"] = WriteLayout(NavLayout.Of(settings, plugins.Where(p => p.Connection is not null).Select(p => p.ConnectionId)));
        return file.ToJsonString(OutsideJson.Readable);
    }

    // 由上到下，一項是一組連線的識別碼，或一個群組
    private static JsonArray WriteLayout(NavLayout layout) =>
    [
        .. layout.Entries.Select(entry => entry.Group is not { } group ? (JsonNode?)entry.Id : new JsonObject
        {
            ["id"] = group.Id,
            ["name"] = group.Name,
            ["isCollapsed"] = group.IsCollapsed,
            ["connections"] = new JsonArray([.. group.Connections.Select(c => (JsonNode?)c)]),
        }),
    ];

    private static JsonObject WriteToastRules(ToastRules rules) => new()
    {
        ["quietOutsideWorkHours"] = rules.QuietOutsideWorkHours,
        ["workStartHour"] = rules.WorkStartHour,
        ["workEndHour"] = rules.WorkEndHour,
        ["onlyWithWords"] = WordList(rules.OnlyWithWords),
        ["mutedWords"] = WordList(rules.MutedWords),
        ["alwaysFrom"] = WordList(rules.AlwaysFrom),
    };

    // 設定檔被改過的話，清單裡可能有 null
    private static JsonArray WordList(IReadOnlyList<string> words) => [.. words.OfType<string>().Select(w => (JsonNode?)w)];

    /// <summary>讀匯出檔。型別不對、重複的欄位或連線都算壞掉，不認得的欄位略過。</summary>
    /// <param name="json">檔案的內容。</param>
    /// <param name="current">現在的設定，檔案裡沒有的選項沿用這裡的。</param>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> 是 null。</exception>
    /// <exception cref="ImportException">檔案不能用。</exception>
    public static SettingsFile Read(string json, AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(json);

        // 先比字數，很大的檔案不用整份算過一次。一個字至少一個 byte
        if (json.Length > MaxFileBytes || Encoding.UTF8.GetByteCount(json) > MaxFileBytes) throw new ImportException(TooLarge);

        using var document = OutsideJson.Parse(json, Damaged);
        var root = document.RootElement;
        OutsideJson.CheckFormat(root, Format, Damaged, () => new ImportException(NewerFile));

        var options = current with
        {
            Appearance = root.TryGetProperty("appearance", out var appearance) ? ReadAppearance(appearance, current.Appearance) : current.Appearance,
            GroupBySource = Flag(root, "groupBySource", current.GroupBySource),
            StartWithSystem = Flag(root, "startWithSystem", current.StartWithSystem),
            AlertWhenDisconnected = Flag(root, "alertWhenDisconnected", current.AlertWhenDisconnected),
            HideToastContent = Flag(root, "hideToastContent", current.HideToastContent),
            ToastRules = root.TryGetProperty("toastRules", out var rules) ? ReadToastRules(rules, current.ToastRules) : current.ToastRules,
        };

        var connections = new List<SettingsFileConnection>();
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

        return new(options, connections, root.TryGetProperty("sidebar", out var sidebar) ? ReadLayout(sidebar) : null);
    }

    private static NavLayout ReadLayout(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) throw Damaged();
        var (groups, order) = (new List<NavGroup>(), new List<string>());
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                order.Add(ConnectionId(item));
                continue;
            }

            var id = item.TryGetProperty("id", out var idValue) ? Text(idValue) : "";
            if (!NavLayout.IsGroupId(id) || !item.TryGetProperty("name", out var name) || !item.TryGetProperty("connections", out var connections) || connections.ValueKind != JsonValueKind.Array)
                throw new ImportException(BadGroup);
            groups.Add(new NavGroup(id, Text(name), [.. connections.EnumerateArray().Select(ConnectionId)]) { IsCollapsed = Flag(item, "isCollapsed", false) });
            order.Add(id);
        }

        // 名稱、重複的連線和空的群組在這裡整理
        return NavLayout.Of(AppSettings.Default with { NavGroups = groups, NavOrder = order }, [.. order.Where(id => !NavLayout.IsGroupId(id)), .. groups.SelectMany(g => g.Connections)]);

        static string ConnectionId(JsonElement value) => Text(value) is var id && IdFormat.IsValid(id) ? id : throw new ImportException(BadId);
    }

    private static ImportException Damaged() => new(NotOurFile);

    private static SettingsFileConnection ReadConnection(JsonElement item)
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
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var hour) && ToastRules.IsHour(hour) ? hour : throw Damaged();
    }

    private static IReadOnlyList<string> Words(JsonElement parent, string name, IReadOnlyList<string> current)
    {
        if (!parent.TryGetProperty(name, out var value)) return current;
        if (value.ValueKind != JsonValueKind.Array) throw Damaged();
        return ToastRules.Words(string.Join('\n', value.EnumerateArray().Select(Text)));
    }

    private static JsonElement.ObjectEnumerator Properties(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object ? element.EnumerateObject() : throw Damaged();

    private static string Text(JsonElement value) => OutsideJson.Text(value, Damaged);
}
