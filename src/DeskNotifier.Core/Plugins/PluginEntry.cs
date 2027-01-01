using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 一個載入好的插件和它的連線：存好的設定、狀態，以及有沒有存過密碼。
/// 存檔或重新載入設定之後，同一個物件的內容跟著變，收到 <see cref="PluginManager.Changed"/> 時重新讀。所有成員都可以從多個執行緒呼叫。
/// </summary>
public sealed class PluginEntry
{
    /// <summary>選項名稱最多幾個字。插件載入的清單、存著的選項和匯出檔都用這個長度整理。</summary>
    internal const int MaxChoiceLength = 200;

    /// <summary>顯示名稱最多幾個字。存檔、讀設定檔和匯入都用這個長度整理。</summary>
    public const int MaxDisplayNameLength = 50;

    private const int MaxLabelLength = 100;
    private const int MaxHelpLength = 500;
    private const int MaxSteps = 10;
    private const int MaxStepLength = 200;

    private readonly InspectedPlugin _inspected;
    private readonly ISecretStore _secrets;
    private readonly FileLog _log;
    private volatile Saved _saved = null!;
    private volatile PluginRunner? _runner;
    private volatile PluginState _state = new(PluginCondition.Disabled);

    internal PluginEntry(
        string connectionId, InspectedPlugin plugin, ConnectionSettings? connection, ISecretStore secrets, FileLog log, string? installProblem = null)
    {
        ConnectionId = connectionId;
        FolderName = plugin.FolderName;
        InstallProblem = installProblem;
        Plugin = plugin.Plugin;
        Info = plugin.Info;
        PluginFields = plugin.Fields;
        _inspected = plugin;
        _secrets = secrets;
        _log = log;
        Apply(connection);
    }

    /// <summary>連線的識別碼。</summary>
    public string ConnectionId { get; }

    /// <summary>
    /// 插件資料夾的實際名稱。安裝插件檔時用識別碼找同一個插件，不看這個名稱。沒有整理過，開發時手動放的資料夾可能有奇怪的字元，顯示前要先經過 <c>DisplayText.Clean</c>。
    /// </summary>
    public string FolderName { get; }

    /// <summary>
    /// 啟動時排隊的新版沒有裝上去、繼續用這一份的說明，例如「示範插件 0.2.0 沒有裝上去：…。現在用的是 0.1.0，要更新請再從檔案安裝一次」。
    /// 整理過，可以直接顯示。新版有裝上去或沒有排隊的新版時是 null。
    /// </summary>
    public string? InstallProblem { get; }

    /// <summary>插件本身。它的成員都是插件的程式碼，可能很慢或丟例外，要顯示的文字也要先整理。</summary>
    public INotifierPlugin Plugin { get; }

    /// <summary>目前的狀態。</summary>
    public PluginState State => _runner?.State ?? _state;

    /// <summary>
    /// 給設定畫面用的欄位。名稱、說明和選項名稱整理過，key 和值維持原樣。
    /// <see cref="SettingField.LoadsChoices"/> 的欄位加上存過的選項名稱，還沒載入清單也看得到名稱。
    /// </summary>
    public IReadOnlyList<SettingField> Fields => _saved.Fields;

    /// <summary>存好的設定，不含密碼。沒有設定過的用欄位的 <see cref="SettingField.Default"/>。</summary>
    public IReadOnlyDictionary<string, string> Values => _saved.Values;

    /// <summary>
    /// 插件的介紹，畫面要顯示名稱時用這一份，不要讀 <see cref="Plugin"/> 的。載入時讀一次，之後不再執行插件的程式。
    /// <see cref="PluginInfo.Name"/> 和 <see cref="PluginInfo.Description"/> 整理過，可以直接顯示。名稱整理完是空的話，用識別碼代替。
    /// <see cref="PluginInfo.Icon"/> 和 <see cref="PluginInfo.AccentColor"/> 是要解讀的值，維持插件給的樣子，讀不懂時用一般的圖示和顏色。
    /// </summary>
    public PluginInfo Info { get; }

    /// <summary>
    /// 畫面、狀態清單和通知上用的名稱：使用者改過的名稱，沒改過是 <see cref="PluginInfo.Name"/>。整理過，可以直接顯示。
    /// 存好新的名稱之後跟著變。
    /// </summary>
    public string DisplayName => _saved.DisplayName;

    /// <summary>使用者設定這組連線不跳系統通知，看 <see cref="ConnectionSettings.MuteToasts"/>。</summary>
    public bool MutesToasts => _saved.Connection?.MuteToasts == true;

    /// <summary>插件給的欄位，沒有整理過。算密碼的名稱和檢查表單都用這一份。</summary>
    internal IReadOnlyList<SettingField> PluginFields { get; }

    /// <summary>使用者標的已讀、移到回收桶的，還沒交給插件的。</summary>
    internal SyncQueues Sync { get; } = new();

    /// <summary>存在設定檔裡的這組連線，還沒存過是 null。</summary>
    internal ConnectionSettings? Connection => _saved.Connection;

    internal PluginRunner? Runner
    {
        get => _runner;
        set => _runner = value;
    }

    /// <summary>這組連線寫進 log 的來源。</summary>
    internal string LogSource => LogSourceOf(ConnectionId);

    /// <summary>一組連線寫進 log 的來源，插件自己寫的 log 也一樣，才看得出是哪一組。</summary>
    internal static string LogSourceOf(string? connectionId) => $"插件 {connectionId}";

    /// <summary>改成 <paramref name="displayName"/> 存好之後，<see cref="DisplayName"/> 會是什麼。整理完是空的話是 <see cref="PluginInfo.Name"/>。</summary>
    public string NameAfterSaving(string? displayName) => StoredName(displayName) ?? Info.Name;

    /// <summary>
    /// 在這些內容下有沒有存過這個密碼欄位的密碼，<paramref name="values"/> 可以是畫面上還沒存的。換了伺服器或帳號就沒有。
    /// 可以直接給 <c>FormModel</c> 的 <c>hasSavedSecret</c>：很快返回，不會丟例外，讀不到密碼庫時當作沒有存過，原因記到 log。
    /// </summary>
    /// <param name="fieldKey">密碼欄位的 key。不是密碼欄位就回傳 false。</param>
    /// <param name="values">欄位的值。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool HasSecret(string fieldKey, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(values);
        return ReadSecret(fieldKey, values) is not null;
    }

    /// <summary>密碼在 <see cref="ISecretStore"/> 裡的名稱。不是密碼欄位，或看不出是哪一台伺服器時是 null。</summary>
    internal string? SecretName(string fieldKey, IReadOnlyDictionary<string, string> values) =>
        PluginFields.Any(f => f.Key == fieldKey && f.Kind == FieldKind.Secret)
            ? SecretNames.ForConnection(ConnectionId, fieldKey, PluginFields, values)
            : null;

    /// <summary>
    /// 伺服器和帳號。兩組值算出來的一樣，存過的密碼、checkpoint 和收過的通知就可以沿用。
    /// 密碼的名稱只有開頭的欄位 key 不一樣，所以用同一個 key 來比，沒有密碼欄位的插件也能比。
    /// </summary>
    internal string? Binding(IReadOnlyDictionary<string, string> values) => SecretNames.ForConnection(ConnectionId, "binding", PluginFields, values);

    /// <summary>讀出存過的密碼。沒有存過，或密碼庫讀不到時是 null，讀不到的原因記到 log。</summary>
    internal string? ReadSecret(string fieldKey, IReadOnlyDictionary<string, string> values)
    {
        if (SecretName(fieldKey, values) is not { } name) return null;

        try
        {
            return _secrets.Read(name);
        }
        catch (Exception ex)
        {
            // 照 FormModel 的要求不能丟例外。當作沒有存過，使用者會被要求重新輸入
            _log.Write(LogSource, ex);
            return null;
        }
    }

    /// <summary>同一個插件的另一組連線。</summary>
    internal PluginEntry WithConnection(string connectionId, ConnectionSettings? connection) =>
        new(connectionId, _inspected, connection, _secrets, _log, InstallProblem);

    /// <summary>
    /// 存進設定檔的顯示名稱：整理過，最長 50 字。null、整理完是空的，或跟插件自己的名稱一樣時是 null，代表用插件自己的名稱。
    /// 存檔、匯出、匯入和讀設定檔都用這一條規則。
    /// </summary>
    /// <remarks>存 null 不存插件的名稱，插件新版本改了名稱，畫面才會跟著變。</remarks>
    internal string? StoredName(string? displayName) =>
        DisplayText.Clean(displayName ?? "", MaxDisplayNameLength) is { Length: > 0 } cleaned && cleaned != Info.Name ? cleaned : null;

    /// <summary>補上預設值，拿掉密碼和插件沒有的欄位。</summary>
    /// <param name="values">畫面上或設定檔裡的值，null 的話全部用預設值。</param>
    internal Dictionary<string, string> Complete(IReadOnlyDictionary<string, string>? values) =>
        PluginFields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f => values?.GetValueOrDefault(f.Key) ?? f.Default);

    /// <summary>換成存在設定檔裡的這組連線，null 代表還沒存過。</summary>
    internal void Apply(ConnectionSettings? connection)
    {
        // 設定檔裡的連線少了 Values 時，JsonStore 讀出來是 null
        var values = Complete(connection?.Values);
        var fields = PluginFields.Select(f => ForDisplay(f, connection?.KnownChoices.GetValueOrDefault(f.Key) ?? [])).ToList();

        // 存的時候整理過，但是設定檔可能被改過
        _saved = new Saved(connection, values, fields, NameAfterSaving(connection?.DisplayName));
    }

    /// <summary>沒有在執行時的狀態，例如還沒輸入密碼。</summary>
    internal void ShowState(PluginState state) => _state = state;

    private static SettingField ForDisplay(SettingField field, IReadOnlyList<FieldChoice> known)
    {
        var choices = field.Choices.Select(Clean);
        if (field.LoadsChoices)
        {
            // 設定檔可能被改過，項目也要檢查
            var listed = field.Choices.Select(c => c.Value).ToHashSet();
            choices = choices.Concat(known.Where(k => k?.Value is not null && k.Label is not null && !listed.Contains(k.Value)).Select(Clean));
        }

        return field with
        {
            Label = CleanText.Or(field.Label, MaxLabelLength, field.Key),
            Help = field.Help is null ? null : DisplayText.Clean(field.Help, MaxHelpLength),
            Steps = [.. field.Steps.Select(s => DisplayText.Clean(s ?? "", MaxStepLength)).Where(s => s.Length > 0).Take(MaxSteps)],
            Choices = [.. choices],
        };
    }

    private static FieldChoice Clean(FieldChoice choice) => choice with { Label = DisplayText.Clean(choice.Label, MaxChoiceLength) };

    private sealed record Saved(ConnectionSettings? Connection, IReadOnlyDictionary<string, string> Values, IReadOnlyList<SettingField> Fields, string DisplayName);
}
