using System.Buffers.Binary;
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
        var before = Directory.GetFileSystemEntries(Path.GetTempPath()).ToHashSet();

        var package = PluginPackage.Read(bytes, Host);

        Assert.Equal(new PluginManifest("DemoPlugin", "demo", "示範插件", new(0, 1, 0), new(0, 1, 0)), package.Manifest);
        var shallow = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
        foreach (var place in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            Assert.Empty(Directory.EnumerateFiles(place, marker, shallow));

        // 暫存資料夾可能有好幾萬個項目，全部找過要半分鐘，所以只找剛才多出來的
        foreach (var added in Directory.GetFileSystemEntries(Path.GetTempPath()).Where(e => !before.Contains(e)))
        {
            Assert.NotEqual(marker, Path.GetFileName(added));
            if (Directory.Exists(added)) Assert.Empty(Directory.EnumerateFiles(added, marker, shallow));
        }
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

    // 解壓時檔案和資料夾會搶同一個位置。要在使用者按「安裝」之前發現
    [Theory]
    [InlineData("sub/a.txt", "sub")]
    [InlineData("sub", "sub/a.txt")]
    [InlineData("Sub/deep/a.txt", "sub/DEEP")]
    public void FileWithTheNameOfAFolder_RejectsThePackage(string first, string second)
    {
        var bytes = Zip(Valid([new(first, "a"u8.ToArray()), new(second, "b"u8.ToArray())]));

        AssertRejected(bytes, UnsafePath);
    }

    [Fact]
    public void EncryptedEntry_IsNotAPlugin()
    {
        var bytes = Zip(Valid([new("secret.txt", "x"u8.ToArray())]));

        // general purpose flag 的第 0 個位元是加密
        PatchHeaders(bytes, "secret.txt", 6, 8, [1, 0]);

        AssertRejected(bytes, NotAPlugin);
    }

    [Fact]
    public void UnsupportedCompression_IsNotAPlugin()
    {
        var bytes = Zip(Valid([new("data.bin", "x"u8.ToArray())]));

        // 14 是 LZMA，.NET 解不開
        PatchHeaders(bytes, "data.bin", 8, 10, [14, 0]);

        AssertRejected(bytes, NotAPlugin);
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

    // ZipArchive 讀檔案清單時會替每一筆建物件，所以項目數要在那之前從 zip 結尾的目錄資訊讀。
    // 中央目錄實際只有幾筆，靠 ZipArchive 數的話不會是「太大」
    [Fact]
    public void TooManyEntries_InTheEndRecord_IsRejected_BeforeReadingTheList()
    {
        var bytes = Zip(Valid([]));
        SetEntryCountAtTheEnd(bytes, 6000);

        AssertRejected(bytes, TooLarge);
    }

    [Fact]
    public void TooManyEntries_InTheZip64EndRecord_IsRejected_BeforeReadingTheList()
    {
        var valid = Zip(Valid([]));

        Assert.Equal("demo", PluginPackage.Read(WithZip64End(valid, 2), Host).Manifest.Id);
        AssertRejected(WithZip64End(valid, 6000), TooLarge);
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

        // 先解到旁邊的暫時資料夾再改名，成功之後不會留下暫時資料夾
        Assert.Equal([target], Directory.GetDirectories(Path.GetDirectoryName(target)!));
    }

    [Fact]
    public void ExtractTo_AnExistingFolder_IsRefused_AndLeavesItAlone()
    {
        var package = PluginPackage.Read(Zip(Valid([])), Host);
        var target = Directory.CreateDirectory(Path.Combine(_folder.FullName, "DemoPlugin")).FullName;
        File.WriteAllText(Path.Combine(target, "old.txt"), "old");

        Assert.Throws<IOException>(() => package.ExtractTo(target));

        Assert.Equal([Path.Combine(target, "old.txt")], Directory.GetFiles(target));
        Assert.Equal([target], Directory.GetDirectories(_folder.FullName));
    }

    [Fact]
    public void ExtractTo_ThatFails_LeavesNoFolder()
    {
        // 第一個項目解得開，第二個項目的壓縮資料壞掉。要解的時候才會發現
        var bytes = Zip(Valid([new("a.txt", "a"u8.ToArray()), new("broken.txt", "broken"u8.ToArray())]));
        BreakCompressedData(bytes, "broken.txt");
        var package = PluginPackage.Read(bytes, Host);
        var target = Path.Combine(_folder.FullName, "plugin-installs", "DemoPlugin");

        Assert.Throws<InvalidDataException>(() => package.ExtractTo(target));

        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(target)!));
    }

    [Fact]
    public void ExtractTo_FileLargerThanItSays_Stops()
    {
        // 改掉目錄裡寫的大小，讓 Read 以為只有 10 bytes，實際解開是 1 MB
        var bytes = Zip(Valid([new("big.bin", new byte[1024 * 1024], Level: CompressionLevel.NoCompression)]));
        SetUncompressedSize(bytes, "big.bin", 10);
        var package = PluginPackage.Read(bytes, Host);
        var target = Path.Combine(_folder.FullName, "DemoPlugin");

        // .NET 10.0.14 讀得到後面的資料，寫到第 11 個 byte 就停。10.0.16 起只讀到 10 bytes，靠檢查碼對不上擋下來
        var error = Assert.Throws<PluginPackageException>(() => package.ExtractTo(target));

        Assert.Equal(NotAPlugin, error.Message);
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetFileSystemEntries(_folder.FullName));
    }

    [Fact]
    public void ExtractTo_FileChangedAfterPacking_Stops()
    {
        // 大小沒變，只改了一個 byte，只有 zip 記的檢查碼看得出來
        var bytes = Zip(Valid([new("data.bin", [1, 2, 3, 4], Level: CompressionLevel.NoCompression)]));
        ChangeStoredData(bytes, "data.bin");
        var package = PluginPackage.Read(bytes, Host);
        var target = Path.Combine(_folder.FullName, "DemoPlugin");

        var error = Assert.Throws<PluginPackageException>(() => package.ExtractTo(target));

        Assert.Equal(NotAPlugin, error.Message);
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetFileSystemEntries(_folder.FullName));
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

    // 直接讀說明檔的人拿到的資料夾名稱也要能安全地當成資料夾
    [Theory, InlineData("CON"), InlineData("nul"), InlineData("COM1.x"), InlineData("Aux")]
    public void Manifest_WithADeviceAsFolder_IsRejected(string folder)
    {
        var json = Encoding.UTF8.GetString(Manifest(m => m["folder"] = folder).Content);

        var error = Assert.Throws<PluginPackageException>(() => PluginManifest.Parse(json));

        Assert.Equal(NotAPlugin, error.Message);
    }

    [Fact]
    public void Manifest_Name_IsCleaned_SoToStringIsSafe()
    {
        string Parse(string name) => PluginManifest.Parse(Encoding.UTF8.GetString(Manifest(m => m["name"] = name).Content)).Name;

        Assert.Equal("示範插件", Parse("示範\u0007插‮件\n"));
        Assert.Equal(50, Parse(new string('長', 80)).Length);
        Assert.Equal("demo", Parse("‮\n"));
        // 比字元，不用 DoesNotContain(string)：依文化比較的話，U+202E 這種可忽略的字元在哪裡都「找得到」
        var text = PluginManifest.Parse(Encoding.UTF8.GetString(Manifest(m => m["name"] = "a‮b").Content)).ToString();
        Assert.False(text.Contains('‮'), text);
        Assert.Contains("Name = ab", text);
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

    private static void SetUncompressedSize(byte[] zip, string name, int size) => PatchHeaders(zip, name, 22, 24, BitConverter.GetBytes(size));

    // 改本機標頭（PK\3\4）和中央目錄（PK\1\2）裡的同一個欄位。欄位位置從標頭的開頭算起
    private static void PatchHeaders(byte[] zip, string name, int localField, int centralField, byte[] value)
    {
        var headers = Headers(zip, name);
        Assert.Equal(2, headers.Count);
        foreach (var (at, isLocal) in headers) value.CopyTo(zip.AsSpan(at + (isLocal ? localField : centralField)));
    }

    // 沒有壓縮的項目，本機標頭後面就是原本的內容。第一個 byte 反轉，大小不變
    private static void ChangeStoredData(byte[] zip, string name) => zip[DataStart(zip, name)] ^= 0xFF;

    private static int DataStart(byte[] zip, string name)
    {
        var at = Headers(zip, name).Single(h => h.IsLocal).At;
        return at + 30 + BitConverter.ToUInt16(zip, at + 26) + BitConverter.ToUInt16(zip, at + 28);
    }

    // 壓縮資料的第一個 byte 改成 0xFF，deflate 的區塊種類變成保留不用的 11，解壓一定失敗
    private static void BreakCompressedData(byte[] zip, string name)
    {
        zip[DataStart(zip, name)] = 0xFF;
    }

    private static List<(int At, bool IsLocal)> Headers(byte[] zip, string name)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var found = new List<(int, bool)>();
        for (var at = 0; at + 46 + nameBytes.Length <= zip.Length; at++)
        {
            if (zip[at] != 0x50 || zip[at + 1] != 0x4B) continue;
            var (isLocal, nameAt) = (zip[at + 2], zip[at + 3]) switch
            {
                (3, 4) => (true, 30),
                (1, 2) => (false, 46),
                _ => (false, -1),
            };
            if (nameAt > 0 && zip.AsSpan(at + nameAt, nameBytes.Length).SequenceEqual(nameBytes)) found.Add((at, isLocal));
        }

        return found;
    }

    // 只改 zip 結尾的目錄資訊（PK\5\6）寫的項目數，中央目錄本身不動
    private static void SetEntryCountAtTheEnd(byte[] zip, ushort count)
    {
        var end = zip.Length - 22;
        Assert.Equal(0x06054b50u, BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end)));
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(end + 8), count);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(end + 10), count);
    }

    // 在結尾的目錄資訊前面加上 zip64 的版本（PK\6\6）和找它用的 locator（PK\6\7），項目數寫 count。
    // 原本那一份的中央目錄位置改成 0xFFFFFFFF，讀的程式才會去看 zip64 的那一份
    private static byte[] WithZip64End(byte[] zip, long count)
    {
        var end = zip.Length - 22;
        var oldEnd = zip.AsSpan(end);

        var record = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06064b50);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(4), 44);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(12), 45);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(14), 45);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(24), count);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(32), count);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(40), BinaryPrimitives.ReadUInt32LittleEndian(oldEnd[12..]));
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(48), BinaryPrimitives.ReadUInt32LittleEndian(oldEnd[16..]));

        var locator = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
        BinaryPrimitives.WriteInt64LittleEndian(locator.AsSpan(8), end);
        BinaryPrimitives.WriteUInt32LittleEndian(locator.AsSpan(16), 1);

        var newEnd = oldEnd.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(newEnd.AsSpan(16), 0xFFFFFFFF);

        return [.. zip.AsSpan(0, end), .. record, .. locator, .. newEnd];
    }
}
