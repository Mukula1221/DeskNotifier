using DeskKit.Core.Secrets;

namespace DeskNotifier.Core.Tests;

/// <summary>放在記憶體裡的密碼庫，可以模擬密碼太長，也可以讓別的執行緒讀密碼時卡住。</summary>
internal sealed class TestSecretStore : ISecretStore
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _released = new(initialState: true);
    private volatile string? _heldPrefix;
    private int _readsLeft;

    /// <summary>超過這個長度就丟 <see cref="ArgumentException"/>，訊息裡故意放密碼，看主程式會不會顯示出來。</summary>
    public int MaxLength { get; set; } = int.MaxValue;

    /// <summary>寫這些名稱的密碼時丟 <see cref="IOException"/>，像密碼庫出錯。</summary>
    public Func<string, bool> FailsToWrite { get; set; } = _ => false;

    /// <summary>
    /// 刪這些名稱的密碼時丟 <see cref="IOException"/>，像密碼庫出錯。
    /// <see cref="DeleteStartingWith"/> 一筆一筆刪，刪到這些名稱時丟，前面的已經刪掉，和 Windows 認證管理員一樣。
    /// </summary>
    public Func<string, bool> FailsToDelete { get; set; } = _ => false;

    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_gate) return [.. _values.Keys];
        }
    }

    public string? Read(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_heldPrefix is { } prefix && name.StartsWith(prefix, StringComparison.Ordinal) && Interlocked.Decrement(ref _readsLeft) < 0)
            _released.Wait(Patience);

        lock (_gate) return _values.GetValueOrDefault(name);
    }

    public void Write(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > MaxLength) throw new ArgumentException($"密碼太長：{value}", nameof(value));
        if (FailsToWrite(name)) throw new IOException("密碼庫寫不進去");
        lock (_gate) _values[name] = value;
    }

    public void Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (FailsToDelete(name)) throw new IOException("密碼庫刪不掉這個密碼");
        lock (_gate) _values.Remove(name);
    }

    public void DeleteStartingWith(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        lock (_gate)
        {
            foreach (var name in _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList())
            {
                if (FailsToDelete(name)) throw new IOException("密碼庫刪不掉這個密碼");
                _values.Remove(name);
            }
        }
    }

    /// <summary>
    /// 之後讀名稱開頭是 <paramref name="prefix"/> 的密碼，前 <paramref name="allowedReads"/> 次照常，再來的會等到 <see cref="Release"/>。
    /// 用次數不用執行緒來分：await 之後，背景的工作可能剛好排到測試原本的執行緒上。
    /// </summary>
    public void Hold(string prefix, int allowedReads = 0)
    {
        Volatile.Write(ref _readsLeft, allowedReads);
        _released.Reset();
        _heldPrefix = prefix;
    }

    public void Release()
    {
        _heldPrefix = null;
        _released.Set();
    }
}
