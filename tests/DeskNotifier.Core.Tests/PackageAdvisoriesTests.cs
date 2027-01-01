using System.Text.Json.Nodes;
using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

public sealed class PackageAdvisoriesTests : IDisposable
{
    private const string MailKit = "https://github.com/jstedfast/MailKit";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-advisories-");
    private readonly Dictionary<string, string> _libraries = [];
    private readonly Dictionary<string, (int ExitCode, string Output)> _answers = [];
    private readonly List<string> _asked = [];
    private readonly StringWriter _output = new();

    private string Packages => Path.Combine(_root.FullName, "packages");

    private string Source => Path.Combine(_root.FullName, "src");

    public void Dispose()
    {
        _output.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public void Check_AffectedPackage_SaysWhichOne_AndWhereToRead()
    {
        AddPackage("MailKit", "5.0.0", $"""<repository type="git" url="{MailKit}" />""");
        Publish(Advisory("GHSA-aaaa", "MailKit", "<= 5.0.0", "5.1.0"));

        var error = Assert.ThrowsAny<InvalidOperationException>(Check);

        Assert.Contains("MailKit 5.0.0", error.Message);
        Assert.Contains("5.1.0", error.Message);
        Assert.Contains($"{MailKit}/security/advisories/GHSA-aaaa", error.Message);
    }

    [Fact]
    public void Check_NothingAffected_Passes()
    {
        AddPackage("MailKit", "5.2.0", $"""<repository type="git" url="{MailKit}.git" />""");
        Publish(
            Advisory("GHSA-aaaa", "MailKit", "<= 5.1.1", "5.2.0"),
            Advisory("GHSA-bbbb", "MailKitLite", "<= 9.0.0", ""),
            Advisory("GHSA-cccc", "MailKit", "<= 9.0.0", "", withdrawnAt: "2026-12-20T00:00:00Z"));

        Check();

        Assert.Contains("1 個套件", _output.ToString());
    }

    [Fact]
    public void Check_PackagesFromTheSameRepo_AsksOnce()
    {
        AddPackage("Avalonia", "12.2.2", """<projectUrl>https://github.com/AvaloniaUI/Avalonia/tree/main</projectUrl>""");
        AddPackage("Avalonia.Desktop", "12.2.2", """<repository url="https://github.com/avaloniaui/avalonia/" />""");

        Check();

        Assert.Equal(["AvaloniaUI/Avalonia"], _asked);
    }

    // 這幾個套件的 nuspec 沒有寫 GitHub 網址
    [Theory]
    [InlineData("SkiaSharp.NativeAssets.Win32", "mono/SkiaSharp")]
    [InlineData("HarfBuzzSharp", "mono/SkiaSharp")]
    [InlineData("Avalonia.Controls.WebView", "AvaloniaUI/Avalonia.Controls.WebView")]
    public void Check_PackageWithoutAnAddress_UsesTheKnownRepo(string id, string repo)
    {
        AddPackage(id, "3.119.4", "");

        Check();

        Assert.Equal([repo], _asked);
    }

    // 不知道去哪裡查的不能當成沒事
    [Fact]
    public void Check_PackageFromAnUnknownPlace_Stops()
    {
        AddPackage("Somewhere", "1.0.0", """<projectUrl>https://example.com/somewhere</projectUrl>""");

        var error = Assert.ThrowsAny<InvalidOperationException>(Check);

        Assert.Contains("Somewhere", error.Message);
        Assert.Empty(_asked);
    }

    [Fact]
    public void Check_CannotAskGitHub_Stops()
    {
        AddPackage("MailKit", "5.2.0", $"""<repository url="{MailKit}" />""");
        _answers["jstedfast/MailKit"] = (1, "gh: Not Found (HTTP 404)");

        var error = Assert.ThrowsAny<InvalidOperationException>(Check);

        Assert.Contains("jstedfast/MailKit", error.Message);
        Assert.Contains("HTTP 404", error.Message);
    }

    [Fact]
    public void Check_NotBuiltYet_Stops()
    {
        Directory.CreateDirectory(Source);

        Assert.Contains("先編譯", Assert.ThrowsAny<InvalidOperationException>(Check).Message);
    }

    // 範圍是作者自己打的字。看不懂又沒有寫修好的版本時，當成有影響，讓人自己看
    [Theory]
    [InlineData("<= 5.1.1", "5.2.0", "5.1.1", true)]
    [InlineData("<= 5.1.1", "5.2.0", "5.2.0", false)]
    [InlineData(">= 3.0.0, <= 5.1.0", "5.1.1", "5.1.0", true)]
    [InlineData(">= 3.0.0, <= 5.1.0", "5.1.1", "2.9.0", false)]
    [InlineData("< 5.2.0", "5.2.0", "5.2.0-rc.1", true)]
    [InlineData("= 1.0", "", "1.0.0", true)]
    [InlineData("1.0.0", "", "1.0.1", false)]
    [InlineData("5.x", "5.2.0", "5.2.0", false)]
    [InlineData("5.x", "5.2.0", "5.1.0", true)]
    [InlineData("all versions", "", "5.2.0", true)]
    [InlineData("", "", "5.2.0", true)]
    public void Affects_ComparesTheRange(string range, string patched, string version, bool expected) =>
        Assert.Equal(expected, PackageAdvisories.Affects(range, patched, version));

    private void Check()
    {
        if (_libraries.Count > 0)
        {
            var libraries = new JsonObject { ["DeskKit.Core/1.0.0"] = new JsonObject { ["type"] = "project", ["path"] = "../x.csproj" } };
            foreach (var (key, path) in _libraries) libraries[key] = new JsonObject { ["type"] = "package", ["path"] = path };
            var assets = new JsonObject { ["packageFolders"] = new JsonObject { [Packages] = new JsonObject() }, ["libraries"] = libraries };
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Source, "App", "obj")).FullName, "project.assets.json"), assets.ToJsonString());
        }

        new PackageAdvisories(new FakeGitHub(this), _output).Check(Source);
    }

    private void AddPackage(string id, string version, string metadata)
    {
        var path = $"{id.ToLowerInvariant()}/{version}";
        var folder = Directory.CreateDirectory(Path.Combine(Packages, path)).FullName;
        File.WriteAllText(
            Path.Combine(folder, $"{id.ToLowerInvariant()}.nuspec"),
            $"""<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{id}</id>{metadata}</metadata></package>""");
        _libraries[$"{id}/{version}"] = path;
    }

    private void Publish(params JsonNode[] advisories) => _answers["jstedfast/MailKit"] = (0, new JsonArray(advisories).ToJsonString());

    private static JsonObject Advisory(string id, string package, string range, string patched, string? withdrawnAt = null) => new()
    {
        ["ghsa_id"] = id,
        ["severity"] = "high",
        ["html_url"] = $"{MailKit}/security/advisories/{id}",
        ["withdrawn_at"] = withdrawnAt,
        ["vulnerabilities"] = new JsonArray(new JsonObject
        {
            ["package"] = new JsonObject { ["ecosystem"] = "nuget", ["name"] = package },
            ["vulnerable_version_range"] = range,
            ["patched_versions"] = patched,
        }),
    };

    /// <summary>假的 gh：記下問了哪個 repo，沒有設定回應的當成沒有公布過漏洞。</summary>
    private sealed class FakeGitHub(PackageAdvisoriesTests test) : IReleaseShell
    {
        public (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder)
        {
            Assert.Equal("gh", file);
            Assert.Equal("api", arguments[0]);
            var repo = arguments[1]["repos/".Length..arguments[1].IndexOf("/security-advisories", StringComparison.Ordinal)];
            test._asked.Add(repo);
            return test._answers.TryGetValue(repo, out var answer) ? answer : (0, "[]");
        }
    }
}
