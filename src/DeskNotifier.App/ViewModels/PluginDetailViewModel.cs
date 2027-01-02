using System.ComponentModel;
using Avalonia.Media;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.UI.Forms;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄：一個插件的名稱、狀態、說明和設定，以及啟用、停用、重新啟動、測試連線和儲存。只能在畫面執行緒上使用。
/// </summary>
public sealed class PluginDetailViewModel : PluginMenuViewModel, IDisposable
{
    private const string LogSource = "畫面";
    private const string Testing = "測試中…";
    private const string Saving = "儲存中…";
    private const string Enabling = "啟用中…";

    // 表單的區塊名稱
    private const string Connection = "連線";

    /// <summary>
    /// 存檔超過這麼久，畫面才變灰、顯示「儲存中…」。通常一下就存好，馬上變灰再變回來看起來像閃了一下。
    /// 這段時間裡屬性已經是「不能改」，只是還沒通知畫面，所以畫面自己要看 <see cref="CanEdit"/> 擋住輸入。
    /// </summary>
    private static readonly TimeSpan QuietFor = TimeSpan.FromMilliseconds(200);

    private static readonly string[] BarProperties =
    [
        nameof(BarText), nameof(BarTextIsProblem), nameof(BarTextIsProgress), nameof(ShowsDiscard), nameof(ShowsPlainSave), nameof(ShowsPrimary),
        nameof(PrimaryText), nameof(CanSave), nameof(SaveTip), nameof(CanPrimary), nameof(PrimaryTip),
    ];

    private readonly PluginEntry _entry;
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly FileLog _log;
    private readonly PluginsViewModel _page;

    private FormModel _form;
    private CancellationTokenSource? _testing;
    private string _name = "";
    private string? _typedName;
    private string? _typedNameBefore;
    private bool _isRenaming;
    private string _status = "";
    private StatusKind _statusKind;
    private string? _reason;
    private bool _reasonIsProblem;
    private bool _isInUse;
    private bool _mutesToasts;
    private string? _problem;
    private string? _message;
    private bool _messageIsProblem;
    private bool _messageIsAboutTest;
    private bool _isSaving;
    private bool _isRunningPrimary;
    private string? _primaryTextWhileRunning;
    private string? _runningPrimaryTip;
    private bool _isRemoving;
    private bool _isWorking;
    private bool _isQuiet;
    private int _works;
    private UpdateBarViewModel? _updateBar;
    private bool _isDisposed;

    internal PluginDetailViewModel(PluginEntry entry, PluginManager plugins, JsonStore<AppSettings> settings, FileLog log, PluginsViewModel page)
    {
        _entry = entry;
        _plugins = plugins;
        _settings = settings;
        _log = log;
        _page = page;
        Description = entry.Info.Description;
        Look = PluginLook.Of(entry.Info.Icon, entry.Info.AccentColor);
        _form = CreateForm();
        _form.PropertyChanged += OnFormChanged;
        Refresh();
    }

    /// <summary>存好的顯示名稱，整理過。</summary>
    public string Name
    {
        get => _name;
        private set
        {
            if (SetProperty(ref _name, value)) OnNameChanged();
        }
    }

    /// <summary>標題。改了還沒儲存時是新的名稱。</summary>
    public string Title => _typedName is null ? Name : _entry.NameAfterSaving(_typedName);

    /// <summary>標題換成輸入框，正在改名稱。</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        private set => SetProperty(ref _isRenaming, value);
    }

    /// <summary>改名稱的輸入框裡的字。清空就是換回插件自己的名稱。</summary>
    public string TypedName
    {
        get => _typedName ?? Name;
        set
        {
            if (value == TypedName) return;
            _typedName = value;
            OnNameChanged();
        }
    }

    /// <summary>插件的說明，整理過。</summary>
    public string Description { get; }

    /// <summary>插件的圖示，讀不懂的用鈴鐺。</summary>
    public Geometry Icon => Look.Icon;

    /// <summary>圖示的顏色和後面的淡底，跟著外觀變。</summary>
    public PluginTint Tint => _page.TintOf(Look);

    /// <summary>連線設定的表單。存好、放棄修改或匯入之後換成新的一份。</summary>
    public FormModel Form
    {
        get => _form;
        private set
        {
            _form.PropertyChanged -= OnFormChanged;
            SetProperty(ref _form, value);
            _form.PropertyChanged += OnFormChanged;
            OnBarChanged();
        }
    }

    /// <summary>狀態，例如「需要重新登入」。原因在 <see cref="Reason"/>。</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>狀態前面的圖示。</summary>
    public StatusKind StatusKind
    {
        get => _statusKind;
        private set => SetProperty(ref _statusKind, value);
    }

    /// <summary>為什麼是這個狀態，例如「帳號或密碼錯誤」。整理過。沒有的話是 null。</summary>
    public string? Reason
    {
        get => _reason;
        private set => SetProperty(ref _reason, value);
    }

    /// <summary><see cref="Reason"/> 是連不上、要重新登入這類要處理的事。</summary>
    public bool ReasonIsProblem
    {
        get => _reasonIsProblem;
        private set => SetProperty(ref _reasonIsProblem, value);
    }

    /// <summary>使用者啟用了這個插件。</summary>
    public bool IsInUse
    {
        get => _isInUse;
        private set
        {
            if (!SetProperty(ref _isInUse, value)) return;
            OnPropertyChanged(nameof(EnableText));
            OnBarChanged();
        }
    }

    /// <inheritdoc />
    public override string EnableText => IsInUse ? "停用" : "啟用";

    /// <summary>使用者設定這組連線不跳通知。</summary>
    public bool MutesToasts
    {
        get => _mutesToasts;
        private set
        {
            if (SetProperty(ref _mutesToasts, value)) OnPropertyChanged(nameof(MuteText));
        }
    }

    /// <inheritdoc />
    public override string MuteText => MutesToasts ? "恢復跳通知" : "不跳通知";

    /// <inheritdoc />
    public override bool ShowsMute => true;

    /// <summary>
    /// 啟動時排隊的新版沒有裝上去、繼續用這一份的說明，例如「示範插件 0.2.0 沒有裝上去：…。現在用的是 0.1.0，要更新請再從檔案安裝一次」。
    /// 整理過。沒有的話是 null。
    /// </summary>
    public string? InstallProblem => _entry.InstallProblem;

    /// <summary>有 <see cref="InstallProblem"/>，而且新版的橫條沒有在講同一件事（「0.2.0 裝不上去」）。</summary>
    public bool ShowsInstallProblem => InstallProblem is not null && _updateBar is not { IsLoadFailed: true };

    /// <summary>插件索引有新版時，說明下面的橫條。沒有新版、或已經排好等重新啟動是 null。</summary>
    public UpdateBarViewModel? UpdateBar
    {
        get => _updateBar;
        private set
        {
            if (SetProperty(ref _updateBar, value)) OnPropertyChanged(nameof(ShowsInstallProblem));
        }
    }

    /// <summary>插件識別碼。</summary>
    internal string PluginId => _entry.Info.Id;

    /// <summary>顯示的是這組連線。</summary>
    internal bool IsOf(PluginEntry entry) => _entry == entry;

    /// <summary>啟用、停用、重新啟動或移除失敗的原因，或移除時密碼刪不掉這類要讓使用者知道的事。沒有的話是 null。</summary>
    public string? Problem
    {
        get => _problem;
        internal set => SetProperty(ref _problem, value);
    }

    /// <summary>
    /// 測試連線或儲存的經過和結果，例如「連線成功」「帳號或密碼錯誤」「啟用中…」。
    /// 測試連線的寫在按鈕旁邊（<see cref="TestMessage"/>），儲存的寫在下面的長條（<see cref="BarText"/>）。
    /// </summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (!SetProperty(ref _message, value)) return;
            OnPropertyChanged(nameof(MessageIsProgress));
            OnPropertyChanged(nameof(TestMessage));
            OnBarChanged();
        }
    }

    /// <summary><see cref="Message"/> 講的是測試連線。不是的話是 null。</summary>
    public string? TestMessage => _messageIsAboutTest ? Message : null;

    /// <summary><see cref="Message"/> 是「測試中…」「儲存中…」這類還在跑的事，畫面在前面放一條進度條。</summary>
    public bool MessageIsProgress => _message?.EndsWith('…') == true;

    /// <summary><see cref="Message"/> 是失敗的原因。</summary>
    public bool MessageIsProblem
    {
        get => _messageIsProblem;
        private set => SetProperty(ref _messageIsProblem, value);
    }

    /// <summary>浮在表單下面的長條：改了設定、還沒啟用，或正在儲存時才有。</summary>
    public bool ShowsBar => !_isRemoving && (ShowsPrimary || _isSaving);

    /// <summary>長條上的字，例如「有還沒儲存的修改」。</summary>
    public string BarText =>
        !_messageIsAboutTest && Message is { } message ? message : _isSaving ? Saving : HasChanges ? "有還沒儲存的修改" : "還沒啟用";

    /// <summary><see cref="BarText"/> 是失敗的原因。</summary>
    public bool BarTextIsProblem => !_messageIsAboutTest && Message is not null && MessageIsProblem;

    /// <summary><see cref="BarText"/> 是「儲存中…」這類還在跑的事。</summary>
    public bool BarTextIsProgress => BarText.EndsWith('…');

    /// <summary>正在儲存。這段時間表單不能改，不然存好之後換新表單時，存檔途中改的會不見。</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            OnWorkChanged();
        }
    }

    /// <summary>沒有在儲存、沒有在跑主按鈕（儲存並啟用），也沒有排定移除，表單才能改。排定移除的插件存檔和測試連線都會出錯，改了也存不進去。</summary>
    public bool CanEdit => !_isSaving && !_isRunningPrimary && !_isRemoving;

    /// <summary>連線設定或顯示名稱有改過、沒有在儲存，也沒有排定移除，「儲存」和「放棄修改」才能按。</summary>
    public bool CanSave => HasChanges && CanEdit;

    /// <summary>「儲存」和「放棄修改」不能按的原因，能按時是 null。</summary>
    public string? SaveTip => _isRemoving ? PluginActions.Removing : _isSaving ? "正在儲存" : null;

    /// <summary>有「放棄修改」：改了設定才有。</summary>
    public bool ShowsDiscard => HasChanges;

    /// <summary>沒有在儲存、沒有在測試，也沒有排定移除，「測試連線」才能按。</summary>
    public bool CanTest => CanEdit && _testing is null;

    /// <summary>「測試連線」不能按的原因，能按時是 null。</summary>
    public string? TestTip => _isRemoving ? PluginActions.Removing : CanTest ? null : BusyReason;

    /// <summary>
    /// 主按鈕的文字。已啟用是「儲存」，沒啟用且有修改是「儲存並啟用」，沒啟用也沒修改是「啟用」。
    /// 執行到一半時表單已經換成新的，文字維持按下去時的樣子，不跟著變。
    /// </summary>
    public string PrimaryText => _primaryTextWhileRunning ?? (IsInUse ? "儲存" : HasChanges ? "儲存並啟用" : "啟用");

    /// <summary>有主按鈕：還沒啟用的一直有「啟用」，已啟用的改了設定才有「儲存」。執行到一半不會不見。</summary>
    public bool ShowsPrimary => !IsInUse || HasChanges || _isRunningPrimary;

    /// <summary>沒啟用的時候改了設定，主按鈕「儲存並啟用」旁邊還有一個只存不啟用的「儲存」。</summary>
    public bool ShowsPlainSave => !IsInUse && HasChanges;

    /// <summary>主按鈕能不能按。已啟用時等於 <see cref="CanSave"/>，沒啟用時還要「啟用」能用。進行中不能再按。</summary>
    public bool CanPrimary => !_isRunningPrimary && (IsInUse ? CanSave : (HasChanges ? CanSave && ToggleState.IsEnabled : ToggleState.IsEnabled));

    /// <summary>主按鈕不能按的原因，能按時是 null。</summary>
    public string? PrimaryTip =>
        CanPrimary ? null
        : _isRunningPrimary ? _runningPrimaryTip
        : IsInUse ? SaveTip
        : (HasChanges ? SaveTip : null) ?? ToggleState.Reason;

    /// <summary>設定或名稱有還沒存的修改。</summary>
    internal bool HasChanges => _form.HasChanges || HasNewName;

    private bool HasNewName => Title != Name;

    // 正在做的是哪一件事。測試連線時還可以按「儲存」，兩個都在跑就先說儲存
    private string BusyReason => _runningPrimaryTip ?? (_isSaving ? PluginActions.Busy : PluginActions.Testing);

    /// <summary>
    /// 檢查並儲存。有問題就顯示在欄位下面，什麼都不存。存好之後清掉輸入過的密碼，換成新的表單，啟用中的插件會用新的設定重新連線。
    /// </summary>
    /// <returns>存好之後要跳出來告訴使用者的話。沒有存，或已經寫在長條上的話是 null。</returns>
    public async Task<string?> SaveAsync()
    {
        if (!CanSave || !await TrySaveAsync(progress: null)) return null;
        if (IsInUse) return "已儲存";

        // 還沒啟用的話長條還在，寫在上面就好
        ShowMessage("已儲存，還沒啟用", isProblem: false);
        return null;
    }

    /// <summary>
    /// 主按鈕：已啟用時是「儲存」。沒啟用時有修改是「儲存並啟用」，先存再啟用，沒有修改是「啟用」，等於「…」選單的「啟用」。
    /// <see cref="CanPrimary"/> 是 false 時什麼都不做。
    /// </summary>
    /// <returns>和 <see cref="SaveAsync"/> 一樣。</returns>
    public async Task<string?> SaveOrEnableAsync()
    {
        if (IsInUse) return await SaveAsync();
        if (!CanPrimary || _page.IsBlocked) return null;

        var hasChanges = HasChanges;
        _primaryTextWhileRunning = PrimaryText;
        _runningPrimaryTip = hasChanges ? PluginActions.SavingAndEnabling : PluginActions.Enabling;
        _isRunningPrimary = true;
        OnWorkChanged();

        // 存完到開始啟用中間不能有空檔，不然這時開始匯入設定，會在存好的設定上又被蓋掉
        _page.WorkStarted();
        try
        {
            Problem = null;
            if (!hasChanges)
            {
                ShowMessage(Enabling, isProblem: false);
                Problem = await TryEnableAsync();
                if (!_isDisposed) Message = null;
                return null;
            }

            if (!await TrySaveAsync(Saving))
            {
                Message = null;
                return null;
            }

            if (_isDisposed) return null;
            ShowMessage(Enabling, isProblem: false);
            var reason = await TryEnableAsync();
            if (_isDisposed) return null;
            if (reason is not null)
            {
                ShowMessage($"已儲存，但沒有啟用：{reason}", isProblem: true);
                return null;
            }

            Message = null;
            return "已儲存並啟用";
        }
        finally
        {
            _page.WorkEnded();
            _isRunningPrimary = false;
            _primaryTextWhileRunning = null;
            _runningPrimaryTip = null;
            OnWorkChanged();
        }
    }

    // progress 是存的時候顯示的訊息，plain 的「儲存」不顯示。有問題時訊息留著，由呼叫的人決定要不要清
    private async Task<bool> TrySaveAsync(string? progress)
    {
        // 主按鈕的「儲存並啟用」執行中 CanSave 是 false，所以這裡不能用它
        if (!HasChanges || _isSaving || _isRemoving || _page.IsBlocked) return false;

        var form = _form;
        EndRename();
        var displayName = HasNewName ? TypedName : null;
        Message = null;
        if (progress is not null) ShowMessage(progress, isProblem: false);
        IsSaving = true;
        _page.WorkStarted();
        IReadOnlyList<FieldProblem> problems;
        try
        {
            problems = await _plugins.SaveAsync(_entry.ConnectionId, form.Values, form.TypedSecrets, displayName);
        }
        finally
        {
            IsSaving = false;
            _page.WorkEnded();
        }

        if (_isDisposed) return false;
        if (problems.Count > 0)
        {
            form.ShowProblems(problems);
            return false;
        }

        form.ForgetTypedSecrets();
        ReplaceForm();
        ForgetTypedName();
        Refresh();
        return true;
    }

    /// <summary>用表單上還沒存的值測試連線，什麼都不存。測試中再呼叫一次會取消前一次，重新測試。</summary>
    public async Task TestAsync()
    {
        if (_page.IsBlocked || !CanEdit) return;

        CancelTest();
        var testing = _testing = new CancellationTokenSource();
        OnTestStateChanged();
        ShowMessage(Testing, isProblem: false, isAboutTest: true);
        try
        {
            var reason = await _plugins.TestAsync(_entry.ConnectionId, _form.Values, _form.TypedSecrets, testing.Token);
            if (ReferenceEquals(_testing, testing)) ShowMessage(reason ?? "連線成功", isProblem: reason is not null, isAboutTest: true);
        }
        catch (OperationCanceledException) when (testing.IsCancellationRequested)
        {
            // 使用者離開了畫面，或又按了一次
        }
        finally
        {
            if (ReferenceEquals(_testing, testing))
            {
                _testing = null;
                OnTestStateChanged();
            }
        }
    }

    /// <summary>啟用或停用。用的是存好的設定，表單上還沒存的不算。<see cref="ToggleState"/> 不能用時什麼都不做。</summary>
    public Task ToggleEnabledAsync() => ToggleState.IsEnabled ? SetEnabledAsync(!IsInUse) : Task.CompletedTask;

    /// <summary>出錯已停止之後重新啟動。<see cref="RestartState"/> 不能用時什麼都不做。</summary>
    public Task RestartAsync() => RestartState.IsEnabled ? SetEnabledAsync(true) : Task.CompletedTask;

    /// <summary>「不跳通知」或「恢復跳通知」，馬上存進設定檔。存不進去時 <see cref="Problem"/> 寫原因。</summary>
    public async Task ToggleMuteAsync()
    {
        if (!MuteState.IsEnabled || _page.IsBlocked) return;

        Problem = null;
        _page.WorkStarted();
        try
        {
            await _plugins.SetToastsMutedAsync(_entry.ConnectionId, !MutesToasts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            Problem = SettingsMessages.NotSaved;
        }
        finally
        {
            _page.WorkEnded();
        }

        Refresh();
    }

    /// <summary>標題換成輸入框。</summary>
    public void BeginRename()
    {
        if (!CanEdit || IsRenaming) return;
        _typedNameBefore = _typedName;
        IsRenaming = true;
    }

    /// <summary>名稱打好了，換回標題。要按儲存才會存。</summary>
    public void EndRename()
    {
        if (!IsRenaming) return;
        IsRenaming = false;
        _typedName = HasNewName ? Title : null;
        OnNameChanged();
    }

    /// <summary>不改了，換回打開輸入框之前的名稱。</summary>
    public void CancelRename()
    {
        if (!IsRenaming) return;
        IsRenaming = false;
        _typedName = _typedNameBefore;
        OnNameChanged();
    }

    /// <summary>「放棄修改」：清掉輸入過的密碼，換回存好的設定。</summary>
    public void Discard()
    {
        if (_isSaving || _isRunningPrimary) return;
        Reload();
    }

    /// <summary>換成存好的設定，清掉還沒存的修改和輸入過的密碼。</summary>
    internal void Reload()
    {
        CancelTest();
        _form.ForgetTypedSecrets();
        ReplaceForm();
        ForgetTypedName();
        Message = null;
        Problem = null;
        Refresh();
    }

    /// <summary>插件索引裡可以更新的版本，沒有的話是 null。</summary>
    internal void ShowUpdate(PluginOffer? update)
    {
        UpdateBar = UpdateBarViewModel.Show(_updateBar, _page, update);
        OnPropertyChanged(nameof(ShowsInstallProblem));
    }

    internal PluginLook Look { get; }

    /// <summary>換了外觀，圖示的顏色跟著換。</summary>
    internal void ShowTint() => OnPropertyChanged(nameof(Tint));

    /// <summary>顯示移除的結果，放在 <see cref="Problem"/>。</summary>
    internal void ShowProblem(string? problem) => Problem = problem;

    /// <summary>清掉輸入到一半的密碼，其他還沒存的修改留著。</summary>
    internal void ForgetTypedSecrets() => _form.ForgetTypedSecrets();

    /// <summary>不等正在測試的連線了，「測試中…」也拿掉。</summary>
    internal void CancelTest()
    {
        if (_testing is not { } testing) return;
        _testing = null;
        OnTestStateChanged();
        if (Message == Testing) Message = null;

        // 不用 Cancel：插件可以登記取消時要做的事，那些動作丟的例外會跑進畫面
        testing.CancelAsync().ContinueWith(
            static t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    /// <summary>重新讀插件的狀態和有沒有啟用。</summary>
    internal void Refresh()
    {
        var state = _entry.State;
        Name = _entry.DisplayName;
        Status = StatusKinds.LabelOf(_entry);
        StatusKind = StatusKinds.Of(state);
        ReasonIsProblem = state.NeedsAttention;
        Reason = state.Reason;

        // 登入可能在執行中失效
        if (state.Condition == PluginCondition.SignInNeeded) _form.RefreshSavedSecrets();
        MutesToasts = _entry.MutesToasts;
        IsInUse = _settings.Current.Connections.Any(c => c.ConnectionId == _entry.ConnectionId && c.PluginId == _entry.Info.Id && c.IsEnabled);
        if (_isRemoving != (state.Condition == PluginCondition.Removing))
        {
            _isRemoving = !_isRemoving;
            OnEditStateChanged();
            OnBarChanged();
        }

        RefreshActions();
    }

    /// <summary>重新決定「…」選單哪些項目能用。已安裝的插件紀錄讀不讀得到可能變了的時候呼叫。</summary>
    internal void RefreshActions()
    {
        var condition = _entry.State.Condition;
        var context = new PluginActionContext(
            IsLoaded: true, IsRemoving: condition == PluginCondition.Removing, IsPendingInstall: false, IsPlugin: true,
            IsListReady: _page.IsListReady, IsBusy: _isSaving || _isRunningPrimary || _testing is not null, condition)
        {
            BusyReason = BusyReason,
        };
        var before = ToggleState;
        ShowActions(context);
        ShowsRemoveConnection = _plugins.Plugins.Count(e => e.Info.Id == _entry.Info.Id) > 1;

        // 「儲存並啟用」看的也是能不能啟用
        if (ToggleState != before) OnBarChanged();
    }

    /// <summary>換到別的插件或關閉時呼叫：取消正在測試的連線，清掉輸入過的密碼。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        CancelTest();
        _form.ForgetTypedSecrets();
        _form.PropertyChanged -= OnFormChanged;
    }

    private async Task SetEnabledAsync(bool isEnabled)
    {
        if (_page.IsBlocked) return;

        Problem = null;
        Problem = await TrySetEnabledAsync(isEnabled);
    }

    private Task<string?> TryEnableAsync() => TrySetEnabledAsync(true);

    /// <summary>啟用或停用。成功是 null，設定存不進去時是給使用者看的原因。</summary>
    private async Task<string?> TrySetEnabledAsync(bool isEnabled)
    {
        string? reason = null;
        _page.WorkStarted();
        try
        {
            await _plugins.SetEnabledAsync(_entry.ConnectionId, isEnabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            reason = SettingsMessages.NotSaved;
        }
        finally
        {
            _page.WorkEnded();
        }

        // 狀態已經變了，馬上更新，選單和狀態文字不用等插件的 Changed 事件排進畫面執行緒
        Refresh();
        return reason;
    }

    // 表單建立時還沒有 FormModel，載入清單時才讀得到表單上填的值
    private FormModel CreateForm()
    {
        FormModel? form = null;
        form = new FormModel(
            _entry.Fields, _entry.Values, (key, values) => _plugins.HasSecret(_entry.ConnectionId, key, values),
            (key, cancelled) => _plugins.LoadChoicesAsync(_entry.ConnectionId, key, form!.Values, form.TypedSecrets, cancelled),
            (key, cancelled) => _plugins.SignInAsync(_entry.ConnectionId, key, form!.Values, _page.OpenInBrowser, cancelled),
            SectionsOf(_entry.Fields));
        return form;
    }

    // 載入過的清單留著，不用再按一次「載入清單」。換了伺服器或帳號的話，那份清單可能是別人的，就不留
    private void ReplaceForm()
    {
        var (old, next) = (_form, CreateForm());
        var section = SectionsOf(_entry.Fields);
        if (_entry.Fields.Where(f => section(f) == Connection).All(f => old.Values.GetValueOrDefault(f.Key) == next.Values.GetValueOrDefault(f.Key)))
            next.TakeLoadedChoices(old);
        Form = next;
    }

    // 插件沒有說哪些欄位是連線用的。最後一個網址、主機、帳號或密碼，和前面的每一項都算
    private static Func<SettingField, string> SectionsOf(IReadOnlyList<SettingField> fields)
    {
        var connection = fields.Reverse().SkipWhile(f => !(f.IsIdentity || f.IsHost || f.Kind is FieldKind.Url or FieldKind.Secret)).Select(f => f.Key).ToHashSet();
        return field => connection.Contains(field.Key) ? Connection : "通知";
    }

    private void ShowMessage(string text, bool isProblem, bool isAboutTest = false)
    {
        _messageIsAboutTest = isAboutTest;
        MessageIsProblem = isProblem;
        Message = text;
    }

    private void ForgetTypedName()
    {
        IsRenaming = false;
        _typedName = null;
        OnNameChanged();
    }

    private void OnNameChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(TypedName));
        OnBarChanged();
    }

    // 長條收起來的時候只說要收，裡面的字和按鈕先不動，不然淡出的途中會換成別的
    private void OnBarChanged()
    {
        if (_isQuiet) return;
        if (ShowsBar)
        {
            foreach (var name in BarProperties) OnPropertyChanged(name);
        }

        OnPropertyChanged(nameof(ShowsBar));
    }

    private void OnEditStateChanged()
    {
        if (_isQuiet) return;
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanTest));
        OnPropertyChanged(nameof(TestTip));
    }

    private void OnTestStateChanged()
    {
        OnEditStateChanged();
        RefreshActions();
    }

    // 開始或結束儲存、啟用。「儲存並啟用」從頭到尾算同一次
    private void OnWorkChanged()
    {
        var isWorking = _isSaving || _isRunningPrimary;
        if (isWorking != _isWorking)
        {
            _isWorking = isWorking;
            _isQuiet = isWorking;
            if (isWorking) _ = StopBeingQuietAsync(++_works);
        }

        OnEditStateChanged();
        OnBarChanged();
        RefreshActions();
    }

    private async Task StopBeingQuietAsync(int work)
    {
        await Task.Delay(QuietFor);
        if (work != _works || !_isQuiet) return;
        _isQuiet = false;
        OnEditStateChanged();
        OnBarChanged();
    }

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FormModel.HasChanges)) OnBarChanged();

        // 改了之後，上一次的儲存或測試結果就不是現在填的內容了
        if ((e.PropertyName is nameof(FormModel.Values) or nameof(FormModel.TypedSecrets)) && _testing is null) Message = null;
    }
}
