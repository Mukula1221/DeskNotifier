using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.UI;
using DeskNotifier.App.Removal;

namespace DeskNotifier.App.ViewModels;

/// <summary>移除視窗：選要不要保留設定，移除，再顯示結果。只能在畫面執行緒上使用。</summary>
internal sealed class RemovalViewModel : ObservableObject
{
    private readonly Func<bool, Task<RemovalResult>> _remove;
    private readonly IReadOnlyList<string> _connections;
    private readonly string? _otherCopy;
    private readonly IReadOnlyList<ManualStep> _steps;
    private readonly string _stepsFile;
    private bool _keepsData = true;
    private bool _isRemoving;
    private RemovalResult? _result;
    private bool _stepsSaved;

    /// <param name="remove">移除，參數是要不要保留設定。</param>
    /// <param name="connections">每一組連線的名稱，完整移除前列給使用者看。</param>
    /// <param name="otherCopy">另一份 Desk Notifier 在哪裡，沒有是 null。</param>
    /// <param name="steps">保留設定時，之後手動清掉的步驟。</param>
    /// <param name="stepsFile">步驟要存到哪裡。</param>
    public RemovalViewModel(Func<bool, Task<RemovalResult>> remove, IReadOnlyList<string> connections, string? otherCopy, IReadOnlyList<ManualStep> steps, string stepsFile)
    {
        _remove = remove;
        _connections = connections;
        _otherCopy = otherCopy;
        _steps = steps;
        _stepsFile = stepsFile;
    }

    /// <summary>選了「移除並保留設定」。</summary>
    public bool KeepsData
    {
        get => _keepsData;
        set
        {
            if (SetProperty(ref _keepsData, value)) OnPropertyChanged(nameof(RemovesAll));
        }
    }

    /// <summary>選了「完整移除」。</summary>
    public bool RemovesAll
    {
        get => !_keepsData;
        set => KeepsData = !value;
    }

    /// <summary>還在選。</summary>
    public bool IsChoosing => !_isRemoving && _result is not { CouldClose: true };

    /// <summary>正在移除，視窗不能關。</summary>
    public bool IsRemoving => _isRemoving;

    /// <summary>做完了，顯示結果。</summary>
    public bool IsDone => !_isRemoving && _result is { CouldClose: true };

    /// <summary>Desk Notifier 關不掉，所以沒有移除。沒有問題是 null。</summary>
    public string? Problem => IsChoosing && _result is not null ? $"Desk Notifier 關不掉，什麼都沒有刪除。請{SystemText.Current.QuitFromTray}，再試一次。" : null;

    /// <summary>有東西沒有刪掉，可以再試一次。</summary>
    public bool HasFailures => IsDone && _result!.Failures.Count > 0;

    /// <summary>結果的標題。</summary>
    public string DoneTitle => HasFailures ? "有東西沒有刪掉" : "已移除 Desk Notifier";

    /// <summary>沒有刪掉的，一行一個，例如「密碼：Windows 認證管理員」。</summary>
    public IReadOnlyList<string> Failures => IsDone ? [.. _result!.Failures.Select(f => $"{f.What}：{f.Where}")] : [];

    /// <summary>免安裝版的資料夾留著的原因。沒有留是 null。</summary>
    public string? KeptFolders => IsDone && _result!.KeptFolders.Count > 0 ? $"資料夾裡有你自己的檔案，所以留著：{string.Join('、', _result.KeptFolders)}" : null;

    /// <summary>顯示之後手動清掉的步驟。</summary>
    public bool ShowsSteps => IsDone && _keepsData;

    /// <summary>之後手動清掉的步驟。</summary>
    public IReadOnlyList<ManualStep> Steps => ShowsSteps ? _steps : [];

    /// <summary>步驟要在哪裡執行。</summary>
    public string StepsIntro => ManualSteps.Intro;

    /// <summary>步驟存在哪個檔案。存不進去是 null，畫面上還是看得到步驟。</summary>
    public string? StepsSavedText => ShowsSteps && _stepsSaved ? $"步驟也存在 {_stepsFile}" : null;

    /// <summary>完整移除前要再問一次。保留設定的話不用問，是 null。</summary>
    internal ConfirmViewModel? Question
    {
        get
        {
            if (_keepsData) return null;
            var what = _connections.Count == 0 ? "設定" : $"下面 {_connections.Count} 組連線的設定";
            var other = _otherCopy is null ? "" : $"\n\n另一份 Desk Notifier 也會失去這些設定：{_otherCopy}";
            return new("要全部刪除嗎？", $"{what}、密碼和收到的通知都會刪除，刪除後救不回來。{other}", "全部刪除") { Points = _connections };
        }
    }

    /// <summary>開始移除，或把上次沒刪掉的再刪一次。</summary>
    internal async Task RemoveAsync()
    {
        if (_isRemoving) return;
        _isRemoving = true;
        Refresh();
        try
        {
            _result = await _remove(_keepsData);
            if (_result.CouldClose && _keepsData) _stepsSaved = await TrySaveStepsAsync();
        }
        finally
        {
            _isRemoving = false;
            Refresh();
        }
    }

    private async Task<bool> TrySaveStepsAsync()
    {
        try
        {
            await File.WriteAllTextAsync(_stepsFile, ManualSteps.ToText(_steps));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 從來沒有啟動過的話沒有資料資料夾，也沒有東西要清
            return false;
        }
    }

    // 空字串代表全部的屬性都可能變了
    private void Refresh() => OnPropertyChanged(string.Empty);
}
