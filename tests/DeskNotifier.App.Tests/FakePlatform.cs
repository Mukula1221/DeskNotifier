using DeskKit.Platform;

namespace DeskNotifier.App.Tests;

/// <summary>假的開機啟動，記下每一次 <see cref="Set"/>。測試不能動到這台電腦真的開機啟動設定。</summary>
internal sealed class FakeStartup : IStartupRegistration
{
    private readonly List<bool> _sets = [];

    public bool IsEnabled { get; set; }

    public IReadOnlyList<bool> Sets
    {
        get
        {
            lock (_sets) return [.. _sets];
        }
    }

    public void Set(bool isEnabled)
    {
        lock (_sets) _sets.Add(isEnabled);
        IsEnabled = isEnabled;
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
