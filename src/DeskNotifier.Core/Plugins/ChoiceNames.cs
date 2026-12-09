using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 記住最近一次「載入清單」的選項，存檔時算出要存的選項名稱。
/// 存進 <see cref="ConnectionSettings.KnownChoices"/>，下次打開設定畫面還沒載入清單也看得到名稱和層次。
/// </summary>
/// <remarks>可以從多個執行緒呼叫。</remarks>
internal sealed class ChoiceNames
{
    private readonly object _gate = new();
    private readonly Dictionary<(string ConnectionId, string FieldKey), IReadOnlyList<FieldChoice>> _loaded = [];

    /// <summary>記住一個欄位最近一次載入的選項，名稱要整理過。</summary>
    public void Remember(string connectionId, string fieldKey, IReadOnlyList<FieldChoice> choices)
    {
        lock (_gate) _loaded[(connectionId, fieldKey)] = choices;
    }

    // 只存現在選的，加上它們的上層，下次還沒載入清單就看得到層次。被選的選項底下的子項不存
    // 名稱從最近一次載入的清單找，沒有的話用畫面上已經有的。兩邊都整理過，設定檔被改過也不會原樣存回去
    public Dictionary<string, IReadOnlyList<FieldChoice>> For(PluginEntry entry, IReadOnlyDictionary<string, string> values)
    {
        var known = new Dictionary<string, IReadOnlyList<FieldChoice>>();
        foreach (var field in entry.PluginFields.Where(f => f.LoadsChoices && f.Kind is FieldKind.Choice or FieldKind.MultiChoice))
        {
            IReadOnlyList<FieldChoice> loaded;
            lock (_gate) loaded = _loaded.GetValueOrDefault((entry.ConnectionId, field.Key)) ?? [];
            var shown = entry.Fields.Single(f => f.Key == field.Key).Choices;

            FieldChoice? Find(string value) => loaded.FirstOrDefault(c => c.Value == value) ?? shown.FirstOrDefault(c => c.Value == value);
            var selected = Selected(field, values).Select(Find).OfType<FieldChoice>();
            var names = WithAncestors(selected, Find);
            if (names.Count > 0) known[field.Key] = names;
        }

        return known;
    }

    // 下次打開設定畫面不一定重新載入選項，上層不跟著存的話，選到的項目就排不出層次。
    // 上層只是用來排版，不會變成勾選。設定檔可能被改成循環，所以看過的值不再走第二次。
    public static List<FieldChoice> WithAncestors(IEnumerable<FieldChoice> selected, Func<string, FieldChoice?> find)
    {
        var result = selected.DistinctBy(c => c.Value).ToList();
        var seen = result.Select(c => c.Value).ToHashSet();
        foreach (var choice in result.ToList())
        {
            var parent = choice.Parent;
            while (parent is not null && seen.Add(parent) && find(parent) is { } ancestor)
            {
                result.Add(ancestor);
                parent = ancestor.Parent;
            }
        }

        return result;
    }

    public static IReadOnlyList<string> Selected(SettingField field, IReadOnlyDictionary<string, string> values)
    {
        var value = values.GetValueOrDefault(field.Key) ?? "";
        if (field.Kind == FieldKind.Choice) return value.Length > 0 ? [value] : [];

        try
        {
            return [.. new FieldValues(values, _ => null).List(field.Key).Distinct()];
        }
        catch (System.Text.Json.JsonException)
        {
            // 看不到的欄位不會被檢查，裡面可能是讀不出來的舊值
            return [];
        }
    }
}
