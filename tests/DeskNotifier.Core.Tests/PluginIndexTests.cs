using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Core.Tests;

public sealed class PluginIndexTests : IDisposable
{
    private static readonly Uri Source = new("https://github.com/owner/desk-notifier-plugins/releases");

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => _key.Dispose();

    private ReadOnlyMemory<byte>[] Trusted => [_key.ExportSubjectPublicKeyInfo()];

    private static JsonObject Plugin(string id = "mattermost") => new()
    {
        ["id"] = id,
        ["name"] = "Mattermost",
        ["description"] = "私訊、提到你和頻道的新訊息",
        ["icon"] = "M4 4h16v12H9l-5 4z",
        ["accentColor"] = "#1E325C",
        ["version"] = "0.2.0",
        ["minimumHostVersion"] = "0.2.0",
        ["notes"] = "修正私訊有時候不跳通知",
        ["file"] = "Mattermost-0.2.0.dnplugin",
        ["size"] = 120863,
        ["sha256"] = new string('a', 64),
    };

    private static JsonObject Sample(string title, string body) => new() { ["title"] = title, ["body"] = body };

    private static JsonObject Index(params JsonObject[] plugins) => new()
    {
        ["format"] = 1,
        ["source"] = Source.AbsoluteUri,
        ["serial"] = 5,
        ["tag"] = "2026.12.20",
        ["published"] = "2026-12-20T08:00:00Z",
        ["plugins"] = new JsonArray(plugins.Length == 0 ? [Plugin()] : plugins),
    };

    private byte[] Sign(byte[] json) =>
        Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) + "\n");

    private PluginIndex Read(JsonObject index)
    {
        var json = Encoding.UTF8.GetBytes(index.ToJsonString());
        return PluginIndex.Read(json, Sign(json), Source, Trusted);
    }

    private IndexProblem ProblemOf(JsonObject index) => Assert.Throws<PluginIndexException>(() => Read(index)).Problem;

    [Fact]
    public void Read_ReturnsEveryField_WhenATrustedKeySignedIt()
    {
        var index = Read(Index());

        Assert.Equal(1, index.Format);
        Assert.Equal(Source, index.Source);
        Assert.Equal(5, index.Serial);
        Assert.Equal("2026.12.20", index.Tag);
        var plugin = Assert.Single(index.Plugins);
        Assert.Equal(
            new IndexedPlugin("mattermost", "Mattermost", "私訊、提到你和頻道的新訊息", "M4 4h16v12H9l-5 4z", "#1E325C",
                new Version(0, 2, 0), new Version(0, 2, 0), "修正私訊有時候不跳通知", "Mattermost-0.2.0.dnplugin", 120863, new string('a', 64)),
            plugin);
    }

    [Fact]
    public void Read_TriesEachKey()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());

        var index = PluginIndex.Read(json, Sign(json), Source, [other.ExportSubjectPublicKeyInfo(), _key.ExportSubjectPublicKeyInfo()]);

        Assert.Single(index.Plugins);
    }

    [Fact]
    public void Read_Rejects_AnotherKeysSignature()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, Sign(json), Source, [other.ExportSubjectPublicKeyInfo()]));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_Rejects_EverythingWhenNoKeyIsTrusted()
    {
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, Sign(json), Source, []));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_Rejects_BytesChangedAfterSigning()
    {
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());
        var signature = Sign(json);
        // 只多一個空白，JSON 的意思一樣，但簽的是原始 bytes
        var changed = Encoding.UTF8.GetBytes(Index().ToJsonString() + " ");

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(changed, signature, Source, Trusted));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_ChecksTheSignature_BeforeLookingAtTheFormat()
    {
        var newer = Index();
        newer["format"] = 2;
        var json = Encoding.UTF8.GetBytes(newer.ToJsonString());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, Sign(json), Source, [other.ExportSubjectPublicKeyInfo()]));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("不是 Base64")]
    [InlineData("AAAA")]
    public void Read_Rejects_SignatureFilesThatAreNotASignature(string text)
    {
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, Encoding.UTF8.GetBytes(text), Source, Trusted));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_Rejects_SignatureFilesOver1KB()
    {
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString());
        var signature = Sign(json).Concat(Enumerable.Repeat((byte)' ', 1024)).ToArray();

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, signature, Source, Trusted));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_Rejects_IndexesOver256KB_EvenWhenSigned()
    {
        var index = Index();
        index["padding"] = new string('x', 256 * 1024);

        Assert.Equal(IndexProblem.BadSignature, ProblemOf(index));
    }

    [Fact]
    public void Read_Rejects_ANewerFormat()
    {
        var index = Index();
        index["format"] = 2;
        // 新的格式可能換掉其他欄位，所以看到 format 就停
        index.Remove("plugins");

        Assert.Equal(IndexProblem.NewerFormat, ProblemOf(index));
    }

    [Fact]
    public void Read_SkipsFieldsItDoesNotKnow()
    {
        var plugin = Plugin();
        plugin["screenshots"] = new JsonArray("a.png");
        var index = Index(plugin);
        index["mirrors"] = new JsonObject { ["asia"] = "https://example.com" };

        Assert.Single(Read(index).Plugins);
    }

    [Fact]
    public void Read_ReturnsTheSamplesAndSetup()
    {
        var plugin = Plugin();
        plugin["samples"] = new JsonArray(Sample("王小明 私訊你", "測試環境好了，可以看了"), Sample("陳小華 在 產品討論 提到你", "@carol 下午三點開會"));
        plugin["setup"] = new JsonArray("Mattermost 的網址", "帳號和密碼");

        var preview = Assert.Single(Read(Index(plugin)).Plugins).Preview;

        Assert.Equal([new PluginSample("王小明 私訊你", "測試環境好了，可以看了"), new PluginSample("陳小華 在 產品討論 提到你", "@carol 下午三點開會")], preview.Samples);
        Assert.Equal(["Mattermost 的網址", "帳號和密碼"], preview.Setup);
    }

    [Fact]
    public void Read_CleansAndLimitsThePreview()
    {
        var plugin = Plugin();
        plugin["samples"] = new JsonArray(
            Sample(new string('長', 101), new string('文', 201)), Sample("第二\n則\u202E", " 內文\u200B "), Sample("第三則", ""), Sample("第四則", ""));
        plugin["setup"] = new JsonArray(new string('項', 101), "二", "三", "四", "五");

        var preview = Assert.Single(Read(Index(plugin)).Plugins).Preview;

        Assert.Equal(["第二 則", "第三則"], preview.Samples.Skip(1).Select(s => s.Title));
        Assert.Equal("內文", preview.Samples[1].Body);
        Assert.Equal((100, 200), (preview.Samples[0].Title.Length, preview.Samples[0].Body.Length));
        Assert.Equal(100, preview.Setup[0].Length);
        Assert.Equal(["二", "三", "四"], preview.Setup.Skip(1));
    }

    // 介紹只是給人看的，寫壞了也不能讓整份插件索引不能用
    [Theory]
    [InlineData("samples:文字", 0, 1)]
    [InlineData("samples:有數字", 1, 1)]
    [InlineData("title:數字", 0, 1)]
    [InlineData("title:空白", 0, 1)]
    [InlineData("body:沒有", 1, 1)]
    [InlineData("body:數字", 1, 1)]
    [InlineData("setup:物件", 1, 0)]
    [InlineData("setup:有數字", 1, 1)]
    [InlineData("都沒有", 0, 0)]
    public void Read_KeepsThePlugin_WhenThePreviewIsNotRight(string field, int samples, int setup)
    {
        var sample = Sample("王小明 私訊你", "測試環境好了");
        var plugin = Plugin();
        plugin["samples"] = new JsonArray(sample);
        plugin["setup"] = new JsonArray("帳號和密碼");
        switch (field)
        {
            case "samples:文字": plugin["samples"] = "王小明 私訊你"; break;
            case "samples:有數字": plugin["samples"]!.AsArray().Insert(0, 1); break;
            case "title:數字": sample["title"] = 1; break;
            case "title:空白": sample["title"] = " \u200B "; break;
            case "body:沒有": sample.Remove("body"); break;
            case "body:數字": sample["body"] = 1; break;
            case "setup:物件": plugin["setup"] = new JsonObject(); break;
            case "setup:有數字": plugin["setup"]!.AsArray().Insert(0, 1); break;
            case "都沒有": plugin.Remove("samples"); plugin.Remove("setup"); break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }

        var read = Assert.Single(Read(Index(plugin)).Plugins);

        Assert.Equal(("Mattermost", new Version(0, 2, 0)), (read.Name, read.Version));
        Assert.Equal((samples, setup), (read.Preview.Samples.Count, read.Preview.Setup.Count));
        Assert.All(read.Preview.Samples, s => Assert.Equal(("王小明 私訊你", field.StartsWith("body", StringComparison.Ordinal) ? "" : "測試環境好了"), (s.Title, s.Body)));
        Assert.All(read.Preview.Setup, s => Assert.Equal("帳號和密碼", s));
    }

    // 只剩一半的 surrogate 變不成 string，GetString 會丟例外
    [Fact]
    public void Read_KeepsThePlugin_WhenThePreviewHasHalfACharacter()
    {
        var plugin = Plugin();
        plugin["samples"] = new JsonArray(Sample("壞掉", "好了"), Sample("王小明 私訊你", "好了"));
        plugin["setup"] = new JsonArray("壞掉", "帳號和密碼");
        var json = Encoding.UTF8.GetBytes(Index(plugin).ToJsonString().Replace(JsonSerializer.Serialize("壞掉"), "\"\\ud800\""));

        var preview = Assert.Single(PluginIndex.Read(json, Sign(json), Source, Trusted).Plugins).Preview;

        Assert.Equal([new PluginSample("王小明 私訊你", "好了")], preview.Samples);
        Assert.Equal(["帳號和密碼"], preview.Setup);
    }

    [Fact]
    public void Read_Rejects_AFieldWrittenTwice()
    {
        var json = Encoding.UTF8.GetBytes(Index().ToJsonString().Replace("\"serial\":5", "\"serial\":5,\"serial\":6"));

        var ex = Assert.Throws<PluginIndexException>(() => PluginIndex.Read(json, Sign(json), Source, Trusted));

        Assert.Equal(IndexProblem.BadSignature, ex.Problem);
    }

    [Fact]
    public void Read_Rejects_AnIndexForAnotherReleasesPage()
    {
        var index = Index();
        index["source"] = "https://github.com/someone/desk-notifier-plugins/releases";

        Assert.Equal(IndexProblem.BadSignature, ProblemOf(index));
    }

    [Theory]
    [InlineData("2026.12.20")]
    [InlineData("2026.12.20.2")]
    [InlineData("2026.12.20.15")]
    public void Read_Accepts_ATagThatIsTheReleaseDate(string tag)
    {
        var index = Index();
        index["tag"] = tag;

        Assert.Equal(tag, Read(index).Tag);
    }

    // 1.0.0 之前的標籤，已經抓過的電腦升級後還要讀得懂存下來的那一份
    [Fact]
    public void Read_Accepts_TheTagUsedBefore100_WhenItIsTheSerial()
    {
        var index = Index();
        index["tag"] = "release-5";

        Assert.Equal("release-5", Read(index).Tag);
    }

    [Theory]
    [InlineData("release-4")]
    [InlineData("release-05")]
    [InlineData("v1.0.0")]
    [InlineData("2026-12-20")]
    [InlineData("2026.13.01")]
    [InlineData("2026.02.30")]
    [InlineData("2026.1.20")]
    [InlineData("2026.12.20.1")]
    [InlineData("2026.12.20.02")]
    [InlineData("2026.12.20.")]
    [InlineData("2026.12.20\n")]
    public void Read_Rejects_ATagThatIsNotAReleaseDate(string tag)
    {
        var index = Index();
        index["tag"] = tag;

        Assert.Equal(IndexProblem.BadSignature, ProblemOf(index));
    }

    [Theory]
    [InlineData(null, "2026.12.20")]
    [InlineData("2026.12.19", "2026.12.20")]
    [InlineData("2026.12.19.3", "2026.12.20")]
    [InlineData("2026.12.20", "2026.12.20.2")]
    [InlineData("2026.12.20.2", "2026.12.20.3")]
    [InlineData("2026.12.20.9", "2026.12.20.10")]
    public void Releases_NextTag_IsTheDate_AndCountsUpOnTheSameDay(string? current, string next) =>
        Assert.Equal(next, PluginReleases.NextTag(new DateOnly(2026, 12, 20), current));

    [Fact]
    public void Read_Rejects_MoreThan200Plugins()
    {
        JsonObject[] Plugins(int count) => Enumerable.Range(0, count).Select(i => Plugin($"plugin-{i}")).ToArray();

        Assert.Equal(IndexProblem.BadSignature, ProblemOf(Index(Plugins(201))));
        Assert.Equal(200, Read(Index(Plugins(200))).Plugins.Count);
    }

    [Fact]
    public void Read_Rejects_TheSameIdTwice()
    {
        Assert.Equal(IndexProblem.BadSignature, ProblemOf(Index(Plugin(), Plugin())));
    }

    public static TheoryData<string> BadFields() =>
    [
        "format:文字", "format:0", "format:沒有",
        "source:數字", "source:沒有",
        "serial:0", "serial:-1", "serial:文字", "serial:小數",
        "tag:沒有",
        "plugins:不是陣列", "plugins:沒有", "plugin:不是物件",
        "id:大寫", "id:沒有", "id:太長",
        "name:數字", "name:沒有", "description:數字", "notes:數字",
        "version:兩段", "version:四段", "version:文字", "version:沒有", "minimumHostVersion:文字",
        "file:..", "file:/", "file:\\", "file:空白", "file:副檔名", "file:只有副檔名", "file:點開頭", "file:太長", "file:裝置名稱",
        "size:0", "size:太大", "size:文字", "size:小數",
        "sha256:大寫", "sha256:63 字", "sha256:不是十六進位", "sha256:沒有",
    ];

    [Theory]
    [MemberData(nameof(BadFields))]
    public void Read_Rejects_FieldsThatAreNotRight(string field)
    {
        var plugin = Plugin();
        var index = Index(plugin);
        switch (field)
        {
            case "format:文字": index["format"] = "1"; break;
            case "format:0": index["format"] = 0; break;
            case "format:沒有": index.Remove("format"); break;
            case "source:數字": index["source"] = 1; break;
            case "source:沒有": index.Remove("source"); break;
            case "serial:0": index["serial"] = 0; break;
            case "serial:-1": index["serial"] = -1; break;
            case "serial:文字": index["serial"] = "5"; break;
            case "serial:小數": index["serial"] = 5.5; break;
            case "tag:沒有": index.Remove("tag"); break;
            case "plugins:不是陣列": index["plugins"] = new JsonObject(); break;
            case "plugins:沒有": index.Remove("plugins"); break;
            case "plugin:不是物件": index["plugins"] = new JsonArray("mattermost"); break;
            case "id:大寫": plugin["id"] = "Mattermost"; break;
            case "id:沒有": plugin.Remove("id"); break;
            case "id:太長": plugin["id"] = new string('a', 65); break;
            case "name:數字": plugin["name"] = 1; break;
            case "name:沒有": plugin.Remove("name"); break;
            case "description:數字": plugin["description"] = 1; break;
            case "notes:數字": plugin["notes"] = 1; break;
            case "version:兩段": plugin["version"] = "0.2"; break;
            case "version:四段": plugin["version"] = "0.2.0.0"; break;
            case "version:文字": plugin["version"] = "最新版"; break;
            case "version:沒有": plugin.Remove("version"); break;
            case "minimumHostVersion:文字": plugin["minimumHostVersion"] = "最新版"; break;
            case "file:..": plugin["file"] = "Mattermost..0.2.0.dnplugin"; break;
            case "file:/": plugin["file"] = "x/Mattermost.dnplugin"; break;
            case "file:\\": plugin["file"] = "x\\Mattermost.dnplugin"; break;
            case "file:空白": plugin["file"] = "Matter most.dnplugin"; break;
            case "file:副檔名": plugin["file"] = "Mattermost-0.2.0.zip"; break;
            case "file:只有副檔名": plugin["file"] = ".dnplugin"; break;
            case "file:點開頭": plugin["file"] = ".Mattermost.dnplugin"; break;
            case "file:太長": plugin["file"] = new string('a', 92) + ".dnplugin"; break;
            case "file:裝置名稱": plugin["file"] = "CON.dnplugin"; break;
            case "size:0": plugin["size"] = 0; break;
            case "size:太大": plugin["size"] = 100 * 1024 * 1024 + 1; break;
            case "size:文字": plugin["size"] = "120863"; break;
            case "size:小數": plugin["size"] = 1.5; break;
            case "sha256:大寫": plugin["sha256"] = new string('A', 64); break;
            case "sha256:63 字": plugin["sha256"] = new string('a', 63); break;
            case "sha256:不是十六進位": plugin["sha256"] = new string('g', 64); break;
            case "sha256:沒有": plugin.Remove("sha256"); break;
            default: throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }

        Assert.Equal(IndexProblem.BadSignature, ProblemOf(index));
    }

    [Fact]
    public void Read_AcceptsTheLongestFileName()
    {
        var plugin = Plugin();
        plugin["file"] = new string('a', 91) + ".dnplugin";

        Assert.Equal(100, Read(Index(plugin)).Plugins[0].File.Length);
    }

    [Fact]
    public void Read_AcceptsTheLargestPluginFile()
    {
        var plugin = Plugin();
        plugin["size"] = 100 * 1024 * 1024;

        Assert.Equal(100 * 1024 * 1024, Read(Index(plugin)).Plugins[0].Size);
    }

    [Fact]
    public void Read_CleansTextBeforeItIsShown()
    {
        var plugin = Plugin();
        plugin["name"] = "Matter‮most\u0007" + new string('名', 60);
        plugin["description"] = new string('說', 400);
        plugin["notes"] = "修正​" + new string('改', 300);

        var read = Read(Index(plugin)).Plugins[0];

        Assert.StartsWith("Mattermost", read.Name);
        Assert.True(read.Name.Length <= 50);
        Assert.Equal(300, read.Description.Length);
        Assert.StartsWith("修正改", read.Notes);
        Assert.True(read.Notes!.Length <= 200);
    }

    [Fact]
    public void Read_UsesTheId_WhenNothingIsLeftOfTheName()
    {
        var plugin = Plugin();
        plugin["name"] = "‮";

        Assert.Equal("mattermost", Read(Index(plugin)).Plugins[0].Name);
    }

    [Fact]
    public void Read_AllowsLeavingOutWhatIsOnlyShown()
    {
        var plugin = Plugin();
        plugin.Remove("description");
        plugin.Remove("notes");
        plugin.Remove("icon");
        plugin.Remove("accentColor");

        var read = Read(Index(plugin)).Plugins[0];

        Assert.Equal("", read.Description);
        Assert.Null(read.Notes);
        Assert.Null(read.Icon);
        Assert.Null(read.AccentColor);
    }

    // 圖示和顏色讀不懂就用鈴鐺，不是整份不能用
    [Fact]
    public void Read_IgnoresAnIconOrColorThatIsNotText()
    {
        var plugin = Plugin();
        plugin["icon"] = 1;
        plugin["accentColor"] = new JsonArray();

        var read = Read(Index(plugin)).Plugins[0];

        Assert.Null(read.Icon);
        Assert.Null(read.AccentColor);
    }

    [Fact]
    public void Read_AcceptsAByteOrderMark()
    {
        var json = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Index().ToJsonString())).ToArray();

        Assert.Single(PluginIndex.Read(json, Sign(json), Source, Trusted).Plugins);
    }

    [Fact]
    public void Releases_BuildAddressesFromTheSourceAndTag()
    {
        Assert.Equal(new Uri("https://github.com/Mukula1221/DeskNotifierPlugins/releases"), PluginReleases.Default);
        Assert.Equal(new Uri("https://github.com/Mukula1221/DeskNotifier/releases"), DeskNotifierReleases.Host);
        Assert.Equal("https://github.com/owner/desk-notifier-plugins/releases/latest/download/plugin-index.json",
            PluginReleases.IndexAddress(Source).AbsoluteUri);
        Assert.Equal("https://github.com/owner/desk-notifier-plugins/releases/download/2026.12.20/plugin-index.json.sig",
            PluginReleases.SignatureAddress(Source, "2026.12.20").AbsoluteUri);
        Assert.Equal("https://github.com/owner/desk-notifier-plugins/releases/download/2026.12.20/Mattermost-0.2.0.dnplugin",
            PluginReleases.FileAddress(Source, "2026.12.20", "Mattermost-0.2.0.dnplugin").AbsoluteUri);
    }

    [Fact]
    public void Releases_AcceptASourceEndingWithASlash()
    {
        Assert.Equal("https://github.com/owner/desk-notifier-plugins/releases/latest/download/plugin-index.json",
            PluginReleases.IndexAddress(new Uri(Source.AbsoluteUri + "/")).AbsoluteUri);
    }

    [Fact]
    public void SigningKeys_AreAllP256PublicKeys()
    {
        Assert.True(SigningKeys.Trusted.Count <= 2);
        foreach (var key in SigningKeys.Trusted)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key.Span, out _);
            Assert.Equal("1.2.840.10045.3.1.7", ecdsa.ExportParameters(false).Curve.Oid.Value);
        }
    }
}
