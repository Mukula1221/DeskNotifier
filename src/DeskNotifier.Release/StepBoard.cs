namespace DeskNotifier.Release;

/// <summary>發布時的畫面：一步一行，寫第幾步、名稱、結果、花多久。正在做的那一行每秒更新經過的時間。</summary>
/// <param name="output">畫面。</param>
/// <param name="time">算經過的時間。</param>
/// <param name="isLive">可以回到行首重寫同一行。輸出被導到檔案時不行，做完才印那一行。</param>
internal sealed class StepBoard(TextWriter output, TimeProvider time, bool isLive)
{
    private const int NumberWidth = 5;
    private const int NameWidth = 18;
    private const int ResultWidth = 8;

    private readonly Lock _lock = new();
    private Row? _running;

    /// <summary>有步驟失敗過，原因已經寫在畫面上了。</summary>
    public bool HasFailure { get; private set; }

    /// <summary>不屬於哪一步的字，前面不縮排。</summary>
    public void WriteLine(string text = "")
    {
        lock (_lock)
        {
            if (isLive && _running is { } row) output.Write($"\r{new string(' ', row.Width)}\r");
            output.WriteLine(text);
        }
    }

    /// <summary>和步驟的名稱對齊的一行，例如失敗的原因。</summary>
    public void Note(string label, string text) => WriteLine($"{Indent}{Pad(label, 10)}{text.ReplaceLineEndings(Environment.NewLine + Indent + new string(' ', 10))}");

    /// <summary>上次做完的步驟。</summary>
    public void AlreadyDone(int number, int of, string name) => WriteLine($"{Number(number, of)}  {Pad(name, NameWidth)}已完成");

    /// <summary>開始一步。</summary>
    /// <param name="number">第幾步。是重試的話是 null，不寫數字。</param>
    /// <param name="of">總共幾步。</param>
    /// <param name="name">步驟的名稱，或「自動重試」。</param>
    public Row Start(int? number, int of, string name) => new(this, $"{(number is { } n ? $"{Number(n, of)}  " : Indent)}{Pad(name, NameWidth)}");

    /// <summary>中文字佔兩格，用字數補空白會對不齊。</summary>
    public static string Pad(string text, int width) => text + new string(' ', Math.Max(1, width - CountCells(text)));

    private static string Indent => new(' ', NumberWidth + 2);

    private static string Number(int number, int of) => $"{number}/{of}".PadLeft(NumberWidth);

    private static int CountCells(string text) => text.Sum(c => c >= 0x1100 ? 2 : 1);

    /// <summary>正在做的一步。</summary>
    internal sealed class Row
    {
        private readonly StepBoard _board;
        private readonly string _start;
        private readonly long _began;
        private readonly ITimer? _timer;
        private bool _isOver;

        public Row(StepBoard board, string start)
        {
            (_board, _start, _began) = (board, start, board.Time.GetTimestamp());
            if (!board.IsLive) return;
            board._running = this;
            Show("執行中", ends: false);
            _timer = board.Time.CreateTimer(_ => Show("執行中", ends: false), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        /// <summary>這一行佔幾格。</summary>
        public int Width => CountCells(_start) + ResultWidth + 5;

        public void Done() => End("完成");

        public void Failed()
        {
            _board.HasFailure = true;
            End("失敗");
        }

        private void End(string result)
        {
            _timer?.Dispose();
            Show(result, ends: true);
        }

        private void Show(string result, bool ends)
        {
            lock (_board._lock)
            {
                // 計時器可能在做完的同時又響一次，不能蓋掉結果
                if (_isOver) return;
                _isOver = ends;
                if (ends) _board._running = null;
                var elapsed = _board.Time.GetElapsedTime(_began);
                var line = $"{_start}{Pad(result, ResultWidth)}{(int)elapsed.TotalMinutes,2}:{elapsed.Seconds:00}";
                _board.Output.Write(_board.IsLive ? $"\r{line}" : line);
                if (ends) _board.Output.WriteLine();
            }
        }
    }

    private TextWriter Output => output;

    private TimeProvider Time => time;

    private bool IsLive => isLive;
}
