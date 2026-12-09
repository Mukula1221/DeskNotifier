using DeskKit.Core.Toasts;

namespace DeskNotifier.Core.Tests;

/// <summary>假的系統通知，記錄畫面上有哪些、跳過幾次。規則照 <see cref="IToastService"/> 的說明。</summary>
internal sealed class FakeToastService : IToastService
{
    private readonly object _gate = new();
    private readonly List<Toast> _visible = [];
    private readonly List<string> _calls = [];
    private int _shownCount;

    public event Action<string>? Clicked;

    public event Action<string, string>? ButtonClicked;

    /// <summary>目前畫面上的通知，最近跳的在最後。</summary>
    public IReadOnlyList<Toast> Visible
    {
        get
        {
            lock (_gate) return [.. _visible];
        }
    }

    /// <summary>曾經跳過幾次。換掉內容也算，因為 Windows 會再跳一次。</summary>
    public int ShownCount
    {
        get
        {
            lock (_gate) return _shownCount;
        }
    }

    /// <summary>照順序的每一次呼叫，例如 <c>show item|mail|1</c>、<c>withdraw item|mail|1</c>。</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    /// <summary>每次呼叫之前執行，參數和 <see cref="Calls"/> 一樣。測試用來丟例外或拖時間。</summary>
    public Action<string>? BeforeCall { get; set; }

    public void Show(Toast toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        ArgumentException.ThrowIfNullOrEmpty(toast.Id);
        ArgumentNullException.ThrowIfNull(toast.Title);
        ArgumentNullException.ThrowIfNull(toast.Body);

        BeforeCall?.Invoke($"show {toast.Id}");
        lock (_gate)
        {
            _calls.Add($"show {toast.Id}");
            _shownCount++;
            _visible.RemoveAll(t => t.Id == toast.Id);
            _visible.Add(toast);
        }
    }

    public void Withdraw(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);

        BeforeCall?.Invoke($"withdraw {id}");
        lock (_gate)
        {
            _calls.Add($"withdraw {id}");
            _visible.RemoveAll(t => t.Id == id);
        }
    }

    /// <summary>使用者點了一則，可以是這次沒有跳過的，例如上次執行留下的。</summary>
    public void Click(string id)
    {
        lock (_gate) _visible.RemoveAll(t => t.Id == id);
        Clicked?.Invoke(id);
    }

    /// <summary>使用者按了一則通知上的按鈕，可以是這次沒有跳過的通知或按鈕。</summary>
    public void ClickButton(string id, string button)
    {
        lock (_gate) _visible.RemoveAll(t => t.Id == id);
        ButtonClicked?.Invoke(id, button);
    }
}
