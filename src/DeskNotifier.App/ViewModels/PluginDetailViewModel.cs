using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.UI.Forms;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄：一個插件的說明、狀態、顯示名稱、連線設定，以及啟用、停用、重新啟動、測試連線和儲存。只能在畫面執行緒上使用。
/// </summary>
public sealed class PluginDetailViewModel : ObservableObject, IPluginMenu, IDisposable
{
    private const string LogSource = "畫面";
    private const string Testing = "測試中…";
    private const string NameKey = "name";

    private readonly PluginEntry _entry;
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly FileLog _log;
    private readonly PluginsViewModel _page;

    private FormModel _form;
    private FormModel _nameForm;
    private CancellationTokenSource? _testing;
    private string _name = "";
    private string _status = "";
    private bool _isInUse;
    private ActionState _toggleState = new(true, null);
    private ActionState _restartState = new(true, null);
    private ActionState _addConnectionState = new(true, null);
    private bool _showsRemoveConnection;
    private bool _mutesToasts;
    private ActionState _muteState = new(true, null);
    private ActionState _removeConnectionState = new(true, null);
    private ActionState _removeState = new(true, null);
    private string? _problem;
    private string? _message;
    private bool _messageIsProblem;
    private bool _isSaving;
    private bool _isRunningPrimary;
    private string? _primaryTextWhileRunning;
    private string? _runningPrimaryTip;
    private bool _isRemoving;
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
        Icon = PluginLook.Of(entry.Info.Icon, entry.Info.AccentColor).Icon;
        _form = CreateForm();
        _form.PropertyChanged += OnFormChanged;
        _nameForm = CreateNameForm();
        _nameForm.PropertyChanged += OnFormChanged;
        Refresh();
    }

    /// <summary>插件的顯示名稱，整理過。存好新的名稱之後跟著變。</summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>插件的說明，整理過。</summary>
    public string Description { get; }

    /// <summary>插件的圖示，讀不懂的用鈴鐺。</summary>
    public Geometry Icon { get; }

    /// <summary>連線設定的表單。存好、放棄修改或匯入之後換成新的一份。</summary>
    public FormModel Form
    {
        get => _form;
        private set
        {
            _form.PropertyChanged -= OnFormChanged;
            SetProperty(ref _form, value);
            _form.PropertyChanged += OnFormChanged;
            OnSaveStateChanged();
        }
    }

    /// <summary>「顯示名稱」的表單，放在連線設定的上面，和連線設定一起儲存。存好、放棄修改或匯入之後換成新的一份。</summary>
    public FormModel NameForm
    {
        get => _nameForm;
        private set
        {
            _nameForm.PropertyChanged -= OnFormChanged;
            SetProperty(ref _nameForm, value);
            _nameForm.PropertyChanged += OnFormChanged;
            OnSaveStateChanged();
        }
    }

    /// <summary>狀態和原因，例如「需要重新登入：帳號或密碼錯誤」。</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>使用者啟用了這個插件。</summary>
    public bool IsInUse
    {
        get => _isInUse;
        private set
        {
            if (!SetProperty(ref _isInUse, value)) return;
            OnPropertyChanged(nameof(EnableText));
            OnPrimaryStateChanged();
        }
    }

    /// <summary>啟用和停用是同一個選單項目，顯示按下去會做的事。</summary>
    public string EnableText => IsInUse ? "停用" : "啟用";

    /// <inheritdoc />
    public ActionState ToggleState
    {
        get => _toggleState;
        private set
        {
            if (SetProperty(ref _toggleState, value)) OnPrimaryStateChanged();
        }
    }

    /// <inheritdoc />
    public ActionState RestartState
    {
        get => _restartState;
        private set => SetProperty(ref _restartState, value);
    }

    /// <inheritdoc />
    public ActionState AddConnectionState
    {
        get => _addConnectionState;
        private set => SetProperty(ref _addConnectionState, value);
    }

    /// <summary>使用者設定這組連線不跳 Windows 通知。</summary>
    public bool MutesToasts
    {
        get => _mutesToasts;
        private set
        {
            if (SetProperty(ref _mutesToasts, value)) OnPropertyChanged(nameof(MuteText));
        }
    }

    /// <inheritdoc />
    public string MuteText => MutesToasts ? "恢復跳 Windows 通知" : "不跳 Windows 通知";

    /// <inheritdoc />
    public bool ShowsMute => true;

    /// <inheritdoc />
    public ActionState MuteState
    {
        get => _muteState;
        private set => SetProperty(ref _muteState, value);
    }

    /// <inheritdoc />
    public bool ShowsRemoveConnection
    {
        get => _showsRemoveConnection;
        private set => SetProperty(ref _showsRemoveConnection, value);
    }

    /// <inheritdoc />
    public ActionState RemoveConnectionState
    {
        get => _removeConnectionState;
        private set => SetProperty(ref _removeConnectionState, value);
    }

    /// <inheritdoc />
    public ActionState RemoveState
    {
        get => _removeState;
        private set => SetProperty(ref _removeState, value);
    }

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

    /// <summary>啟用、停用、重新啟動或移除失敗的原因，或移除時密碼刪不掉這類要讓使用者知道的事。沒有的話是 null。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>測試連線和儲存的結果，例如「連線成功」「帳號或密碼錯誤」「已儲存」。</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(MessageIsProgress));
        }
    }

    /// <summary><see cref="Message"/> 是「測試中…」「儲存中…」這類還在跑的事，畫面在前面放一條進度條。</summary>
    public bool MessageIsProgress => _message?.EndsWith('…') == true;

    /// <summary><see cref="Message"/> 是失敗的原因。</summary>
    public bool MessageIsProblem
    {
        get => _messageIsProblem;
        private set => SetProperty(ref _messageIsProblem, value);
    }

    /// <summary>正在儲存。這段時間表單不能改，不然存好之後換新表單時，存檔途中改的會不見。</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnSaveStateChanged();
            OnTestStateChanged();
        }
    }

    /// <summary>沒有在儲存、沒有在跑主按鈕（儲存並啟用），也沒有排定移除，表單才能改。排定移除的插件存檔和測試連線都會出錯，改了也存不進去。</summary>
    public bool CanEdit => !_isSaving && !_isRunningPrimary && !_isRemoving;

    /// <summary>連線設定或顯示名稱有改過、沒有在儲存，也沒有排定移除，「儲存」和「放棄修改」才能按。</summary>
    public bool CanSave => HasChanges && CanEdit;

    /// <summary>「儲存」不能按的原因，能按時是 null。</summary>
    public string? SaveTip => _isRemoving ? PluginActions.Removing : _isSaving ? "正在儲存" : HasChanges ? null : "改了設定才能儲存";

    /// <summary>「放棄修改」不能按的原因，能按時是 null。</summary>
    public string? DiscardTip => _isRemoving ? PluginActions.Removing : _isSaving ? "正在儲存" : HasChanges ? null : "改了設定才能放棄修改";

    /// <summary>沒有在儲存、沒有在測試，也沒有排定移除，「測試連線」才能按。</summary>
    public bool CanTest => CanEdit && _testing is null;

    /// <summary>「測試連線」不能按的原因，能按時是 null。</summary>
    public string? TestTip => _isRemoving ? PluginActions.Removing : CanTest ? null : _runningPrimaryTip ?? PluginActions.Busy;

    /// <summary>
    /// 主按鈕的文字。已啟用是「儲存」，沒啟用且有修改是「儲存並啟用」，沒啟用也沒修改是「啟用」。
    /// 執行到一半時表單已經換成新的，文字維持按下去時的樣子，不跟著變。
    /// </summary>
    public string PrimaryText => _primaryTextWhileRunning ?? (IsInUse ? "儲存" : HasChanges ? "儲存並啟用" : "啟用");

    /// <summary>沒啟用的時候，主按鈕旁邊還有一個只存不啟用的「儲存」。</summary>
    public bool ShowsPlainSave => !IsInUse;

    /// <summary>主按鈕能不能按。已啟用時等於 <see cref="CanSave"/>，沒啟用時還要「啟用」能用。進行中不能再按。</summary>
    public bool CanPrimary => !_isRunningPrimary && (IsInUse ? CanSave : (HasChanges ? CanSave && ToggleState.IsEnabled : ToggleState.IsEnabled));

    /// <summary>主按鈕不能按的原因，能按時是 null。</summary>
    public string? PrimaryTip =>
        CanPrimary ? null
        : _isRunningPrimary ? _runningPrimaryTip
        : IsInUse ? SaveTip
        : (HasChanges ? SaveTip : null) ?? ToggleState.Reason;

    /// <summary>連線設定或顯示名稱有還沒存的修改。</summary>
    internal bool HasChanges => _form.HasChanges || _nameForm.HasChanges;

    /// <summary>
    /// 檢查並儲存。有問題就顯示在欄位下面，什麼都不存。存好之後清掉輸入過的密碼，換成新的表單，啟用中的插件會用新的設定重新連線。
    /// </summary>
    public async Task SaveAsync()
    {
        if (!CanSave) return;
        if (await TrySaveAsync(progress: null)) ShowMessage("已儲存", isProblem: false);
    }

    /// <summary>
    /// 主按鈕：已啟用時是「儲存」。沒啟用時有修改是「儲存並啟用」，先存再啟用，沒有修改是「啟用」，等於「…」選單的「啟用」。
    /// <see cref="CanPrimary"/> 是 false 時什麼都不做。
    /// </summary>
    public async Task SaveOrEnableAsync()
    {
        if (IsInUse)
        {
            await SaveAsync();
            return;
        }

        if (!CanPrimary || _page.IsBlocked) return;

        var hasChanges = HasChanges;
        _primaryTextWhileRunning = PrimaryText;
        _runningPrimaryTip = hasChanges ? PluginActions.SavingAndEnabling : PluginActions.Enabling;
        _isRunningPrimary = true;
        OnRunningPrimaryChanged();

        // 存完到開始啟用中間不能有空檔，不然這時開始匯入設定，會在存好的設定上又被蓋掉
        _page.WorkStarted();
        try
        {
            Problem = null;
            if (!hasChanges)
            {
                Problem = await TryEnableAsync();
                return;
            }

            if (!await TrySaveAsync("儲存中…"))
            {
                Message = null;
                return;
            }

            if (_isDisposed) return;
            ShowMessage("啟用中…", isProblem: false);
            var reason = await TryEnableAsync();
            if (_isDisposed) return;
            if (reason is null) ShowMessage("已儲存並啟用", isProblem: false);
            else ShowMessage($"已儲存，但沒有啟用：{reason}", isProblem: true);
        }
        finally
        {
            _page.WorkEnded();
            _isRunningPrimary = false;
            _primaryTextWhileRunning = null;
            _runningPrimaryTip = null;
            OnRunningPrimaryChanged();
        }
    }

    // progress 是存的時候顯示的訊息，plain 的「儲存」不顯示。有問題時訊息留著，由呼叫的人決定要不要清
    private async Task<bool> TrySaveAsync(string? progress)
    {
        // 主按鈕的「儲存並啟用」執行中 CanSave 是 false，所以這裡不能用它
        if (!HasChanges || _isSaving || _isRemoving || _page.IsBlocked) return false;

        var form = _form;
        var displayName = _nameForm.HasChanges ? _nameForm.Values[NameKey] : null;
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
        Form = CreateForm();
        NameForm = CreateNameForm();
        Refresh();
        return true;
    }

    /// <summary>用表單上還沒存的值測試連線，什麼都不存。測試中再呼叫一次會取消前一次，重新測試。</summary>
    public async Task TestAsync()
    {
        if (_page.IsBlocked || _isRemoving || _isRunningPrimary) return;

        CancelTest();
        var testing = _testing = new CancellationTokenSource();
        OnTestStateChanged();
        ShowMessage(Testing, isProblem: false);
        try
        {
            var reason = await _plugins.TestAsync(_entry.ConnectionId, _form.Values, _form.TypedSecrets, testing.Token);
            if (ReferenceEquals(_testing, testing)) ShowMessage(reason ?? "連線成功", isProblem: reason is not null);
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

    /// <summary>「不跳 Windows 通知」或「恢復跳 Windows 通知」，馬上存進設定檔。存不進去時 <see cref="Problem"/> 寫原因。</summary>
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
        Form = CreateForm();
        NameForm = CreateNameForm();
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
        Status = StatusKinds.TextOf(_entry);
        MutesToasts = _entry.MutesToasts;
        IsInUse = _settings.Current.Connections.Any(c => c.ConnectionId == _entry.ConnectionId && c.PluginId == _entry.Info.Id && c.IsEnabled);
        if (_isRemoving != (state.Condition == PluginCondition.Removing))
        {
            _isRemoving = !_isRemoving;
            OnPropertyChanged(nameof(CanEdit));
            OnSaveStateChanged();
            OnPropertyChanged(nameof(CanTest));
            OnPropertyChanged(nameof(TestTip));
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
            BusyReason = _runningPrimaryTip,
        };
        ToggleState = PluginActions.Toggle(context);
        RestartState = PluginActions.Restart(context);
        AddConnectionState = PluginActions.AddConnection(context);
        MuteState = PluginActions.MuteToasts(context);
        ShowsRemoveConnection = _plugins.Plugins.Count(e => e.Info.Id == _entry.Info.Id) > 1;
        RemoveConnectionState = PluginActions.RemoveConnection(context);
        RemoveState = PluginActions.Remove(context);
    }

    /// <summary>換到別的插件或關閉時呼叫：取消正在測試的連線，清掉輸入過的密碼。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        CancelTest();
        _form.ForgetTypedSecrets();
        _form.PropertyChanged -= OnFormChanged;
        _nameForm.PropertyChanged -= OnFormChanged;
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
            _entry.Fields, _entry.Values, _entry.HasSecret,
            (key, cancelled) => _plugins.LoadChoicesAsync(_entry.ConnectionId, key, form!.Values, form.TypedSecrets, cancelled));
        return form;
    }

    // 只有一個文字欄位，沒有密碼也沒有清單
    private FormModel CreateNameForm() => new(
        [new SettingField(NameKey, "顯示名稱", FieldKind.Text) { Default = _entry.Info.Name }],
        new Dictionary<string, string> { [NameKey] = _entry.DisplayName },
        (_, _) => false,
        (_, _) => Task.FromResult<IReadOnlyList<FieldChoice>>([]));

    private void ShowMessage(string text, bool isProblem)
    {
        MessageIsProblem = isProblem;
        Message = text;
    }

    private void OnSaveStateChanged()
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(SaveTip));
        OnPropertyChanged(nameof(DiscardTip));
        OnPrimaryStateChanged();
    }

    private void OnRunningPrimaryChanged()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnSaveStateChanged();
        OnTestStateChanged();
    }

    private void OnPrimaryStateChanged()
    {
        OnPropertyChanged(nameof(PrimaryText));
        OnPropertyChanged(nameof(ShowsPlainSave));
        OnPropertyChanged(nameof(CanPrimary));
        OnPropertyChanged(nameof(PrimaryTip));
    }

    private void OnTestStateChanged()
    {
        OnPropertyChanged(nameof(CanTest));
        OnPropertyChanged(nameof(TestTip));
        RefreshActions();
    }

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FormModel.HasChanges)) OnSaveStateChanged();

        // 改了之後，上一次的「已儲存」或測試結果就不是現在填的內容了
        if ((e.PropertyName is nameof(FormModel.Values) or nameof(FormModel.TypedSecrets)) && _testing is null) Message = null;
    }
}
