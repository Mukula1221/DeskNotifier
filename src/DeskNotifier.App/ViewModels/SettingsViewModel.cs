using System.Runtime.CompilerServices;
using System.Security;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Transfer;

namespace DeskNotifier.App.ViewModels;

/// <summary>「設定」畫面的一個選項：一個勾選框，或幾個選一個裡的一個。改了馬上存，存不進去就維持存好的值。</summary>
public sealed class SettingOption : ObservableObject
{
    private readonly Func<bool> _read;
    private readonly Action<bool> _write;

    internal SettingOption(string group, string text, Func<bool> read, Action<bool> write)
    {
        Group = group;
        Text = text;
        _read = read;
        _write = write;
    }

    /// <summary>幾個選一個的話，同一組的名稱一樣。</summary>
    public string Group { get; }

    /// <summary>畫面上的文字，例如「卡片」「開機時自動啟動」。</summary>
    public string Text { get; }

    /// <summary>有沒有選。設定時馬上存，讀的永遠是存好的值。</summary>
    public bool IsSelected
    {
        get => _read();
        set
        {
            if (value != _read()) _write(value);
            OnPropertyChanged();
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>匯入之後還沒有密碼的一組連線，點了到「插件」畫面輸入。</summary>
/// <param name="Name">連線的名稱，整理過。</param>
/// <param name="ConnectionId">連線的識別碼。</param>
public sealed record SignInLink(string Name, string ConnectionId);

/// <summary>
/// 「設定」畫面：外觀、開機啟動、斷線提醒、通知不顯示內容、匯出和匯入設定、主程式的版本和更新，以及開發者選項。只能在畫面執行緒上使用。
/// </summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private const string LogSource = "畫面";
    private const string CannotSave = SettingsMessages.NotSaved;
    private const string StartupNotSet = "開機啟動沒有設定成功，詳細內容在 log";
    private const string StartupNotRead = "讀不到開機啟動的設定，詳細內容在 log";
    private const string Importing = "匯入中…";

    private static readonly string[] Hours = [.. Enumerable.Range(0, 24).Select(hour => $"{hour:00}:00")];

    private readonly AppServices _services;
    private readonly PluginsViewModel _plugins;
    private readonly IFilePicker _files;
    private readonly SettingOption[] _all;
    private bool _startsWithSystem;
    private string _onlyWithWordsText;
    private string _mutedWordsText;
    private string _alwaysFromText;
    private bool _includesMyAccount = true;
    private string? _message;
    private string? _transferMessage;
    private string? _removalProblem;
    private IReadOnlyList<SignInLink> _signIns = [];
    private bool _transferMessageIsProblem;
    private bool _isTransferring;
    private bool _isDisposed;

    /// <param name="services">主程式的零件。</param>
    /// <param name="plugins">「插件」畫面，匯入時要先擋住。</param>
    /// <param name="files">匯出和匯入時選檔案。</param>
    public SettingsViewModel(AppServices services, PluginsViewModel plugins, IFilePicker files)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(files);

        _services = services;
        _plugins = plugins;
        _files = files;

        Styles = [Look("style", "卡片", a => a.Style == LookStyle.Cards, a => a with { Style = LookStyle.Cards }),
            Look("style", "簡潔", a => a.Style == LookStyle.Lines, a => a with { Style = LookStyle.Lines }),
            Look("style", "緊湊", a => a.Style == LookStyle.Compact, a => a with { Style = LookStyle.Compact })];
        Modes = [Look("mode", "跟著系統", a => a.Mode == ColorMode.System, a => a with { Mode = ColorMode.System }),
            Look("mode", "淺色", a => a.Mode == ColorMode.Light, a => a with { Mode = ColorMode.Light }),
            Look("mode", "深色", a => a.Mode == ColorMode.Dark, a => a with { Mode = ColorMode.Dark })];
        Accents = [Look("accent", "跟著系統", a => a.Accent == AccentColor.System, a => a with { Accent = AccentColor.System }),
            Look("accent", "綠", a => a.Accent == AccentColor.Teal, a => a with { Accent = AccentColor.Teal }),
            Look("accent", "紫", a => a.Accent == AccentColor.Purple, a => a with { Accent = AccentColor.Purple }),
            Look("accent", "橘", a => a.Accent == AccentColor.Coral, a => a with { Accent = AccentColor.Coral })];
        Arrangements = [Choice("arrangement", "依時間", s => !s.GroupBySource, s => s with { GroupBySource = false }),
            Choice("arrangement", "依來源", s => s.GroupBySource, s => s with { GroupBySource = true })];

        StartWithSystem = new SettingOption("", "開機時自動啟動", () => _startsWithSystem, SetStartup);
        AlertWhenDisconnected = Toggle($"斷線超過 {StatusAlerts.AlertAfter.TotalMinutes:0} 分鐘時通知我", s => s.AlertWhenDisconnected, (s, on) => s with { AlertWhenDisconnected = on });
        HideToastContent = Toggle("通知不顯示內容", s => s.HideToastContent, (s, on) => s with { HideToastContent = on });
        QuietOutsideWorkHours = Toggle("下班時間和週末不跳通知", s => s.ToastRules.QuietOutsideWorkHours, (s, on) => s with { ToastRules = s.ToastRules with { QuietOutsideWorkHours = on } });
        _onlyWithWordsText = Joined(Rules.OnlyWithWords);
        _mutedWordsText = Joined(Rules.MutedWords);
        _alwaysFromText = Joined(Rules.AlwaysFrom);
        IncludeMyAccount = new SettingOption("", "包含我的帳號", () => _includesMyAccount, on => _includesMyAccount = on);
        var autoDownload = Toggle("自動下載新版", s => s.AutoDownloadHostUpdates, (s, on) => s with { AutoDownloadHostUpdates = on });
        HostUpdate = new HostUpdateViewModel(services, autoDownload);

        // 打開要先問過，只能經過 SetAllowPluginFilesAsync。開關是單向綁定，這裡只處理關掉
        AllowPluginFiles = new SettingOption("", "允許從檔案安裝沒有簽章的插件", () => _services.Settings.Current.AllowUnsignedPluginFiles, on =>
        {
            if (!on) Save(s => s with { AllowUnsignedPluginFiles = false });
        });
        _all = [.. Styles, .. Modes, .. Accents, .. Arrangements, StartWithSystem, AlertWhenDisconnected, HideToastContent, QuietOutsideWorkHours, autoDownload, AllowPluginFiles];

        ReadStartup();
        if (services.StartupFailed && !_startsWithSystem) Message = StartupNotSet;

        services.Settings.Changed += OnSettingsChanged;
    }

    /// <summary>風格：卡片、簡潔、緊湊。</summary>
    public IReadOnlyList<SettingOption> Styles { get; }

    /// <summary>明暗：跟著系統、淺色、深色。</summary>
    public IReadOnlyList<SettingOption> Modes { get; }

    /// <summary>主題色：跟著系統、綠、紫、橘。</summary>
    public IReadOnlyList<SettingOption> Accents { get; }

    /// <summary>「通知」畫面的排列：依時間、依來源。</summary>
    public IReadOnlyList<SettingOption> Arrangements { get; }

    /// <summary>開機時自動啟動。顯示的是作業系統裡真的狀態，不是設定檔裡的。</summary>
    public SettingOption StartWithSystem { get; }

    /// <summary>斷線超過 <see cref="StatusAlerts.AlertAfter"/> 時通知我。</summary>
    public SettingOption AlertWhenDisconnected { get; }

    /// <summary>系統通知不顯示內容。</summary>
    public SettingOption HideToastContent { get; }

    /// <summary>下班時間和週末不跳通知。</summary>
    public SettingOption QuietOutsideWorkHours { get; }

    /// <summary>上班時間的選項：00:00 到 23:00，每小時一個。</summary>
    public IReadOnlyList<string> WorkHours => Hours;

    /// <summary>上班時間從幾點，改了馬上存。設定檔裡的小時不對的話是 null。</summary>
    public string? WorkStart
    {
        get => HourText(Rules.WorkStartHour);
        set => SaveHour(value, Rules.WorkStartHour, (rules, hour) => rules with { WorkStartHour = hour });
    }

    /// <summary>上班時間到幾點，改了馬上存。設定檔裡的小時不對的話是 null。</summary>
    public string? WorkEnd
    {
        get => HourText(Rules.WorkEndHour);
        set => SaveHour(value, Rules.WorkEndHour, (rules, hour) => rules with { WorkEndHour = hour });
    }

    /// <summary>「有這些字才跳」輸入框的字，每改一個字就存拆好的詞。</summary>
    public string OnlyWithWordsText
    {
        get => _onlyWithWordsText;
        set => SaveWords(ref _onlyWithWordsText, value, rules => rules.OnlyWithWords, (rules, words) => rules with { OnlyWithWords = words });
    }

    /// <summary>「有這些字就不跳」輸入框的字，每改一個字就存拆好的詞。</summary>
    public string MutedWordsText
    {
        get => _mutedWordsText;
        set => SaveWords(ref _mutedWordsText, value, rules => rules.MutedWords, (rules, words) => rules with { MutedWords = words });
    }

    /// <summary>「一定要跳的人」輸入框的字，每改一個字就存拆好的詞。</summary>
    public string AlwaysFromText
    {
        get => _alwaysFromText;
        set => SaveWords(ref _alwaysFromText, value, rules => rules.AlwaysFrom, (rules, words) => rules with { AlwaysFrom = words });
    }

    /// <summary>匯出時包含帳號，預設勾選。要發給同事時取消。不存檔。</summary>
    public SettingOption IncludeMyAccount { get; }

    /// <summary>這一份可以移除，顯示「移除 Desk Notifier」。</summary>
    public bool CanRemoveProgram => _services.CanRemoveProgram;

    /// <summary>移除視窗打不開的說明。沒有問題是 null。</summary>
    public string? RemovalProblem
    {
        get => _removalProblem;
        private set => SetProperty(ref _removalProblem, value);
    }

    /// <summary>「版本」區塊。</summary>
    public HostUpdateViewModel HostUpdate { get; }

    /// <summary>最下面「開發者」區塊的「允許從檔案安裝沒有簽章的插件」。打開要用 <see cref="SetAllowPluginFilesAsync"/>。</summary>
    public SettingOption AllowPluginFiles { get; }

    /// <summary>現在的外觀，打開匯入的預覽時用。</summary>
    public Appearance Appearance => _services.Settings.Current.Appearance;

    /// <summary>上面的選項存不進去或開機啟動設定失敗的原因，沒有問題是 null。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>匯出或匯入的結果，例如「已匯出」或檔案不能用的原因。</summary>
    public string? TransferMessage
    {
        get => _transferMessage;
        private set => SetProperty(ref _transferMessage, value);
    }

    /// <summary><see cref="TransferMessage"/> 是失敗的原因。</summary>
    public bool TransferMessageIsProblem
    {
        get => _transferMessageIsProblem;
        private set => SetProperty(ref _transferMessageIsProblem, value);
    }

    /// <summary>匯入之後還要輸入密碼的連線。輸入過的會拿掉。</summary>
    public IReadOnlyList<SignInLink> SignIns
    {
        get => _signIns;
        private set => SetProperty(ref _signIns, value);
    }

    /// <summary>使用者點了 <see cref="SignIns"/> 的一個，要到「插件」畫面選那一組連線。</summary>
    internal event Action<string>? ConnectionRequested;

    /// <summary>重新啟動之後接著匯入，做完了，要把結果捲進畫面。</summary>
    internal event Action? TransferShowRequested;

    /// <summary>觸發 <see cref="ConnectionRequested"/>。</summary>
    internal void RequestConnection(string connectionId) => ConnectionRequested?.Invoke(connectionId);

    /// <summary>不再跟著設定更新。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _services.Settings.Changed -= OnSettingsChanged;
        HostUpdate.Dispose();
    }

    /// <summary>請使用者選位置，把設定存成檔案。預設的檔名是 desk-notifier-settings.json。</summary>
    public async Task ExportAsync()
    {
        if (_isTransferring) return;
        _isTransferring = true;
        ShowTransfer(null, isProblem: false);
        try
        {
            if (await _files.WriteTextAsync("desk-notifier-settings", _services.Transfer.Export(_includesMyAccount)))
                ShowTransfer("已匯出", isProblem: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _services.Log.Write(LogSource, ex);
            ShowTransfer("檔案存不進去，請換個位置再試一次", isProblem: true);
        }
        finally
        {
            _isTransferring = false;
        }
    }

    /// <summary>開關「允許從檔案安裝沒有簽章的插件」。打開前先用 <paramref name="confirm"/> 問，不同意就維持關。關掉不用問。</summary>
    /// <param name="on">使用者要打開還是關掉。</param>
    /// <param name="confirm">顯示確認視窗，使用者按「允許」時回傳 true。</param>
    public async Task SetAllowPluginFilesAsync(bool on, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (on == _services.Settings.Current.AllowUnsignedPluginFiles || (on && !await confirm(ConfirmViewModel.ForAllowingPluginFiles())))
        {
            AllowPluginFiles.Refresh();
            return;
        }

        Save(s => s with { AllowUnsignedPluginFiles = on });
    }

    /// <summary>
    /// 請使用者選檔案，先用 <paramref name="confirm"/> 顯示預覽，確認了才套用。
    /// 「插件」畫面正在存檔的話先等它存好，匯入時擋住那一頁。
    /// </summary>
    /// <param name="confirm">顯示預覽，回傳使用者的決定。</param>
    public async Task ImportAsync(Func<ImportViewModel, Task<ImportAnswer>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isTransferring) return;
        _isTransferring = true;
        ShowTransfer(null, isProblem: false);
        try
        {
            await ImportFileAsync(confirm);
        }
        finally
        {
            _isTransferring = false;
        }
    }

    /// <summary>裝好缺的插件、重新啟動之後，接著匯入。網址和使用者看過的都一樣就直接匯入，有沒看過的再用 <paramref name="confirm"/> 問一次。</summary>
    /// <param name="pending">重新啟動之前留下來的匯入檔。</param>
    /// <param name="confirm">顯示預覽，回傳使用者的決定。</param>
    internal async Task ContinueImportAsync(PendingImport pending, Func<ImportViewModel, Task<ImportAnswer>> confirm)
    {
        if (_isTransferring) return;
        _isTransferring = true;
        try
        {
            await ShowImportingAsync(() => PreviewAndApplyAsync(pending.Json, async preview =>
            {
                if (preview.AddressesNotIn(pending.SeenAddresses).Count == 0) return true;
                using var model = new ImportViewModel(preview, missing: null);
                return await confirm(model) == ImportAnswer.Import;
            }));
        }
        finally
        {
            _isTransferring = false;
            TransferShowRequested?.Invoke();
        }
    }

    /// <summary>「移除…」。</summary>
    internal void OpenRemoval() => RemovalProblem = _services.OpenRemoval() ? null : "移除程式打不開，詳細內容在 log";

    /// <summary>「手動移除的步驟」。</summary>
    internal void OpenManualSteps() => _services.OpenManualSteps();

    /// <summary>重新讀開機啟動的狀態。使用者可能在工作管理員改過，所以打開這一頁時都要讀。和設定檔不一樣的話寫回設定。</summary>
    internal void ReadStartup()
    {
        bool isEnabled;
        try
        {
            isEnabled = _services.Startup.IsEnabled;
            if (Message == StartupNotRead) Message = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            _services.Log.Write(LogSource, ex);
            _startsWithSystem = false;
            Message = StartupNotRead;
            StartWithSystem.Refresh();
            return;
        }

        _startsWithSystem = isEnabled;
        StartWithSystem.Refresh();

        // 啟動時登記失敗，系統裡當然沒有。那不是使用者關掉的，設定要留著
        if (_services.StartupFailed && !isEnabled) return;

        // 匯出檔要帶真的狀態，匯入時也要拿真的狀態來比，才不會把使用者在工作管理員關掉的又打開
        if (_services.Settings.Current.StartWithSystem != isEnabled) Save(s => s with { StartWithSystem = isEnabled });
    }

    private void ShowDone(ImportPreview preview, string first, bool isProblem)
    {
        List<string> skipped = [.. preview.Plugins.Where(p => !p.IsInstalled).Select(p => p.Name).Distinct()];
        ShowTransfer(skipped.Count == 0 ? first : $"{first}\n沒有安裝，已略過：{string.Join('、', skipped)}", isProblem);
        SignIns = [.. preview.Plugins.Where(p => p.IsInstalled && p.NeedsSignIn).Select(p => new SignInLink(p.Name, p.ConnectionId))];
    }

    private async Task ImportFileAsync(Func<ImportViewModel, Task<ImportAnswer>> confirm)
    {
        string? json;
        try
        {
            json = await _files.ReadTextAsync();
        }
        catch (InvalidDataException ex)
        {
            // 訊息是給使用者看的，例如檔案太大
            ShowTransfer(ex.Message, isProblem: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Log.Write(LogSource, ex);
            ShowTransfer(SettingsMessages.FileNotRead, isProblem: true);
            return;
        }

        if (json is null) return;

        await ShowImportingAsync(() => PreviewAndApplyAsync(json, preview => ConfirmAsync(json, preview, confirm)));
    }

    private async Task ShowImportingAsync(Func<Task> import)
    {
        ShowTransfer(Importing, isProblem: false);
        try
        {
            await import();
        }
        finally
        {
            // 取消了，或碰到不認得的例外。不認得的例外由 App 記到 log 並告訴使用者
            if (TransferMessage == Importing) ShowTransfer(null, isProblem: false);
        }
    }

    private async Task PreviewAndApplyAsync(string json, Func<ImportPreview, Task<bool>> confirm)
    {
        // 先等「插件」畫面存好、裝好再擋住，使用者確認的預覽和實際套用的才會是同一份設定
        await _plugins.WaitUntilIdleAsync();
        var before = _services.Settings.Current;
        _plugins.IsBlocked = true;
        try
        {
            ImportPreview preview;
            try
            {
                preview = _services.Transfer.Preview(json);
            }
            catch (ImportException ex)
            {
                ShowTransfer(ex.Message, isProblem: true);
                return;
            }

            if (!await confirm(preview)) return;

            try
            {
                await _services.Transfer.ApplyAsync(json);
                ShowDone(preview, "已匯入", isProblem: false);
            }
            catch (ImportException ex)
            {
                ShowTransfer(ex.Message, isProblem: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _services.Log.Write(LogSource, ex);
                ShowTransfer(SettingsMessages.NotSavedSoNotImported, isProblem: true);
                return;
            }
            catch (AggregateException ex)
            {
                // 設定已經存好了。後面的錯誤可能來自插件，訊息裡可能有外面來的文字，所以不記訊息
                foreach (var error in ex.InnerExceptions)
                    _services.Log.Write(LogSource, $"匯入的設定存好之後出錯。{ErrorText.WithoutMessages(error)}");
                ShowDone(preview, "已匯入，但是後面的步驟出錯，詳細內容在 log", isProblem: true);
            }
        }
        finally
        {
            _plugins.IsBlocked = false;
        }

        // 只有檔案真的改了這個選項才動系統的設定。Set(true) 會解除使用者在工作管理員的停用
        var wanted = _services.Settings.Current.StartWithSystem;
        if (wanted != before.StartWithSystem) SetStartup(wanted);
    }

    // 可以馬上匯入時回傳 true。要先重新啟動的話，把匯入檔留下來，重新啟動之後由 ContinueImportAsync 接著做
    private async Task<bool> ConfirmAsync(string json, ImportPreview preview, Func<ImportViewModel, Task<ImportAnswer>> confirm)
    {
        using var missing = _services.CreateMissingPlugins();
        using var model = new ImportViewModel(preview, missing);
        var answer = await confirm(model);
        var restarts = answer == ImportAnswer.RestartThenImport;
        try
        {
            // 使用者沒有要裝的，之後也不能自己裝起來
            await missing.CancelAsync(keep: restarts ? model.Wanted : []);
            if (!restarts) return answer == ImportAnswer.Import;

            new PendingImportFile(_services.DataFolder).Save(new(json, preview.Plugins.ToDictionary(p => p.ConnectionId, p => p.Addresses)));
        }
        catch (PluginInstallException ex)
        {
            ShowTransfer(ex.Message, isProblem: true);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Log.Write(LogSource, ex);
            ShowTransfer(SettingsMessages.NotSavedSoNotImported, isProblem: true);
            return false;
        }

        ShowTransfer("正在重新啟動…", isProblem: false);
        _services.RequestRestart();
        return false;
    }

    private void SetStartup(bool isEnabled)
    {
        try
        {
            _services.Startup.Set(isEnabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            _services.Log.Write(LogSource, ex);
            ReadStartup();
            Message = StartupNotSet;
            return;
        }

        // ReadStartup 會把真的狀態寫回設定，匯出時帶著這個值
        _services.StartupFailed = false;
        ReadStartup();
        if (Message == StartupNotSet) Message = null;
    }

    private SettingOption Look(string group, string text, Func<Appearance, bool> isChosen, Func<Appearance, Appearance> choose) =>
        Choice(group, text, s => isChosen(s.Appearance), s => s with { Appearance = choose(s.Appearance) });

    private SettingOption Choice(string group, string text, Func<AppSettings, bool> isChosen, Func<AppSettings, AppSettings> choose) =>
        new(group, text, () => isChosen(_services.Settings.Current), on =>
        {
            // 同一組的其他選項取消勾選時也會設定 false，那不是使用者的選擇
            if (on) Save(choose);
        });

    private SettingOption Toggle(string text, Func<AppSettings, bool> read, Func<AppSettings, bool, AppSettings> write) =>
        new("", text, () => read(_services.Settings.Current), on => Save(s => write(s, on)));

    private void Save(Func<AppSettings, AppSettings> change)
    {
        try
        {
            _services.Settings.Update(change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Log.Write(LogSource, ex);
            Message = CannotSave;
            return;
        }

        if (Message == CannotSave) Message = null;
        Refresh();
    }

    private ToastRules Rules => _services.Settings.Current.ToastRules;

    // 設定檔被改過的話，清單裡可能有 null
    private static string Joined(IReadOnlyList<string> words) => string.Join('、', words.OfType<string>());

    private static string? HourText(int hour) => ToastRules.IsHour(hour) ? Hours[hour] : null;

    private void SaveHour(string? text, int current, Func<ToastRules, int, ToastRules> change)
    {
        // 下拉選單換清單時會先設成 null，綁定也會把一樣的值寫回來，這兩種都不存
        var hour = text is null ? -1 : Array.IndexOf(Hours, text);
        if (hour < 0 || hour == current) return;
        Save(s => s with { ToastRules = change(s.ToastRules, hour) });
    }

    // 輸入框裡的字留著不改寫，不然打到一半的頓號會被吃掉。存的是拆好的詞，一樣的話不存
    private void SaveWords(
        ref string field, string? text, Func<ToastRules, IReadOnlyList<string>> read, Func<ToastRules, IReadOnlyList<string>, ToastRules> change,
        [CallerMemberName] string? name = null)
    {
        text ??= "";
        if (field == text) return;

        field = text;
        var words = ToastRules.Words(text);
        if (!words.SequenceEqual(read(Rules))) Save(s => s with { ToastRules = change(s.ToastRules, words) });
        OnPropertyChanged(name);
    }

    // 設定被別的地方改掉時，例如匯入，才換掉輸入框裡的字
    private void RefreshWords(ref string field, IReadOnlyList<string> saved, string name)
    {
        if (ToastRules.Words(field).SequenceEqual(saved)) return;
        field = Joined(saved);
        OnPropertyChanged(name);
    }

    private void Refresh()
    {
        foreach (var option in _all) option.Refresh();
        RefreshWords(ref _onlyWithWordsText, Rules.OnlyWithWords, nameof(OnlyWithWordsText));
        RefreshWords(ref _mutedWordsText, Rules.MutedWords, nameof(MutedWordsText));
        RefreshWords(ref _alwaysFromText, Rules.AlwaysFrom, nameof(AlwaysFromText));
        OnPropertyChanged(nameof(WorkStart));
        OnPropertyChanged(nameof(WorkEnd));
    }

    private void ShowTransfer(string? text, bool isProblem)
    {
        TransferMessageIsProblem = isProblem;
        TransferMessage = text;
        SignIns = [];
    }

    // 可能在任何執行緒上觸發，例如匯入。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void OnSettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed) return;
        Refresh();
        if (SignIns.Count > 0) SignIns = [.. SignIns.Where(s => _services.Transfer.NeedsSignIn(s.ConnectionId))];
    });
}
