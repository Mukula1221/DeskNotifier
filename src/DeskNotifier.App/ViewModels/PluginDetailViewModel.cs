using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.UI.Forms;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄：一個插件的說明、狀態、顯示名稱、連線設定，以及啟用、停用、重新啟動、測試連線和儲存。只能在畫面執行緒上使用。
/// </summary>
public sealed class PluginDetailViewModel : ObservableObject, IDisposable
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
    private bool _canRestart;
    private string? _problem;
    private string? _message;
    private bool _messageIsProblem;
    private bool _isSaving;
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
            OnPropertyChanged(nameof(CanSave));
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
            OnPropertyChanged(nameof(CanSave));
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
            if (SetProperty(ref _isInUse, value)) OnPropertyChanged(nameof(EnableText));
        }
    }

    /// <summary>啟用和停用是同一個按鈕，顯示按下去會做的事。</summary>
    public string EnableText => IsInUse ? "停用" : "啟用";

    /// <summary>出錯已停止，可以按「重新啟動」。</summary>
    public bool CanRestart
    {
        get => _canRestart;
        private set => SetProperty(ref _canRestart, value);
    }

    /// <summary>
    /// 啟動時排隊的新版沒有裝上去、繼續用這一份的說明，例如「示範插件 0.2.0 沒有裝上去：…。現在用的是 0.1.0，要更新請再從檔案安裝一次」。
    /// 整理過。沒有的話是 null。
    /// </summary>
    public string? InstallProblem => _entry.InstallProblem;

    /// <summary>啟用、停用或重新啟動失敗的原因，沒有問題是 null。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>測試連線和儲存的結果，例如「連線成功」「帳號或密碼錯誤」「已儲存」。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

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
            if (SetProperty(ref _isSaving, value)) OnPropertyChanged(nameof(CanSave));
        }
    }

    /// <summary>連線設定或顯示名稱有改過而且沒有在儲存，「儲存」和「放棄修改」才能按。</summary>
    public bool CanSave => HasChanges && !_isSaving;

    /// <summary>連線設定或顯示名稱有還沒存的修改。</summary>
    internal bool HasChanges => _form.HasChanges || _nameForm.HasChanges;

    /// <summary>
    /// 檢查並儲存。有問題就顯示在欄位下面，什麼都不存。存好之後清掉輸入過的密碼，換成新的表單，啟用中的插件會用新的設定重新連線。
    /// </summary>
    public async Task SaveAsync()
    {
        if (!CanSave || _page.IsBlocked) return;

        var form = _form;
        var displayName = _nameForm.HasChanges ? _nameForm.Values[NameKey] : null;
        Message = null;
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

        if (_isDisposed) return;
        if (problems.Count > 0)
        {
            form.ShowProblems(problems);
            return;
        }

        form.ForgetTypedSecrets();
        Form = CreateForm();
        NameForm = CreateNameForm();
        ShowMessage("已儲存", isProblem: false);
        Refresh();
    }

    /// <summary>用表單上還沒存的值測試連線，什麼都不存。再按一次會取消前一次，重新測試。</summary>
    public async Task TestAsync()
    {
        if (_page.IsBlocked) return;

        CancelTest();
        var testing = _testing = new CancellationTokenSource();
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
            if (ReferenceEquals(_testing, testing)) _testing = null;
        }
    }

    /// <summary>啟用或停用。用的是存好的設定，表單上還沒存的不算。</summary>
    public Task ToggleEnabledAsync() => SetEnabledAsync(!IsInUse);

    /// <summary>出錯已停止之後重新啟動。</summary>
    public Task RestartAsync() => SetEnabledAsync(true);

    /// <summary>「放棄修改」：清掉輸入過的密碼，換回存好的設定。</summary>
    public void Discard()
    {
        if (_isSaving) return;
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

    /// <summary>清掉輸入到一半的密碼，其他還沒存的修改留著。</summary>
    internal void ForgetTypedSecrets() => _form.ForgetTypedSecrets();

    /// <summary>不等正在測試的連線了，「測試中…」也拿掉。</summary>
    internal void CancelTest()
    {
        if (_testing is not { } testing) return;
        _testing = null;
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
        Status = PluginItemViewModel.Describe(state);
        CanRestart = state.Condition == PluginCondition.Stopped;
        IsInUse = _settings.Current.Connections.Any(c => c.ConnectionId == _entry.ConnectionId && c.PluginId == _entry.Info.Id && c.IsEnabled);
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
        _page.WorkStarted();
        try
        {
            await _plugins.SetEnabledAsync(_entry.ConnectionId, isEnabled);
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

        // 狀態已經變了，馬上更新，按鈕不見的話畫面才能馬上把焦點移走
        Refresh();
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

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FormModel.HasChanges)) OnPropertyChanged(nameof(CanSave));

        // 改了之後，上一次的「已儲存」或測試結果就不是現在填的內容了
        if ((e.PropertyName is nameof(FormModel.Values) or nameof(FormModel.TypedSecrets)) && _testing is null) Message = null;
    }
}
