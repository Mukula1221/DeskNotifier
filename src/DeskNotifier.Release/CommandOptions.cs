namespace DeskNotifier.Release;

/// <summary>發布工具一個指令後面的參數，例如 <c>--key signing.pem --publish</c>。</summary>
internal sealed class CommandOptions
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

    private CommandOptions()
    {
    }

    /// <param name="args">指令後面的參數。</param>
    /// <param name="values">後面要接值的，例如 <c>--key</c>。</param>
    /// <param name="flags">後面沒有值的，例如 <c>--publish</c>。</param>
    /// <returns>有不認得的參數，或後面該有值卻沒有的話是 null，這時候要印用法。</returns>
    public static CommandOptions? Parse(IReadOnlyList<string> args, IReadOnlyCollection<string> values, IReadOnlyCollection<string> flags)
    {
        var options = new CommandOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (flags.Contains(name))
            {
                options._flags.Add(name);
            }
            else if (values.Contains(name) && i + 1 < args.Count)
            {
                if (!options._values.TryGetValue(name, out var given)) options._values[name] = given = [];
                given.Add(args[++i]);
            }
            else
            {
                return null;
            }
        }

        return options;
    }

    /// <summary>參數的值，沒有給是 null，給了好幾次是最後一次的。</summary>
    public string? Value(string name) => Values(name).LastOrDefault();

    /// <summary>可以給好幾次的參數，照給的順序。</summary>
    public IReadOnlyList<string> Values(string name) => _values.TryGetValue(name, out var given) ? given : [];

    public bool Has(string flag) => _flags.Contains(flag);
}
