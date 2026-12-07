using System.IO.Compression;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginPack;
using DeskNotifier.PluginSdk;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

public sealed class PluginPackerTests : IDisposable
{
    // 示範插件要 0.3.0 以上的主程式
    private static readonly Version Host = new(0, 3, 0);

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
        Assert.Equal(("DemoPlugin", "demo", "示範插件"), (package.Manifest.MainName, package.Manifest.Id, package.Manifest.Name));
        Assert.Equal([path], _output.GetFiles("*", SearchOption.AllDirectories).Select(file => file.FullName));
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
            var error = Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(broken, _output.FullName, Host));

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
        var error = Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(DemoPublishFolder(), _output.FullName, new Version(0, 0, 1)));

        Assert.Contains("需要更新主程式", error.Message);
        Assert.Empty(_output.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public void FolderWithItsOwnManifest_IsNotPacked()
    {
        var publish = DemoPublishFolder(p => File.WriteAllText(Path.Combine(p, PluginManifest.FileName), "{}"));

        var error = Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(publish, _output.FullName, Host));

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

    [Fact]
    public void FailedPack_DoesNotCreateTheOutputFolder()
    {
        var output = Path.Combine(_output.FullName, "not-yet");

        Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(DemoPublishFolder(), output, new Version(0, 0, 1)));

        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void PluginWithoutAVersion_IsNotPacked()
    {
        var folder = new PluginFolder();
        folder.Add("NoVersion", () => new FakePlugin { Info = new("no-version", "沒版本", "", null!, new Version(0, 1, 0), "M0 0", "#000000") });
        var output = Path.Combine(_output.FullName, "out");

        var error = Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(Path.Combine(folder.Path, "NoVersion"), output, Host));

        Assert.Contains("Info.Version", error.Message);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void PluginWithoutAMinimumHostVersion_IsPackedWithZero()
    {
        var folder = new PluginFolder();
        folder.Add("NoMinimum", () => new FakePlugin { Info = new("no-minimum", "沒下限", "", new Version(1, 2), null!, "M0 0", "#000000") });

        var path = PluginPacker.Pack(Path.Combine(folder.Path, "NoMinimum"), _output.FullName, Host);

        Assert.Equal(new Version(0, 0), PluginPackage.Read(File.ReadAllBytes(path), Host).Manifest.MinimumHostVersion);
    }

    [Fact]
    public void PackageTheUserCouldNotInstall_IsNotWritten()
    {
        // 路徑超過 260 字，主程式安裝時會拒絕
        var deep = DemoPublishFolder(p =>
        {
            var folder = Path.Combine(p, new string('a', 70), new string('b', 70), new string('c', 70), new string('d', 70));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "x.txt"), "x");
        });

        var error = Assert.Throws<InvalidOperationException>(() => PluginPacker.Pack(deep, _output.FullName, Host));

        Assert.StartsWith("打好的插件檔使用者裝不起來：", error.Message);
        Assert.Empty(_output.GetFiles("*", SearchOption.AllDirectories));
    }

    private PluginPackage Packed(string publishFolder) =>
        PluginPackage.Read(File.ReadAllBytes(PluginPacker.Pack(publishFolder, _output.FullName, Host)), Host);
}
