using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Tests;

public sealed class PluginPackageTests : IDisposable
{
    private const string NotAPlugin = "這不是 Desk Notifier 的插件檔";
    private const string UnsafePath = "插件檔裡有不安全的路徑，沒有安裝";
    private const string TooLarge = "插件檔太大，沒有安裝";

    private static readonly Version Host = new(0, 1, 0);

    private static readonly Lazy<byte[]> DemoDll =
        new(() => File.ReadAllBytes(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin", "DemoPlugin.dll")));

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void ValidPackage_IsRead_WithoutWritingAnything()
    {
        // 名稱獨一無二的項目。Read 有把插件檔解到哪裡的話，找得到這個檔
        var marker = $"marker-{Guid.NewGuid():N}.txt";
        var bytes = Zip(Valid([new(marker, "x"u8.ToArray())]));

        var package = PluginPackage.Read(bytes, Host);

        Assert.Equal(new PluginManifest("DemoPlugin", "demo", "示範插件", new(0, 1, 0), new(0, 1, 0)), package.Manifest);
        var shallow = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
        foreach (var place in new[] { Path.GetTempPath(), Environment.CurrentDirectory, AppContext.BaseDirectory })
            Assert.Empty(Directory.EnumerateFiles(place, marker, shallow));
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("..\\evil.dll")]
    [InlineData("C:/evil.dll")]
    [InlineData("/evil.dll")]
    [InlineData("sub/../../evil.dll")]
    [InlineData("C:evil.dll")]
    // 沒有跑到外面，但是會寫到別的項目的位置，躲過重複名稱的檢查
    [InlineData("sub/../DemoPlugin.dll")]
    [InlineData("./DemoPlugin.dll")]
    public void UnsafePath_RejectsThePackage(string entry)
    {
        var bytes = Zip(Valid([new(entry, "evil"u8.ToArray())]));

        AssertRejected(bytes, UnsafePath);
    }

    // Windows 會拿掉結尾的 . 和空白，a.dll. 和 a.dll 寫到同一個檔案。CON、NUL 這些名稱是裝置，不是檔案
    [Theory]
    [InlineData("a.dll.")]
    [InlineData("sub /a.dll")]
    [InlineData("NUL.txt")]
    [InlineData("sub/con")]
    [InlineData("a*b.dll")]
    [InlineData("a\u0001.dll")]
    [InlineData("sub//a.dll")]
    public void NameWindowsCannotKeep_RejectsThePackage(string entry)
    {
        var bytes = Zip(Valid([new(entry, "x"u8.ToArray())]));

        AssertRejected(bytes, UnsafePath);
    }

    [Fact]
    public void SymbolicLinkEntry_RejectsThePackage()
    {
        // Unix 的檔案模式放在高 16 位元，0xA000 是 symbolic link，0x1FF 是 rwxrwxrwx
        var bytes = Zip(Valid([new("link", "/etc/passwd"u8.ToArray(), (0xA000 | 0x1FF) << 16)]));

        AssertRejected(bytes, UnsafePath);
    }

    [Fact]
    public void SameNameTwice_IgnoringCase_RejectsThePackage()
    {
        var bytes = Zip(Valid([new("a.dll", "first"u8.ToArray()), new("A.DLL", "second"u8.ToArray())]));

        AssertRejected(bytes, UnsafePath);
    }

    [Fact]
    public void TooManyEntries_RejectsThePackage()
    {
        var bytes = Zip(Valid([.. Enumerable.Range(0, 4999).Select(i => new Entry($"files/{i}.txt", []))]));
        Assert.Equal(5001, EntryCount(bytes));

        AssertRejected(bytes, TooLarge);
    }

    [Fact]
    public void FiveThousandEntries_AreAccepted()
    {
        var bytes = Zip(Valid([.. Enumerable.Range(0, 4998).Select(i => new Entry($"files/{i}.txt", []))]));
        Assert.Equal(5000, EntryCount(bytes));

        Assert.Equal("demo", PluginPackage.Read(bytes, Host).Manifest.Id);
    }

    [Fact]
    public void TooLargeWhenUnpacked_RejectsThePackage()
    {
        // 全是 0 的檔案壓縮後很小，插件檔本身不到 100 MB
        var bytes = Zip(Valid([new("data/a.bin", [], Zeros: 150 * 1024 * 1024), new("data/b.bin", [], Zeros: 150 * 1024 * 1024 + 1)]));
        Assert.True(bytes.Length < 100 * 1024 * 1024);

        AssertRejected(bytes, TooLarge);
    }

    [Fact]
    public void TooLargeFile_RejectsThePackage()
    {
        var bytes = new byte[100 * 1024 * 1024 + 1];

        AssertRejected(bytes, TooLarge);
    }

    [Fact]
    public void PathLongerThan260_RejectsThePackage()
    {
        var path260 = $"{new string('a', 100)}/{new string('b', 100)}/{new string('c', 58)}";
        Assert.Equal(260, path260.Length);

        Assert.Equal("demo", PluginPackage.Read(Zip(Valid([new(path260, [])])), Host).Manifest.Id);
        AssertRejected(Zip(Valid([new(path260 + "c", [])])), UnsafePath);
    }

    [Theory]
    [InlineData("not a zip")]
    [InlineData("zip without manifest")]
    [InlineData("manifest is not json")]
    [InlineData("manifest without id")]
    [InlineData("main dll missing")]
    public void NotAPluginPackage_IsExplained(string kind)
    {
        var bytes = kind switch
        {
            "not a zip" => "PK 這不是 zip"u8.ToArray(),
            "zip without manifest" => Zip([new("DemoPlugin.dll", DemoDll.Value)]),
            "manifest is not json" => Zip([new("DemoPlugin.dll", DemoDll.Value), new(PluginManifest.FileName, "{ format: 1"u8.ToArray())]),
            "manifest without id" => Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m.Remove("id"))]),
            "main dll missing" => Zip([new("Other.dll", DemoDll.Value), Manifest()]),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        AssertRejected(bytes, NotAPlugin);
    }

    [Fact]
    public void NewerFormat_AsksToUpdate()
    {
        var bytes = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["format"] = 2)]);

        AssertRejected(bytes, "這個插件檔來自比較新的版本，請先更新程式");
    }

    [Fact]
    public void PluginForANewerHost_IsRejected()
    {
        var bytes = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["minimumHostVersion"] = "99.0")]);

        AssertRejected(bytes, "需要更新主程式才能安裝這個插件");
    }

    [Fact]
    public void PluginForThisHost_IsAccepted_EvenWrittenLonger()
    {
        // 0.1.0.0 和 0.1 是同一版
        var bytes = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["minimumHostVersion"] = "0.1.0.0")]);

        Assert.Equal(new Version(0, 1, 0, 0), PluginPackage.Read(bytes, new Version(0, 1)).Manifest.MinimumHostVersion);
    }

    [Fact]
    public void ManifestLargerThan64KB_IsNotAPlugin()
    {
        // 結尾的空白不影響 JSON，只讀前 64 KB 的話也看得懂
        var padded = Manifest() with { Content = [.. Manifest().Content, .. Enumerable.Repeat((byte)' ', 64 * 1024)] };
        var large = Zip([new("DemoPlugin.dll", DemoDll.Value), padded]);

        // 目錄裡寫的大小是假的，實際讀的時候也要擋。壓縮過的項目 .NET 只解到目錄寫的大小，所以用不壓縮的
        var lying = Zip([new("DemoPlugin.dll", DemoDll.Value), padded with { Level = CompressionLevel.NoCompression }]);
        SetUncompressedSize(lying, PluginManifest.FileName, 100);

        AssertRejected(large, NotAPlugin);
        AssertRejected(lying, NotAPlugin);
    }

    [Theory, InlineData("../evil"), InlineData("A"), InlineData("")]
    public void BadId_IsRejected(string id)
    {
        var bytes = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["id"] = id)]);

        AssertRejected(bytes, NotAPlugin);
    }

    [Theory, InlineData(".hidden"), InlineData("a/b"), InlineData("name.")]
    public void BadFolderName_IsRejected(string folder)
    {
        // 主檔照說明檔的資料夾名稱放，被拒絕只會是因為資料夾名稱
        var bytes = Zip([new($"{folder}.dll", DemoDll.Value), Manifest(m => m["folder"] = folder)]);

        AssertRejected(bytes, NotAPlugin);
    }

    [Fact]
    public void NameWithControlCharacters_IsCleaned()
    {
        // U+202E 會讓後面的字倒過來顯示
        var bytes = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["name"] = "示範\u0007插\u202E件\n")]);
        var longName = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["name"] = new string('長', 80))]);
        var emptyName = Zip([new("DemoPlugin.dll", DemoDll.Value), Manifest(m => m["name"] = "\u202E\n")]);

        Assert.Equal("示範插件", PluginPackage.Read(bytes, Host).Manifest.Name);
        Assert.Equal(50, PluginPackage.Read(longName, Host).Manifest.Name.Length);
        Assert.Equal("demo", PluginPackage.Read(emptyName, Host).Manifest.Name);
    }

    [Fact]
    public void ExtractTo_WritesEveryFile_InsideTheFolder()
    {
        // Windows 做的 zip 可能用 \ 分隔資料夾
        var package = PluginPackage.Read(
            Zip(Valid([new("lang/zh-TW/strings.json", "{}"u8.ToArray()), new("docs\\readme.txt", "hi"u8.ToArray()), new("empty/", [])])), Host);
        var target = Path.Combine(_folder.FullName, "plugin-installs", "DemoPlugin");

        package.ExtractTo(target);

        Assert.Equal(DemoDll.Value, File.ReadAllBytes(Path.Combine(target, "DemoPlugin.dll")));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(target, "lang", "zh-TW", "strings.json")));
        Assert.Equal("hi", File.ReadAllText(Path.Combine(target, "docs", "readme.txt")));
        Assert.Contains("\"id\"", File.ReadAllText(Path.Combine(target, PluginManifest.FileName)));
        Assert.True(Directory.Exists(Path.Combine(target, "empty")));
        string[] expected =
        [
            Path.Combine(target, PluginManifest.FileName), Path.Combine(target, "DemoPlugin.dll"),
            Path.Combine(target, "lang", "zh-TW", "strings.json"), Path.Combine(target, "docs", "readme.txt"),
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), Directory.GetFiles(_folder.FullName, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ExtractTo_AnExistingFolder_IsRefused_AndLeavesItAlone()
    {
        var package = PluginPackage.Read(Zip(Valid([])), Host);
        var target = Directory.CreateDirectory(Path.Combine(_folder.FullName, "DemoPlugin")).FullName;
        File.WriteAllText(Path.Combine(target, "old.txt"), "old");

        Assert.Throws<IOException>(() => package.ExtractTo(target));

        Assert.Equal([Path.Combine(target, "old.txt")], Directory.GetFiles(target));
    }

    [Fact]
    public void ExtractTo_ThatFails_LeavesNoFolder()
    {
        // 第一個項目建立 sub 資料夾，第二個項目要寫一個叫 sub 的檔案
        var package = PluginPackage.Read(Zip([new("sub/a.txt", "a"u8.ToArray()), new("sub", "b"u8.ToArray()), new("DemoPlugin.dll", DemoDll.Value), Manifest()]), Host);
        var target = Path.Combine(_folder.FullName, "DemoPlugin");

        Assert.Throws<IOException>(() => package.ExtractTo(target));

        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void ExtractTo_FileLargerThanItSays_Stops()
    {
        // 改掉目錄裡寫的大小，讓 Read 以為只有 10 bytes，實際解開是 1 MB
        var bytes = Zip(Valid([new("big.bin", new byte[1024 * 1024], Level: CompressionLevel.NoCompression)]));
        SetUncompressedSize(bytes, "big.bin", 10);
        var package = PluginPackage.Read(bytes, Host);
        var target = Path.Combine(_folder.FullName, "DemoPlugin");

        var error = Assert.Throws<PluginPackageException>(() => package.ExtractTo(target));

        Assert.Equal(TooLarge, error.Message);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void Read_KeepsItsOwnCopy_OfTheBytes()
    {
        var bytes = Zip(Valid([]));
        var package = PluginPackage.Read(bytes, Host);
        Array.Clear(bytes);
        var target = Path.Combine(_folder.FullName, "DemoPlugin");

        package.ExtractTo(target);

        Assert.Equal(DemoDll.Value, File.ReadAllBytes(Path.Combine(target, "DemoPlugin.dll")));
    }

    [Fact]
    public void Manifest_RoundTrips()
    {
        var manifest = new PluginManifest("Demo.Plugin_2", "demo-2", "示範插件 \"二\"", new(1, 2, 3), new(0, 1));

        var json = manifest.ToJson();

        Assert.Equal(manifest, PluginManifest.Parse(json));
        Assert.Equal(1, (int)JsonNode.Parse(json)!["format"]!);
        Assert.Contains("示範插件", json);
    }

    [Fact]
    public void Manifest_IgnoresUnknownFields()
    {
        var json = """{ "format": 1, "folder": "DemoPlugin", "id": "demo", "name": "示範插件", "version": "0.1.0", "minimumHostVersion": "0.1.0", "extra": [1] }""";

        Assert.Equal("demo", PluginManifest.Parse(json).Id);
    }

    private static void AssertRejected(byte[] bytes, string message)
    {
        var error = Assert.Throws<PluginPackageException>(() => PluginPackage.Read(bytes, Host));
        Assert.Equal(message, error.Message);
    }

    /// <summary>插件檔裡的一個項目。<paramref name="Zeros"/> 是內容後面再接幾個 0，不用在記憶體裡放一整份。</summary>
    private sealed record Entry(string Name, byte[] Content, int ExternalAttributes = 0, long Zeros = 0, CompressionLevel Level = CompressionLevel.Fastest);

    // 正常的插件檔：主檔、說明檔，再加上 extra
    private static Entry[] Valid(Entry[] extra) => [new("DemoPlugin.dll", DemoDll.Value), Manifest(), .. extra];

    private static Entry Manifest(Action<JsonObject>? change = null)
    {
        var manifest = new JsonObject
        {
            ["format"] = 1, ["folder"] = "DemoPlugin", ["id"] = "demo", ["name"] = "示範插件", ["version"] = "0.1.0", ["minimumHostVersion"] = "0.1.0",
        };
        change?.Invoke(manifest);
        return new(PluginManifest.FileName, Encoding.UTF8.GetBytes(manifest.ToJsonString()));
    }

    private static byte[] Zip(Entry[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var zeros = new byte[1024 * 1024];
            foreach (var (name, content, attributes, zeroCount, level) in entries)
            {
                var entry = zip.CreateEntry(name, level);
                entry.ExternalAttributes = attributes;
                using var data = entry.Open();
                data.Write(content);
                for (var left = zeroCount; left > 0; left -= zeros.Length)
                    data.Write(zeros, 0, (int)Math.Min(left, zeros.Length));
            }
        }

        return stream.ToArray();
    }

    private static int EntryCount(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return zip.Entries.Count;
    }

    // 改本機標頭（PK\3\4）和中央目錄（PK\1\2）裡寫的解開後大小
    private static void SetUncompressedSize(byte[] zip, string name, int size)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var changed = 0;
        for (var at = 0; at + 46 + nameBytes.Length <= zip.Length; at++)
        {
            if (zip[at] != 0x50 || zip[at + 1] != 0x4B) continue;
            var (sizeAt, nameAt) = (zip[at + 2], zip[at + 3]) switch
            {
                (3, 4) => (22, 30),
                (1, 2) => (24, 46),
                _ => (-1, -1),
            };
            if (sizeAt < 0 || !zip.AsSpan(at + nameAt, nameBytes.Length).SequenceEqual(nameBytes)) continue;

            BitConverter.TryWriteBytes(zip.AsSpan(at + sizeAt, 4), size);
            changed++;
        }

        Assert.Equal(2, changed);
    }
}
