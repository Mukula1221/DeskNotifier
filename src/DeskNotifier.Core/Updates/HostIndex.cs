using System.Text.Json;
using System.Text.RegularExpressions;
using DeskKit.Core.Text;
using DeskKit.Core.Updates;

namespace DeskNotifier.Core.Updates;

/// <summary>主程式更新套件的種類。</summary>
public enum HostPackageKind
{
    /// <summary>完整的新版，Velopack 一定要有。</summary>
    Full,

    /// <summary>只有和上一版不一樣的部分，Velopack 用本機的完整版組回新版。</summary>
    Delta,
}

/// <summary>主程式索引裡的一個更新套件。</summary>
/// <param name="Kind">完整版或差異版。</param>
/// <param name="From">差異版是從哪一版改過來的，三段。完整版是 null。</param>
/// <param name="File">Release 裡的檔名，以 <c>.nupkg</c> 結尾。</param>
/// <param name="Size">byte 數，1 byte 到 300 MB。</param>
/// <param name="Sha256">SHA-256，64 個小寫十六進位字。</param>
public sealed record HostPackage(HostPackageKind Kind, Version? From, string File, long Size, string Sha256);

/// <summary>主程式不下載、只給人對雜湊的檔案，例如 <c>Setup.exe</c>。</summary>
/// <param name="File">Release 裡的檔名。</param>
/// <param name="Size">byte 數，1 byte 到 300 MB。</param>
/// <param name="Sha256">SHA-256，64 個小寫十六進位字。</param>
public sealed record HostFile(string File, long Size, string Sha256);

/// <summary>主程式索引不能用。</summary>
/// <param name="problem">不能用的原因。</param>
/// <param name="detail">寫進 log 的說明，不含主程式索引裡的文字。</param>
public sealed class HostIndexException(IndexProblem problem, string detail) : Exception(detail)
{
    /// <summary>不能用的原因。</summary>
    public IndexProblem Problem { get; } = problem;
}

/// <summary>維護者發布、簽過章的主程式索引，寫著主程式最新的版本和更新套件。</summary>
/// <param name="Format">格式版本，現在是 1。</param>
/// <param name="Source">這份主程式索引是給哪個 Releases 用的。</param>
/// <param name="Serial">主程式發布的流水號，每次加一，和插件索引的各算各的。</param>
/// <param name="Tag">這次 Release 的標籤，一定是 <c>v{Version}</c>。</param>
/// <param name="Version">主程式版本，三段。</param>
/// <param name="Notes">這一版改了什麼，最多 20 行，每行最長 200 字，沒有空行。</param>
/// <param name="Packages">一個完整版，最多一個差異版。</param>
/// <param name="Setup">第一次安裝用的 <c>Setup.exe</c>，沒有寫的話是 null。</param>
/// <param name="Portable">portable 版的 zip，沒有寫的話是 null。</param>
public sealed partial record HostIndex(
    int Format,
    Uri Source,
    long Serial,
    string Tag,
    Version Version,
    IReadOnlyList<string> Notes,
    IReadOnlyList<HostPackage> Packages,
    HostFile? Setup,
    HostFile? Portable)
{
    /// <summary>主程式索引最大幾個 byte。</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>簽章檔最大幾個 byte。</summary>
    public const int MaxSignatureBytes = 1024;

    /// <summary>更新套件和安裝檔最大幾個 byte。</summary>
    public const long MaxPackageBytes = 300L * 1024 * 1024;

    private const int CurrentFormat = 1;
    private const int MaxNotes = 20;
    private const int MaxNoteLength = 200;
    private const string What = "主程式索引";

    /// <summary>完整版的更新套件。</summary>
    public HostPackage Full => Packages.Single(package => package.Kind == HostPackageKind.Full);

    /// <summary>差異版的更新套件，沒有的話是 null。</summary>
    public HostPackage? Delta => Packages.SingleOrDefault(package => package.Kind == HostPackageKind.Delta);

    /// <summary>先驗章，驗過才讀內容。認不得的欄位略過。</summary>
    /// <param name="json">下載下來的主程式索引，原始 bytes。</param>
    /// <param name="signature">簽章檔的內容：一行 ASCII，是 64 bytes 簽章的 Base64。</param>
    /// <param name="source">主程式自己組網址用的 Releases，主程式索引寫的要和這個一模一樣。</param>
    /// <param name="keys">信任的公鑰，平常是 <see cref="SigningKeys.Trusted"/>。</param>
    /// <exception cref="ArgumentNullException">有參數是 null。</exception>
    /// <exception cref="HostIndexException">簽章或內容不對，或來自比較新的格式。</exception>
    public static HostIndex Read(byte[] json, byte[] signature, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var document = SignedIndex.Open(json, signature, keys, MaxBytes, MaxSignatureBytes, What, Error);
        return Parse(document.RootElement, source);
    }

    private static HostIndex Parse(JsonElement root, Uri source)
    {
        var (format, serial) = SignedIndex.Header(root, source, CurrentFormat, What, Error);

        var version = ThreePart(SignedIndex.Text(root, "version", Error)) ?? throw Bad("version 不是三段的版本號");
        var tag = SignedIndex.Text(root, "tag", Error);
        if (tag != $"v{version}") throw Bad("tag 不是 v 加 version");

        return new(
            format,
            source,
            serial,
            tag,
            version,
            ReadNotes(root),
            ReadPackages(root),
            Installer(root, "setup", ".exe"),
            Installer(root, "portable", ".zip"));
    }

    private static IReadOnlyList<string> ReadNotes(JsonElement root)
    {
        if (!root.TryGetProperty("notes", out var list) || list.ValueKind == JsonValueKind.Null) return [];
        if (list.ValueKind != JsonValueKind.Array) throw Bad("notes 不是陣列");

        var notes = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw Bad("notes 裡有一行不是文字");
            string line;
            try
            {
                line = item.GetString()!;
            }
            // 只剩一半的 surrogate 變不成 string
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw Bad("notes 裡有一行不是文字");
            }

            var cleaned = DisplayText.Clean(line, MaxNoteLength);
            if (cleaned.Length > 0 && notes.Count < MaxNotes) notes.Add(cleaned);
        }

        return notes.AsReadOnly();
    }

    private static IReadOnlyList<HostPackage> ReadPackages(JsonElement root)
    {
        if (!root.TryGetProperty("packages", out var list) || list.ValueKind != JsonValueKind.Array) throw Bad("packages 不是陣列");

        var packages = new List<HostPackage>();
        foreach (var item in list.EnumerateArray())
        {
            var package = Package(item);
            if (packages.Any(other => other.Kind == package.Kind)) throw Bad($"packages 裡有兩個 {package.Kind}");
            packages.Add(package);
        }

        if (!packages.Any(package => package.Kind == HostPackageKind.Full)) throw Bad("packages 裡沒有 full");
        return packages.AsReadOnly();
    }

    private static HostPackage Package(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Bad("packages 裡有一筆不是物件");

        var kind = SignedIndex.Text(item, "kind", Error) switch
        {
            "full" => HostPackageKind.Full,
            "delta" => HostPackageKind.Delta,
            _ => throw Bad("kind 不是 full 或 delta"),
        };

        var from = SignedIndex.OptionalText(item, "from", Error);
        Version? fromVersion = null;
        if (kind == HostPackageKind.Full && from is not null) throw Bad("full 不能有 from");
        if (kind == HostPackageKind.Delta) fromVersion = ThreePart(from) ?? throw Bad("delta 的 from 不是三段的版本號");

        var (file, size, sha256) = FileFields(item, ".nupkg");
        return new(kind, fromVersion, file, size, sha256);
    }

    private static HostFile? Installer(JsonElement root, string name, string extension)
    {
        if (!root.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null) return null;
        if (item.ValueKind != JsonValueKind.Object) throw Bad($"{name} 不是物件");

        var (file, size, sha256) = FileFields(item, extension);
        return new(file, size, sha256);
    }

    private static (string File, long Size, string Sha256) FileFields(JsonElement item, string extension)
    {
        var file = SignedIndex.Text(item, "file", Error);
        if (!SignedIndex.IsFileName(file, extension)) throw Bad("file 的格式不對");

        var size = SignedIndex.Number(item, "size", Error);
        if (size is < 1 or > MaxPackageBytes) throw Bad("size 不在 1 byte 到 300 MB 之間");

        var sha256 = SignedIndex.Text(item, "sha256", Error);
        if (!SignedIndex.IsSha256(sha256)) throw Bad("sha256 不是 64 個小寫十六進位字");

        return (file, size, sha256);
    }

    // 只收寫成最簡形式的三段，tag 和檔名才不會有兩種寫法指到同一版
    private static Version? ThreePart(string? text) =>
        text is not null && VersionPattern().IsMatch(text) && Version.TryParse(text, out var version) && version.ToString() == text
            ? version
            : null;

    private static HostIndexException Bad(string detail) => new(IndexProblem.BadSignature, detail);

    private static HostIndexException Error(IndexProblem problem, string detail) => new(problem, detail);

    [GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex VersionPattern();
}
