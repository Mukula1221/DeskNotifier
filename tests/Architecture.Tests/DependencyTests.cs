using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Architecture.Tests;

public class DependencyTests
{
    internal sealed record Allowed(string[] Projects, string[] Packages);

    // 表裡列了還沒建立的專案是故意的：只檢查 src/ 底下真的存在的專案
    internal static readonly Dictionary<string, Allowed> Table = new()
    {
        ["DeskNotifier.PluginSdk"] = new(["DeskKit.Forms"], []),
        ["DeskNotifier.PluginSdk.Testing"] = new(["DeskNotifier.PluginSdk"], []),
        ["DeskNotifier.PluginProtocol"] = new(["DeskNotifier.PluginSdk", "DeskKit.Forms"], []),
        ["DeskNotifier.PluginHost"] = new(["DeskNotifier.PluginProtocol", "DeskNotifier.PluginSdk", "DeskKit.Core", "DeskKit.Forms"], ["SkiaSharp"]),
        ["DeskNotifier.Core"] = new(["DeskNotifier.PluginSdk", "DeskNotifier.PluginProtocol", "DeskKit.Core"], ["Markdig", "System.IO.Hashing"]),
        ["DeskNotifier.Release"] = new(["DeskNotifier.Core", "DeskNotifier.PluginSdk", "DeskKit.Core", "DeskKit.Forms", "DeskKit.Updates"], []),
        ["DeskNotifier.App"] = new(
            ["DeskNotifier.Core", "DeskNotifier.PluginHost", "DeskNotifier.PluginProtocol", "DeskNotifier.PluginSdk", "DeskKit.Core", "DeskKit.Forms", "DeskKit.Platform", "DeskKit.UI", "DeskKit.Updates"],
            ["Avalonia.Controls.WebView", "Avalonia.Desktop", "CommunityToolkit.Mvvm", "Velopack"]),
    };

    private static readonly Regex FixedVersion = new(@"^\d+(\.\d+){1,3}$", RegexOptions.Compiled);

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DeskNotifier.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("找不到 DeskNotifier.slnx，無法定位 repo 根目錄。");
    }

    // 別的測試同時在執行，可能在自己的 bin 裡暫時放讀不到的資料夾，碰到了要跳過，不能失敗
    private static readonly EnumerationOptions AllFolders = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    internal static IEnumerable<string> FilesIn(string folder) =>
        !Directory.Exists(Path.Combine(RepoRoot(), folder))
            ? []
            : Directory.EnumerateFiles(Path.Combine(RepoRoot(), folder), "*", AllFolders)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                         && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    private static IEnumerable<string> ProductProjectFiles() => FilesIn("src").Where(f => f.EndsWith(".csproj"));

    // 回傳這個專案違反表格的地方，沒問題就是空的
    internal static IReadOnlyList<string> FindViolations(string projectName, string csprojXml)
    {
        if (!Table.TryGetValue(projectName, out var allowed))
            return [$"{projectName} 不在 DependencyTests 的表格裡，新增專案要先登記它可以用什麼。"];

        var doc = XDocument.Parse(csprojXml);
        var problems = new List<string>();

        foreach (var r in doc.Descendants("ProjectReference"))
        {
            var include = (string?)r.Attribute("Include") ?? "";
            var name = Path.GetFileNameWithoutExtension(include.Replace('\\', '/'));
            if (!allowed.Projects.Contains(name))
                problems.Add($"{projectName} 不可以參考專案 {name}");
        }

        foreach (var r in doc.Descendants("PackageReference"))
        {
            var name = (string?)r.Attribute("Include") ?? "";
            if (!allowed.Packages.Contains(name))
                problems.Add($"{projectName} 不可以安裝套件 {name}");
        }

        return problems;
    }

    private static IEnumerable<XElement> Packages(string xml) =>
        XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName is "PackageVersion" or "PackageReference");

    // 回傳版本寫得不固定的套件。專案裡的 PackageReference 沒有版本的話，用的是 Directory.Packages.props 的
    internal static IReadOnlyList<string> FindFloatingVersions(string xml) =>
        Packages(xml)
            .Select(p => (Name: (string?)p.Attribute("Include") ?? "", Version: (string?)p.Attribute("Version"), IsVersion: p.Name.LocalName == "PackageVersion"))
            .Where(p => p.IsVersion || p.Version is not null)
            .Where(p => !FixedVersion.IsMatch(p.Version ?? ""))
            .Select(p => $"{p.Name} 的版本 \"{p.Version}\" 不是固定版本")
            .ToList();

    internal static IReadOnlyList<string> FindDeskKitPackages(string xml) =>
        Packages(xml).Select(p => (string?)p.Attribute("Include") ?? "")
            .Where(name => name.StartsWith("DeskKit", StringComparison.OrdinalIgnoreCase)).ToList();

    private static List<string> ProjectAndPackageFiles() =>
    [
        Path.Combine(RepoRoot(), "Directory.Packages.props"),
        .. new[] { "src", "tests", "samples", "probe" }.SelectMany(FilesIn).Where(f => Path.GetExtension(f) is ".csproj" or ".props" or ".targets"),
    ];

    [Fact]
    public void EveryProject_UsesOnlyWhatItMay()
    {
        var files = ProductProjectFiles().ToList();
        Assert.NotEmpty(files);

        // 沒登記的專案由 EveryProject_IsInTheTable 負責回報
        var problems = files
            .Where(f => Table.ContainsKey(Path.GetFileNameWithoutExtension(f)))
            .SelectMany(f => FindViolations(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)))
            .ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void EveryProject_IsInTheTable()
    {
        var files = ProductProjectFiles().ToList();
        Assert.NotEmpty(files);

        var missing = files.Select(Path.GetFileNameWithoutExtension).Where(n => !Table.ContainsKey(n!)).ToList();

        Assert.True(missing.Count == 0, $"這些專案沒有登記在表格裡：{string.Join("、", missing)}");
    }

    [Fact]
    public void Check_CatchesAForbiddenProjectReference()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><ProjectReference Include="..\..\..\deskkit\src\DeskKit.Core\DeskKit.Core.csproj" /></ItemGroup>
            </Project>
            """;

        var problems = FindViolations("DeskNotifier.PluginSdk", xml);

        Assert.Single(problems);
        Assert.Contains("DeskKit.Core", problems[0]);
    }

    [Fact]
    public void Check_CatchesAForbiddenPackage()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><PackageReference Include="xunit.v3" /></ItemGroup>
            </Project>
            """;

        var problems = FindViolations("DeskNotifier.PluginSdk.Testing", xml);

        Assert.Single(problems);
        Assert.Contains("xunit.v3", problems[0]);
    }

    [Fact]
    public void Check_AcceptsWhatTheTableAllows()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="../DeskNotifier.Core/DeskNotifier.Core.csproj" />
                <ProjectReference Include="../../../deskkit/src/DeskKit.UI/DeskKit.UI.csproj" />
                <PackageReference Include="Avalonia.Desktop" />
              </ItemGroup>
            </Project>
            """;

        Assert.Empty(FindViolations("DeskNotifier.App", xml));
    }

    [Fact]
    public void Check_RejectsAProjectThatIsNotInTheTable()
    {
        Assert.Single(FindViolations("DeskNotifier.Unlisted", "<Project />"));
    }

    // probe 不用 Directory.Packages.props，版本寫在各自的 csproj
    [Fact]
    public void Packages_HaveFixedVersions()
    {
        var files = ProjectAndPackageFiles();
        Assert.Contains(files, f => f.EndsWith("ShellTrial.csproj"));

        var problems = files.SelectMany(f => FindFloatingVersions(File.ReadAllText(f)).Select(p => $"{Path.GetFileName(f)}：{p}")).ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("1.*")]
    [InlineData("[1.0,2.0)")]
    [InlineData("1.0.0-preview.1")]
    [InlineData("")]
    public void FixedVersionCheck_CatchesFloatingVersions(string version)
    {
        var xml = $"""<Project><ItemGroup><PackageVersion Include="X" Version="{version}" /></ItemGroup></Project>""";

        Assert.Single(FindFloatingVersions(xml));
        Assert.Single(FindFloatingVersions(xml.Replace("PackageVersion", "PackageReference")));
    }

    // nuget.org 上的 DeskKit 還不是我們的，裝了可能會執行到別人放的程式
    [Fact]
    public void DeskKit_IsNeverInstalledAsAPackage()
    {
        var hits = ProjectAndPackageFiles()
            .SelectMany(f => FindDeskKitPackages(File.ReadAllText(f)).Select(name => $"{Path.GetFileName(f)} 用套件安裝 {name}，要改成參考 ../deskkit 的專案"))
            .ToList();

        Assert.True(hits.Count == 0, string.Join(Environment.NewLine, hits));
    }

    [Theory]
    [InlineData("""<PackageReference Include="DeskKit.Forms" />""")]
    [InlineData("""<PackageVersion Include="deskkit.core" Version="0.1.0" />""")]
    public void DeskKitCheck_CatchesAPackage(string element)
    {
        Assert.Single(FindDeskKitPackages($"<Project><ItemGroup>{element}</ItemGroup></Project>"));
    }

    // MSBuild 編譯 solution 時，沒有列在裡面的專案一律用 Debug。漏掉的話，Release 版會用到 Debug 的 DeskKit
    [Fact]
    public void EveryDeskKitProjectInUse_IsInTheSolution_AndInTheCheck()
    {
        var inUse = FilesIn("src")
            .Where(f => f.EndsWith(".csproj"))
            .SelectMany(f => XDocument.Load(f).Descendants("ProjectReference").Select(r => Path.GetFullPath((string)r.Attribute("Include")!, Path.GetDirectoryName(f)!)))
            .Where(f => Path.GetFileName(f).StartsWith("DeskKit."))
            .Distinct().ToList();
        Assert.NotEmpty(inUse);

        var listed = XDocument.Load(Path.Combine(RepoRoot(), "DeskNotifier.slnx")).Descendants("Project")
            .Select(p => Path.GetFullPath((string)p.Attribute("Path")!, RepoRoot())).ToList();

        Assert.All(inUse, project => Assert.Contains(project, listed));

        // 沒有列在這裡的，旁邊的 deskkit 太舊時就看不到說明
        var checkedBeforeBuilding = XDocument.Load(Path.Combine(RepoRoot(), "Directory.Build.targets")).Descendants("NeededDeskKit").Select(n => (string?)n.Attribute("Include"));
        Assert.Equal(inUse.Select(Path.GetFileNameWithoutExtension).Order(), checkedBeforeBuilding.Order());
    }
}
