using System.Text.Json;
using System.Xml.Linq;

namespace Architecture.Tests;

/// <summary>
/// 安全相關的編譯設定不能被關掉：有已知漏洞的套件要讓編譯失敗，套件只能從 nuget.org 來，大家用同一版的 SDK，編譯時不送統計給 Avalonia。
/// 關掉之後編譯照樣成功，沒有人會發現，所以用測試檢查。
/// </summary>
public class BuildSettingsTests
{
    private const string NugetOrg = "https://api.nuget.org/v3/index.json";

    // 每一個都要和這裡一樣。任何地方寫了別的值，都算關掉
    private static readonly Dictionary<string, string> Required = new()
    {
        ["TreatWarningsAsErrors"] = "true", ["NuGetAudit"] = "true", ["NuGetAuditMode"] = "all", ["NuGetAuditLevel"] = "low",
        // PluginSdk 用到的 DeskKit.Forms 還沒有人發布，現在打包出來的裝不起來，或裝到別人的。要發布時再打開
        ["IsPackable"] = "false",
    };

    // 這些可以放過特定的警告，NU1901 到 NU1904 是有漏洞的套件
    private static readonly string[] WarningLists = ["NoWarn", "WarningsNotAsErrors", "MSBuildWarningsAsMessages", "MSBuildWarningsNotAsErrors"];

    [Fact]
    public void Repo_KeepsTheSecuritySettings()
    {
        var problems = FindProblems(Files());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // 拿真正的檔案，一次改壞一個地方。要改的文字不見了也算失敗，不然這個測試會什麼都沒檢查
    [Theory]
    [InlineData("Directory.Build.props", "<NuGetAudit>true</NuGetAudit>", "<NuGetAudit>false</NuGetAudit>")]
    [InlineData("Directory.Build.props", "<NuGetAudit>true</NuGetAudit>", "")]
    [InlineData("Directory.Build.props", "<NuGetAudit>true</NuGetAudit>", "<NuGetAudit Condition=\"'$(X)' != ''\">true</NuGetAudit>")]
    [InlineData("Directory.Build.props", "<NuGetAuditMode>all</NuGetAuditMode>", "<NuGetAuditMode>direct</NuGetAuditMode>")]
    [InlineData("Directory.Build.props", "<NuGetAuditLevel>low</NuGetAuditLevel>", "<NuGetAuditLevel>critical</NuGetAuditLevel>")]
    [InlineData("Directory.Build.props", "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", "<TreatWarningsAsErrors>false</TreatWarningsAsErrors>")]
    [InlineData("Directory.Build.props", "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", "")]
    [InlineData("Directory.Build.props", "<Nullable>enable</Nullable>", "<Nullable>enable</Nullable><NoWarn>$(NoWarn);NU1903</NoWarn>")]
    [InlineData("Directory.Build.props", "<IsPackable>false</IsPackable>", "")]
    [InlineData("src/DeskNotifier.PluginSdk/DeskNotifier.PluginSdk.csproj", "<PropertyGroup>", "<PropertyGroup><IsPackable>true</IsPackable>")]
    [InlineData("tests/Architecture.Tests/Architecture.Tests.csproj", "<PropertyGroup>", "<PropertyGroup><TreatWarningsAsErrors>false</TreatWarningsAsErrors>")]
    [InlineData("probe/ConnectionProbe/ConnectionProbe.csproj", "<PropertyGroup>", "<PropertyGroup><WarningsNotAsErrors>NU1901;NU1902</WarningsNotAsErrors>")]
    [InlineData("probe/Directory.Packages.props", "<PropertyGroup>", "<PropertyGroup><NuGetAudit>false</NuGetAudit>")]
    [InlineData("Directory.Packages.props", "<ItemGroup>", "<ItemGroup><NuGetAuditSuppress Include=\"https://github.com/advisories/GHSA-x\" />")]
    [InlineData("Directory.Build.targets", "<Target Name=\"AvaloniaStats\" />", "<PropertyGroup><NuGetAuditLevel>high</NuGetAuditLevel></PropertyGroup>")]
    // 沒有 clear 的話，會加上每台電腦自己的套件來源，例如公司內部的
    [InlineData("nuget.config", "<clear />", "")]
    [InlineData("nuget.config", "<clear />", "<add key=\"other\" value=\"https://example.com/index.json\" /><clear />")]
    [InlineData("nuget.config", "</packageSources>", "<add key=\"other\" value=\"https://example.com/index.json\" /></packageSources>")]
    [InlineData("nuget.config", NugetOrg, "https://example.com/v3/index.json")]
    [InlineData("nuget.config", "<package pattern=\"*\" />", "")]
    [InlineData("nuget.config", "<packageSourceMapping>", "<auditSources><clear /></auditSources><packageSourceMapping>")]
    [InlineData("global.json", "\"version\": \"10.0.100\"", "\"version\": \"11.0.100\"")]
    [InlineData("global.json", "\"rollForward\": \"latestFeature\"", "\"rollForward\": \"latestMajor\"")]
    [InlineData("global.json", "\"sdk\"", "\"other\"")]
    public void Check_CatchesSettingsThatAreTurnedOff(string file, string from, string to)
    {
        var files = Files();
        var broken = files[file].Replace(from, to);
        Assert.NotEqual(files[file], broken);

        files[file] = broken;

        Assert.Contains(FindProblems(files), p => p.StartsWith(file, StringComparison.Ordinal));
    }

    [Theory]
    // 裡面的資料夾有自己的 nuget.config，就會用那一個的來源
    [InlineData("tests/nuget.config", "<configuration />")]
    [InlineData("probe/ShellTrial/NuGet.Config", "<configuration />")]
    // MSBuild 找到最近的一個就停，沒有接著用上層的話，上面的設定全部沒有作用
    [InlineData("src/Directory.Build.props", "<Project />")]
    [InlineData("probe/Directory.Build.targets", "<Project />")]
    // 命令列給的值比專案檔裡的優先
    [InlineData("Directory.Build.rsp", "-p:NuGetAudit=false")]
    [InlineData(".github/workflows/ci.yml", "run: dotnet build -p:TreatWarningsAsErrors=false")]
    public void Check_CatchesFilesThatReplaceTheSettings(string file, string content)
    {
        var files = Files();
        files[file] = content;

        Assert.Contains(FindProblems(files), p => p.StartsWith(file, StringComparison.Ordinal));
    }

    // solution 裡有 ../deskkit 的專案，那邊的 IsPackable 不歸這裡管
    [Fact]
    public void PackingTheSolution_OnlyExplainsThatThereIsNothingToPack()
    {
        var targets = XDocument.Load(Path.Combine(DependencyTests.RepoRoot(), "Directory.Solution.targets")).Descendants("Target");

        var pack = Assert.Single(targets, t => (string?)t.Attribute("Name") == "Pack");
        Assert.Equal(["Message"], pack.Elements().Select(task => task.Name.LocalName));
    }

    /// <summary>升級 Avalonia 之後，編譯時送統計的 target 換了名稱或多了一個，這裡會失敗。</summary>
    [Fact]
    public void EveryTargetOfTheStatisticsPackage_IsReplacedByAnEmptyOne()
    {
        var replaced = XDocument.Load(Path.Combine(DependencyTests.RepoRoot(), "Directory.Build.targets")).Descendants("Target").ToList();

        var fromThePackage = FilesOfThePackage("Avalonia.BuildServices").Where(f => f.EndsWith(".targets") || f.EndsWith(".props"))
            .SelectMany(f => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName == "Target"))
            .Select(t => (string)t.Attribute("Name")!).Distinct().ToList();

        Assert.NotEmpty(fromThePackage);
        Assert.All(fromThePackage, name =>
        {
            var target = Assert.Single(replaced, t => (string?)t.Attribute("Name") == name);
            Assert.True(target.IsEmpty && target.Attributes().Count() == 1, $"{name} 不是空的，編譯時還是會執行。");
        });
    }

    private static List<string> FindProblems(Dictionary<string, string> files)
    {
        var problems = new List<string>();
        foreach (var (file, text) in files)
        {
            var name = Path.GetFileName(file);
            if (name == "global.json")
            {
                problems.AddRange(FindSdkProblems(file, text));
            }
            else if (file.EndsWith(".yml") || file.EndsWith(".rsp"))
            {
                problems.AddRange(Required.Keys.Concat(WarningLists).Where(text.Contains).Select(setting => $"{file} 不能指定 {setting}"));
            }
            else if (name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase))
            {
                problems.AddRange(FindPackageSourceProblems(file, XDocument.Parse(text).Root!));
            }
            else
            {
                problems.AddRange(FindWeakerValues(file, XDocument.Parse(text)));
                if (file != name && name is "Directory.Build.props" or "Directory.Build.targets" && !text.Contains($"GetPathOfFileAbove('{name}'"))
                    problems.Add($"{file} 會取代最上層的 {name}，要先 Import 上層的那一個");
            }
        }

        var always = XDocument.Parse(files["Directory.Build.props"]).Root!.Elements("PropertyGroup").Where(g => g.Attribute("Condition") is null)
            .Elements().Where(p => p.Attribute("Condition") is null).Select(p => p.Name.LocalName).ToList();
        problems.AddRange(Required.Where(r => !always.Contains(r.Key)).Select(r => $"Directory.Build.props 要有 <{r.Key}>{r.Value}</{r.Key}>，而且不能有條件"));

        return problems;
    }

    private static IEnumerable<string> FindWeakerValues(string file, XDocument project)
    {
        foreach (var element in project.Descendants())
        {
            var name = element.Name.LocalName;
            if (Required.TryGetValue(name, out var expected) && !element.Value.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase))
                yield return $"{file} 的 {name} 要是 {expected}，現在是「{element.Value}」";
            if (WarningLists.Contains(name) && element.Value.Contains("NU19", StringComparison.OrdinalIgnoreCase))
                yield return $"{file} 的 {name} 放過了有漏洞的套件：{element.Value}";
            if (name == "NuGetAuditSuppress")
                yield return $"{file} 放過了一個漏洞：{(string?)element.Attribute("Include")}";
        }
    }

    private static IEnumerable<string> FindPackageSourceProblems(string file, XElement config)
    {
        if (file != "nuget.config")
        {
            yield return $"{file} 會蓋掉最上層的 nuget.config，不能有";
            yield break;
        }

        var sources = config.Element("packageSources");
        if (sources?.Elements().FirstOrDefault()?.Name.LocalName != "clear")
            yield return $"{file} 的 packageSources 第一個要是 <clear />，不然會加上這台電腦自己的來源";
        if (sources?.Elements("add").Select(a => ((string?)a.Attribute("key"), (string?)a.Attribute("value"))).SequenceEqual([("nuget.org", NugetOrg)]) != true)
            yield return $"{file} 的套件來源只能有 {NugetOrg}";

        var patterns = config.Element("packageSourceMapping")?.Elements("packageSource")
            .SelectMany(s => s.Elements("package").Select(p => ((string?)s.Attribute("key"), (string?)p.Attribute("pattern"))));
        if (patterns?.SequenceEqual([("nuget.org", "*")]) != true)
            yield return $"{file} 的 packageSourceMapping 要寫所有套件都從 nuget.org 來";

        // auditSources 是另外指定去哪裡查漏洞，指到沒有資料的地方就等於關掉
        foreach (var section in config.Elements().Where(e => e.Name.LocalName is not ("packageSources" or "packageSourceMapping")))
            yield return $"{file} 不能有 {section.Name.LocalName}";
    }

    private static IEnumerable<string> FindSdkProblems(string file, string json)
    {
        using var settings = JsonDocument.Parse(json);
        var sdk = settings.RootElement.TryGetProperty("sdk", out var found) ? found : default;
        string? Read(string name) => sdk.ValueKind == JsonValueKind.Object && sdk.TryGetProperty(name, out var value) ? value.ToString() : null;

        if (Read("version")?.StartsWith("10.0.", StringComparison.Ordinal) != true)
            yield return $"{file} 的 sdk.version 要是 10.0 的版本，現在是「{Read("version")}」";
        if (Read("rollForward") != "latestFeature")
            yield return $"{file} 的 sdk.rollForward 要是 latestFeature，不然會用到別的大版本，現在是「{Read("rollForward")}」";
    }

    // 所有會影響編譯和套件來源的檔案，路徑用 / 分開
    private static Dictionary<string, string> Files()
    {
        var root = DependencyTests.RepoRoot();
        var files = Directory.GetFiles(root)
            .Concat(new[] { "src", "tests", "samples", "probe", ".github" }.SelectMany(DependencyTests.FilesIn))
            .Where(f => Path.GetFileName(f) == "global.json" || Path.GetExtension(f).ToLowerInvariant() is ".csproj" or ".props" or ".targets" or ".config" or ".yml" or ".rsp")
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => File.ReadAllText(f).ReplaceLineEndings("\n"));

        // 找的方法壞了的話，會變成什麼都沒檢查
        Assert.Contains("tests/Architecture.Tests/Architecture.Tests.csproj", files.Keys);
        Assert.Contains("global.json", files.Keys);
        return files;
    }

    // 從還原的結果找，才會是編譯真正用到的那個版本。現在只有 probe 用到 Avalonia，主程式的專案建立之後改看那一個
    private static List<string> FilesOfThePackage(string package)
    {
        var assetsFile = Path.Combine(DependencyTests.RepoRoot(), "probe", "ShellTrial", "obj", "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllText(assetsFile));
        var library = assets.RootElement.GetProperty("libraries").EnumerateObject().Single(l => l.Name.StartsWith(package + "/")).Value;
        var folder = assets.RootElement.GetProperty("packageFolders").EnumerateObject()
            .Select(f => Path.Combine(f.Name, library.GetProperty("path").GetString()!)).First(Directory.Exists);
        return library.GetProperty("files").EnumerateArray().Select(f => Path.Combine(folder, f.GetString()!)).ToList();
    }
}
