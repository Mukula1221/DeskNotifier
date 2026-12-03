using System.Text;
using System.Text.RegularExpressions;

namespace DeskNotifier.Probe;

public enum CheckOutcome { Passed, Failed, Info }

public sealed record CheckResult(string Name, CheckOutcome Outcome, string Detail);

public sealed class ProbeReport
{
    private const string Mask = "<已遮蔽>";

    private readonly List<CheckResult> _results = [];
    private readonly HashSet<string> _sensitiveValues = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CheckResult> Results => _results;

    public bool AllPassed => _results.All(r => r.Outcome != CheckOutcome.Failed);

    public void Hide(string sensitiveValue)
    {
        if (!string.IsNullOrWhiteSpace(sensitiveValue))
        {
            _sensitiveValues.Add(sensitiveValue);
        }
    }

    public void Add(string name, CheckOutcome outcome, string detail) =>
        _results.Add(new CheckResult(name, outcome, detail));

    public string Render()
    {
        var text = new StringBuilder();
        foreach (var result in _results)
        {
            text.AppendLine($"[{Label(result.Outcome)}] {result.Name}：{HideSensitiveValues(result.Detail)}");
        }

        return text.ToString();
    }

    private string HideSensitiveValues(string detail)
    {
        if (_sensitiveValues.Count == 0)
        {
            return detail;
        }

        // 長的排前面，不然帳號會先被換掉，留下 email 後半段的網域
        var pattern = string.Join('|', _sensitiveValues.OrderByDescending(v => v.Length).Select(Regex.Escape));
        return Regex.Replace(detail, pattern, Mask, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string Label(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Passed => "通過",
        CheckOutcome.Failed => "失敗",
        _ => "資訊",
    };
}
