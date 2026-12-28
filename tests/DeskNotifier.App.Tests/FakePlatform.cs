using DeskKit.Platform;
using DeskKit.UI;
using DeskKit.Updates;

namespace DeskNotifier.App.Tests;

/// <summary>假的開機啟動，記下每一次 <see cref="Set"/>。測試不能動到這台電腦真的開機啟動設定。</summary>
internal sealed class FakeStartup : IStartupRegistration
{
    private readonly List<bool> _sets = [];
    private bool _isEnabled;

    public bool IsEnabled
    {
        get => ReadFailure is { } failure ? throw failure : _isEnabled;
        set => _isEnabled = value;
    }

    /// <summary>不是 null 的話，讀 <see cref="IsEnabled"/> 丟這個例外。</summary>
    public Exception? ReadFailure { get; set; }

    /// <summary>不是 null 的話，<see cref="Set"/> 丟這個例外，什麼都不改。</summary>
    public Exception? Failure { get; set; }

    public IReadOnlyList<bool> Sets
    {
        get
        {
            lock (_sets) return [.. _sets];
        }
    }

    public void Set(bool isEnabled)
    {
        if (Failure is { } failure) throw failure;
        lock (_sets) _sets.Add(isEnabled);
        IsEnabled = isEnabled;
    }
}

/// <summary>假的選擇檔案視窗，測試不能打開真的視窗。讀檔時給 <see cref="ToRead"/>，寫入的內容記下來。</summary>
internal sealed class FakeFilePicker : IFilePicker
{
    /// <summary>使用者選的檔案內容，null 代表按了取消。</summary>
    public string? ToRead { get; set; }

    /// <summary>讀二進位檔時使用者選的檔案內容，null 代表按了取消。</summary>
    public byte[]? ToReadBytes { get; set; }

    /// <summary>不是 null 的話，讀檔時丟這個例外。</summary>
    public Exception? ReadFailure { get; set; }

    /// <summary>不是 null 的話，寫檔時丟這個例外。</summary>
    public Exception? WriteFailure { get; set; }

    /// <summary>寫檔時使用者按了取消。</summary>
    public bool CancelsWriting { get; set; }

    /// <summary>每一次寫入的建議檔名和內容。</summary>
    public List<(string Name, string Text)> Written { get; } = [];

    public Task<string?> ReadTextAsync() => ReadFailure is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(ToRead);

    /// <summary>不是 null 的話，讀二進位檔要等這個 task 完成，像使用者還開著選擇檔案的視窗。</summary>
    public Task? ReadGate { get; set; }

    public async Task<byte[]?> ReadBytesAsync()
    {
        if (ReadGate is { } gate) await gate;
        if (ReadFailure is { } failure) throw failure;
        return ToReadBytes;
    }

    public Task<bool> WriteTextAsync(string suggestedName, string text)
    {
        if (WriteFailure is { } failure) return Task.FromException<bool>(failure);
        if (CancelsWriting) return Task.FromResult(false);
        Written.Add((suggestedName, text));
        return Task.FromResult(true);
    }
}

/// <summary>假的電腦醒來通知，由測試決定什麼時候醒來。</summary>
internal sealed class FakeWakeMonitor : IWakeMonitor
{
    public event Action? CameBack;

    public void ComeBack() => CameBack?.Invoke();

    public void Dispose()
    {
    }
}

/// <summary>假的主程式安裝元件。測試不能真的用 Velopack 換掉這台電腦的程式。</summary>
/// <remarks>真的那一份由 Velopack 經過 HostUpdateSource 下載，這一份不連網路，準備好就是下載好。</remarks>
internal sealed class FakeHostInstaller : IHostInstaller
{
    public Version? Pending { get; set; }

    public Version? LatestLocalFull { get; set; }

    /// <summary>有的話，準備新版時等它完成，當作還在下載。</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>開始準備新版了。</summary>
    public bool IsPreparing { get; private set; }

    /// <summary>有的話，準備新版時丟出這個例外，當作下載或準備失敗。</summary>
    public Exception? Failure { get; set; }

    public async Task PrepareAsync(Version target, CancellationToken cancel)
    {
        IsPreparing = true;
        if (Hold is { } hold) await hold.Task.WaitAsync(cancel);
        if (Failure is { } failure) throw failure;
        Pending = target;
    }
}
