using System.IO.Compression;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginPack;
using DeskNotifier.PluginSdk;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

public sealed class PluginPackerTests : IDisposable
{
    private static readonly Version Host = new(0, 1, 0);

    private readonly DirectoryInfo _output = Directory.CreateTempSubdirectory("desk-notifier-pack-");

    // 在 PluginFolder 底下放一份示範插件，載入過的 DLL 會被鎖住，不能放在刪得掉的資料夾
    private static string DemoPublishFolder(Action<string>? change = null)
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        var publish = Path.Combine(folder.Path, "DemoPlugin");
        change?.Invoke(publish);
        return publish;
    }

    public void Dispose() => _output.Delete(recursive: true);

    [Fact]
    public void PackedDemoPlugin_CanBeRead()
    {
        var path = PluginPacker.Pack(DemoPublishFolder(), _output.FullName, Host);

        Assert.Equal(Path.Combine(_output.FullName, "DemoPlugin-0.1.0.dnplugin"), path);
        var package = PluginPackage.Read(File.ReadAllBytes(path), Host);
        Assert.Equal(("DemoPlugin", "demo", "示範插件"), (package.Manifest.Folder, package.Manifest.Id, package.Manifest.Name));
    }

    [Fact]
    public void Manifest_ComesFromThePluginItself()
    {
        var info = new DemoPlugin().Info;

        var manifest = Packed(DemoPublishFolder()).Manifest;

        Assert.Equal((info.Id, info.Name, info.Version, info.MinimumHostVersion),
            (manifest.Id, manifest.Name, manifest.Version, manifest.MinimumHostVersion));
    }

    [Fact]
    public void Manifest_UsesWhateverThePluginSays()
    {
        var folder = new PluginFolder();
        folder.Add("Mail.Sample", () => new FakePlugin { Info = new("mail-sample", "  信件‮  ", "", new Version(2, 3, 4), new Version(0, 1, 0), "M0 0", "#000000") });

        var path = PluginPacker.Pack(Path.Combine(folder.Path, "Mail.Sample"), _output.FullName, Host);

        Assert.Equal("Mail.Sample-2.3.4.dnplugin", Path.GetFileName(path));
        var manifest = PluginPackage.Read(File.ReadAllBytes(path), Host).Manifest;
        Assert.Equal(new PluginManifest("Mail.Sample", "mail-sample", "信件", new(2, 3, 4), new(0, 1, 0)), manifest);
    }

    [Fact]
    public void BrokenPlugin_IsNotPacked()
    {
        var broken = Path.Combine(Directory.CreateTempSubdirectory("desk-notifier-broken-").FullName, "Broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "readme.txt"), "x");

        try
        {
            var error = Assert.ThrowsAny<Exception>(() => PluginPacker.Pack(broken, _output.FullName, Host));

            Assert.Contains("Broken.dll", error.Message);
            Assert.Empty(_output.GetFiles("*", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(broken)!, recursive: true);
        }
    }

    [Fact]
    public void PluginThatNeedsANewerHost_IsNotPacked()
    {
        var error = Assert.ThrowsAny<Exception>(() => PluginPacker.Pack(DemoPublishFolder(), _output.FullName, new Version(0, 0, 1)));

        Assert.Contains("需要更新主程式", error.Message);
        Assert.Empty(_output.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public void FolderWithItsOwnManifest_IsNotPacked()
    {
        var publish = DemoPublishFolder(p => File.WriteAllText(Path.Combine(p, PluginManifest.FileName), "{}"));

        var error = Assert.ThrowsAny<Exception>(() => PluginPacker.Pack(publish, _output.FullName, Host));

        Assert.Contains(PluginManifest.FileName, error.Message);
        Assert.Empty(_output.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public void PackageHasNoAbsolutePaths()
    {
        var publish = DemoPublishFolder(p =>
        {
            Directory.CreateDirectory(Path.Combine(p, "assets", "icons"));
            File.WriteAllText(Path.Combine(p, "assets", "icons", "a.txt"), "x");
        });

        var path = PluginPacker.Pack(publish, _output.FullName, Host);

        using var zip = ZipFile.OpenRead(path);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("assets/icons/a.txt", names);
        Assert.Contains("DemoPlugin.dll", names);
        Assert.Contains(PluginManifest.FileName, names);
        Assert.All(names, name =>
        {
            Assert.False(Path.IsPathRooted(name), name);
            Assert.DoesNotContain('\\', name);
            Assert.DoesNotContain(':', name);
            Assert.DoesNotContain("..", name.Split('/'));
        });
    }

    private PluginPackage Packed(string publishFolder) =>
        PluginPackage.Read(File.ReadAllBytes(PluginPacker.Pack(publishFolder, _output.FullName, Host)), Host);
}
