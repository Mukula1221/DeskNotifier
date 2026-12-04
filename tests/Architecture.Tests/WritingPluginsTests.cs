using System.Text.RegularExpressions;

namespace Architecture.Tests;

/// <summary>
/// docs/writing-plugins.md 的 C# 要和 tests/DeskNotifier.Core.Tests/WritingPlugins 的檔案一模一樣。
/// 那裡的檔案有編譯也有執行，所以改了約定之後，文件不會教人寫不能用的程式。
/// </summary>
public class WritingPluginsTests
{
    [Fact]
    public void Examples_AreCompiledCode()
    {
        var root = DependencyTests.RepoRoot();
        var document = File.ReadAllText(Path.Combine(root, "docs", "writing-plugins.md")).ReplaceLineEndings("\n");
        var compiled = Directory.GetFiles(Path.Combine(root, "tests", "DeskNotifier.Core.Tests", "WritingPlugins"), "*.cs")
            .Order(StringComparer.Ordinal).Select(f => File.ReadAllText(f).ReplaceLineEndings("\n"));

        var examples = Regex.Matches(document, "^```(csharp|cs|c#)\n(?<code>.*?)^```$", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase)
            .Select(m => m.Groups["code"].Value);

        Assert.Equal(compiled, examples);
    }
}
