using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DeskNotifier.App.Tests;

/// <summary>扁平按鈕的顏色和對齊用 DeskKit 的 <c>accent</c>、<c>flush</c>，畫面裡不另外寫。</summary>
public sealed partial class FlatButtonTests
{
    // 別的測試同時在執行，可能在自己的 bin 裡暫時放讀不到的資料夾，碰到了要跳過
    private static readonly EnumerationOptions AllFolders = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    // 每個畫面各寫一份的話，改顏色或對齊時會漏改。DeskKit 那邊由 DeskKit 自己的測試檢查
    [Fact]
    public void NoViewRedefinesFlatButtons()
    {
        var root = HeadlessApp.RepoRoot();
        var files = Directory.EnumerateFiles(root, "*.axaml", AllFolders)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.Contains(files, f => f.EndsWith("PluginsView.axaml", StringComparison.Ordinal));

        var redefined = files
            .SelectMany(f => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName == "Style")
                .Where(s => FlatButton().IsMatch((string?)s.Attribute("Selector") ?? "") && !IsNoticeSpacing(s))
                .Select(s => $"{Path.GetRelativePath(root, f)}：{(string?)s.Attribute("Selector")}"))
            .ToList();

        Assert.True(redefined.Count == 0, $"這些樣式要改用 DeskKit 的 class：{Environment.NewLine}{string.Join(Environment.NewLine, redefined)}");
    }

    // 通知列的按鈕只和文字隔開，不改樣子
    private static bool IsNoticeSpacing(XElement style) =>
        (string?)style.Attribute("Selector") == "Border.notice Button.flat"
        && style.Elements().All(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "Margin");

    // 只認 Button.flat 這個 class，不認 Button.flatter 這種名字
    [GeneratedRegex(@"(^|[\s>,])Button\.flat(?![\w-])")]
    private static partial Regex FlatButton();
}
