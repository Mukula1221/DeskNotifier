using System.Text.Json.Nodes;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Tests;

public sealed class PluginManifestTests
{
    // 舊的插件檔照樣能裝，所以 JSON 的 key 還是 folder，意思改成主檔名稱
    [Fact]
    public void FolderInTheManifest_IsTheMainName_AndIsWrittenBackAsFolder()
    {
        const string json = """
            { "format": 1, "folder": "Mail.Sample", "id": "mail-sample", "name": "信件", "version": "2.3.4", "minimumHostVersion": "0.1.0" }
            """;

        var manifest = PluginManifest.Parse(json);

        Assert.Equal("Mail.Sample", manifest.MainName);
        var written = JsonNode.Parse(manifest.ToJson())!.AsObject();
        Assert.Equal("Mail.Sample", written["folder"]!.GetValue<string>());
        Assert.Equal(["format", "folder", "id", "name", "version", "minimumHostVersion"], written.Select(p => p.Key));
    }
}
