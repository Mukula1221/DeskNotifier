using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DeskNotifier.Release;

/// <summary>
/// 查套件的作者在自己的 GitHub repo 公布的漏洞。
/// 編譯時的漏洞檢查（NuGetAudit）只看 GitHub 的漏洞資料庫，作者公布之後要等審查才會收進去，可能晚好幾天。
/// </summary>
/// <param name="shell">執行 gh。</param>
/// <param name="output">印給維護者看的結果。</param>
internal sealed class PackageAdvisories(IReleaseShell shell, TextWriter output)
{
    // nuspec 沒有寫 GitHub 網址的套件。名稱開頭一樣的都算，例如 SkiaSharp.NativeAssets.Win32
    private static readonly (string Prefix, string Repo)[] KnownRepos =
    [
        ("Avalonia.Controls.WebView", "AvaloniaUI/Avalonia.Controls.WebView"), ("HarfBuzzSharp", "mono/SkiaSharp"), ("SkiaSharp", "mono/SkiaSharp"),
    ];

    /// <summary>查 <paramref name="folder"/> 底下的專案用到的套件。</summary>
    /// <param name="folder">要查的資料夾，裡面的專案要先編譯過。</param>
    /// <exception cref="InvalidOperationException">有套件受影響，或有套件查不了。訊息可以直接給維護者看。</exception>
    public void Check(string folder)
    {
        var packages = PackagesIn(folder);
        var unknown = packages.Where(package => package.Repo is null).Select(package => package.Id).ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException($"不知道這些套件的 GitHub repo 在哪裡，沒辦法查作者公布的漏洞：{string.Join('、', unknown)}。把 repo 加進 PackageAdvisories.cs 的 KnownRepos。");

        var affected = new List<string>();
        var repos = packages.GroupBy(package => package.Repo!, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var repo in repos)
        {
            foreach (var advisory in PublishedBy(repo.Key, folder))
            {
                affected.AddRange(
                    from package in repo
                    where advisory.Package.Equals(package.Id, StringComparison.OrdinalIgnoreCase) && Affects(advisory.Range, advisory.Patched, package.Version)
                    select $"{package.Id} {package.Version}：影響 {Or(advisory.Range, "沒寫範圍")}，修好的版本 {Or(advisory.Patched, "還沒有")}，{advisory.Severity}，{advisory.Address}");
            }
        }

        if (affected.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, ["套件的作者公布了會影響目前版本的漏洞：", .. affected]));
        output.WriteLine($"查了 {packages.Count} 個套件，作者在 {repos.Count} 個 GitHub repo 公布的漏洞都不影響目前的版本。");
    }

    /// <summary>這一版在不在受影響的範圍。</summary>
    /// <param name="range">作者寫的範圍，例如 <c>&gt;= 3.0.0, &lt;= 5.1.0</c>。</param>
    /// <param name="patched">作者寫的修好的版本，沒有寫是空的。</param>
    /// <param name="version">用到的版本。</param>
    internal static bool Affects(string range, string patched, string version)
    {
        // 範圍是作者自己打的字，不一定照格式。看不懂時看修好的版本，都看不懂就當成有影響，讓人自己看
        if (ParseVersion(version) is not { } used) return true;
        var conditions = range.Split(',', StringSplitOptions.TrimEntries).Select(condition => Matches(condition, used)).ToList();
        if (!conditions.Contains(null)) return conditions.TrueForAll(matches => matches == true);
        return ParseVersion(patched) is not { } fixedIn || Compare(used, fixedIn) < 0;
    }

    // 一個條件，例如 <= 5.1.0。看不懂是 null
    private static bool? Matches(string condition, (Version Number, bool IsRelease) used)
    {
        var number = condition.TrimStart('<', '>', '=');
        if (ParseVersion(number.Trim()) is not { } limit) return null;

        var order = Compare(used, limit);
        return condition[..^number.Length] switch
        {
            "<" => order < 0,
            "<=" => order <= 0,
            ">" => order > 0,
            ">=" => order >= 0,
            "" or "=" => order == 0,
            _ => null,
        };
    }

    // 5.2.0-rc.1 比 5.2.0 舊。同一版的兩個測試版當成一樣
    private static int Compare((Version Number, bool IsRelease) left, (Version Number, bool IsRelease) right)
    {
        var order = left.Number.CompareTo(right.Number);
        return order != 0 ? order : left.IsRelease.CompareTo(right.IsRelease);
    }

    private static (Version Number, bool IsRelease)? ParseVersion(string text)
    {
        var number = text.Split('+')[0].Split('-')[0];
        if (!number.Contains('.', StringComparison.Ordinal)) number += ".0";
        return Version.TryParse(number, out var version)
            ? (new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0)), !text.Split('+')[0].Contains('-', StringComparison.Ordinal))
            : null;
    }

    private static string Or(string text, string whenEmpty) => text.Length > 0 ? text : whenEmpty;

    // 編譯會在每個專案的 obj 留下 project.assets.json，列出直接和間接用到的每個套件
    private static List<Package> PackagesIn(string folder)
    {
        var packages = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(folder, "project.assets.json", SearchOption.AllDirectories))
        {
            using var assets = JsonDocument.Parse(File.ReadAllText(path));
            var caches = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(cache => cache.Name).ToList();
            foreach (var library in assets.RootElement.GetProperty("libraries").EnumerateObject())
            {
                if (library.Value.GetProperty("type").GetString() != "package" || packages.ContainsKey(library.Name)) continue;

                var (id, version) = (library.Name.Split('/')[0], library.Name.Split('/')[1]);
                var nuspec = caches.Select(cache => Path.Combine(cache, library.Value.GetProperty("path").GetString()!, $"{id.ToLowerInvariant()}.nuspec")).FirstOrDefault(File.Exists);
                packages[library.Name] = new Package(id, version, (nuspec is null ? null : RepoIn(nuspec)) ?? KnownRepo(id));
            }
        }

        return packages.Count > 0 ? [.. packages.Values] : throw new InvalidOperationException($"{folder} 裡找不到用了哪些套件，先編譯再查。");
    }

    private static string? RepoIn(string nuspec)
    {
        try
        {
            var metadata = XDocument.Load(nuspec).Descendants().Where(element => element.Name.LocalName is "repository" or "projectUrl").ToList();
            var addresses = metadata.Select(element => element.Attribute("url")?.Value).Concat(metadata.Select(element => element.Value));
            return addresses.Select(GitHubRepo).FirstOrDefault(repo => repo is not null);
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException($"{nuspec} 讀不懂：{ex.Message}", ex);
        }
    }

    // https://github.com/AvaloniaUI/Avalonia/tree/main 是 AvaloniaUI/Avalonia
    private static string? GitHubRepo(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 2) return null;
        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^".git".Length] : parts[1];
        return $"{parts[0]}/{name}";
    }

    private static string? KnownRepo(string id) => KnownRepos
        .Where(known => id.Equals(known.Prefix, StringComparison.OrdinalIgnoreCase) || id.StartsWith(known.Prefix + ".", StringComparison.OrdinalIgnoreCase))
        .Select(known => known.Repo)
        .FirstOrDefault();

    private List<Advisory> PublishedBy(string repo, string folder)
    {
        // 新的排在前面，一次最多給 100 筆
        var (exitCode, printed) = shell.Run("gh", ["api", $"repos/{repo}/security-advisories?state=published&per_page=100"], folder);
        if (exitCode != 0) throw new InvalidOperationException($"查不到 {repo} 公布的漏洞：{printed.Trim()}");

        try
        {
            using var json = JsonDocument.Parse(printed);
            return
            [
                .. from advisory in json.RootElement.EnumerateArray()
                   where Text(advisory, "withdrawn_at").Length == 0
                   from vulnerability in advisory.GetProperty("vulnerabilities").EnumerateArray()
                   let package = vulnerability.GetProperty("package")
                   where Text(package, "ecosystem").Equals("nuget", StringComparison.OrdinalIgnoreCase)
                   select new Advisory(
                       Text(package, "name"), Text(vulnerability, "vulnerable_version_range"), Text(vulnerability, "patched_versions"),
                       Text(advisory, "severity"), Text(advisory, "html_url")),
            ];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidOperationException($"讀不懂 {repo} 公布的漏洞：{ex.Message}", ex);
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private sealed record Package(string Id, string Version, string? Repo);

    private sealed record Advisory(string Package, string Range, string Patched, string Severity, string Address);
}
