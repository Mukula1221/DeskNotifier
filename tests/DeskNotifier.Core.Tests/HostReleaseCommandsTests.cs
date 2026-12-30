using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DeskKit.Core.Updates;
using DeskKit.Updates;
using DeskNotifier.Release;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class HostReleaseCommandsTests : IDisposable
{
    // 測試用的假密碼
    private const string Password = "not-a-real-password";
    private const string Head = "1111111111111111111111111111111111111111";
    private const string DeskKitHead = "3f2a9c1e00000000000000000000000000000000";
    private const string ThisComputer = "tester-account";

    private static readonly Uri Source = new("https://github.com/owner/desk-notifier/releases");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-host-release-");
    private readonly FakeReleases _releases = new();
    private readonly FakeShell _shell = new();
    private readonly FakePublisher _publisher;
    private readonly FakeMaintainer _maintainer;
    private readonly StringWriter _output = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero));
    private byte[] _publicKey = [];

    public HostReleaseCommandsTests()
    {
        _publisher = new FakePublisher(_shell.Commands);
        _maintainer = new FakeMaintainer(Password, _shell.Commands);
        WriteRepo("0.5.1");
        _publicKey = ReleaseKey.Create(KeyPath, Password);
        File.WriteAllText(ForbiddenPath, "# 公司的名稱和內部主機\nexample-corp\n\nintranet.example.test\n");
        _shell.Respond("git rev-parse --abbrev-ref HEAD", "main\n");
        _shell.Respond("git rev-parse HEAD", $"{Head}\n", Repo);
        _shell.Respond("git rev-parse origin/main", $"{Head}\n", Repo);
        _shell.Respond("git rev-parse HEAD", $"{DeskKitHead}\n", DeskKit);
        ServeDotNet(("10.0.16", true), ("10.0.15", true), ("10.0.14", true));
    }

    private string Repo => Path.Combine(_root.FullName, "desk-notifier");

    private string DeskKit => Path.Combine(_root.FullName, "deskkit");

    private string KeyPath => Path.Combine(_root.FullName, "keys", "signing.pem");

    private string ForbiddenPath => Path.Combine(_root.FullName, "keys", "forbidden.txt");

    private string Output => Path.Combine(_root.FullName, "releases");

    private string Released => Path.Combine(Output, "v0.5.1");

    public void Dispose()
    {
        _output.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public void Check_PassesForAMatchingChangelog()
    {
        Commands().Check(Repo, tag: "v0.5.1");

        Assert.Contains("0.5.1", _output.ToString());
        Assert.Contains("deskkit 0.1.0", _output.ToString());
    }

    [Fact]
    public void Check_ListsEveryProblem()
    {
        File.WriteAllText(Path.Combine(Repo, "CHANGELOG.md"), "# 版本紀錄\n\n## 0.5.0 - 2026/12/18\n\n- 第一版\n");

        var error = Assert.Throws<InvalidOperationException>(() => Commands().Check(Repo, tag: "v0.5.0"));

        Assert.Contains("日期", error.Message);
        Assert.Contains("標籤", error.Message);
    }

    [Fact]
    public void Check_Fails_WhenDeskKitBesideIsAnotherVersion()
    {
        WriteDeskKit("0.2.0");

        var error = Assert.Throws<InvalidOperationException>(() => Commands().Check(Repo, tag: "v0.5.1"));

        Assert.Contains("0.2.0", error.Message);
        Assert.Contains("0.1.0", error.Message);
    }

    [Fact]
    public void Check_Fails_WhenThereIsNoDeskKitBeside()
    {
        Directory.Delete(DeskKit, recursive: true);

        var error = Assert.Throws<InvalidOperationException>(() => Commands().Check(Repo, tag: "v0.5.1"));

        Assert.Contains(DeskKit, error.Message);
    }

    [Fact]
    public void Check_Fails_WithoutADeskKitVersion()
    {
        File.WriteAllText(Path.Combine(Repo, "Directory.Build.props"), "<Project>\n  <PropertyGroup>\n    <Version>0.5.1</Version>\n  </PropertyGroup>\n</Project>\n");

        var error = Assert.Throws<InvalidOperationException>(() => Commands().Check(Repo, tag: "v0.5.1"));

        Assert.Contains("DeskKitVersion", error.Message);
    }

    [Fact]
    public async Task HostRelease_WithMac_SignsAnIndexForEachSystem()
    {
        PublishPrevious("0.5.0", serial: 4);
        PackMac();

        await Commands().HostReleaseAsync(Options(publish: true, mac: true), _maintainer);

        var mac = HostIndex.Read(
            File.ReadAllBytes(Path.Combine(Released, "host-index-macos.json")), File.ReadAllBytes(Path.Combine(Released, "host-index-macos.json.sig")), Source, HostSystem.MacOS, [_publicKey]);
        var windows = ReadIndex();
        Assert.Equal((windows.Serial, windows.Tag), (mac.Serial, mac.Tag));
        Assert.Equal(5, mac.Serial);
        Assert.Null(mac.Delta);
        Assert.Equal(
            ["DeskNotifierApp-0.5.1-osx-full.nupkg", "DeskNotifierApp-macOS-Setup.pkg", "DeskNotifierApp-macOS-Portable.zip"],
            [mac.Full.File, mac.Setup!.File, mac.Portable!.File]);
        AssertListed(mac.Full.File, mac.Full.Size, mac.Full.Sha256);
        AssertListed(mac.Setup.File, mac.Setup.Size, mac.Setup.Sha256);

        // 要抓的是這次發布的 commit 打包的，上傳的檔案兩個系統都有
        Assert.Equal(("owner/desk-notifier", Head), (_publisher.Mac!.GitHubRepo, _publisher.Mac.Commit));
        Assert.Contains("host-index-macos.json", _publisher.Host!.Files);
        Assert.Contains("DeskNotifierApp-macOS-Setup.pkg", _publisher.Host.Files);
        Assert.Contains("DeskNotifierApp-win-Setup.exe", _publisher.Host.Files);
        Assert.EndsWith("--expect v0.5.1 --macos --host-releases https://github.com/owner/desk-notifier/releases", _publisher.Host.CheckCommand);

        var notes = File.ReadAllText(Path.Combine(Released, "release-notes.md"));
        Assert.Contains("macOS 試用版", notes);
        Assert.Contains("還沒有在真的 Mac 上測過", notes);
    }

    // 平常發布的內容和沒有 macOS 版的時候一樣
    [Fact]
    public async Task HostRelease_WithoutMac_DoesNotMentionIt()
    {
        PublishPrevious("0.5.0", serial: 4);

        await Commands().HostReleaseAsync(Options(publish: true), _maintainer);

        Assert.Null(_publisher.Mac);
        Assert.DoesNotContain(Directory.GetFiles(Released), path => Path.GetFileName(path).Contains("macos", StringComparison.Ordinal));
        Assert.DoesNotContain("macOS", File.ReadAllText(Path.Combine(Released, "release-notes.md")));
        Assert.DoesNotContain("system", File.ReadAllText(Path.Combine(Released, "host-index.json")));
        Assert.DoesNotContain("--macos", _publisher.Host!.CheckCommand);
    }

    // macOS 的主程式從最新的 Release 抓自己的索引。這次沒有發布 macOS 版的話，要把上一份帶過來，不然檢查更新會說找不到
    [Fact]
    public async Task HostRelease_WithoutMac_CarriesThePreviousMacIndex()
    {
        PublishPrevious("0.5.0", serial: 4);
        var previous = ServeMacIndex("0.4.0", serial: 3);

        await Commands().HostReleaseAsync(Options(publish: true), _maintainer);

        Assert.Equal(previous, File.ReadAllBytes(Path.Combine(Released, "host-index-macos.json")));
        HostIndex.Read(previous, File.ReadAllBytes(Path.Combine(Released, "host-index-macos.json.sig")), Source, HostSystem.MacOS, _releases.Keys);
        Assert.Contains("host-index-macos.json", _publisher.Host!.Files);
        Assert.Contains("host-index-macos.json.sig", _publisher.Host.Files);
        Assert.DoesNotContain(_publisher.Host.Files, file => file.Contains("osx", StringComparison.Ordinal) || file.Contains("macOS", StringComparison.Ordinal));

        // 裝 macOS 版的人會先看到最新的 Release，要告訴他去哪裡找
        var notes = File.ReadAllText(Path.Combine(Released, "release-notes.md"));
        Assert.Contains("macOS 試用版這次沒有更新，到 [v0.4.0](https://github.com/owner/desk-notifier/releases/tag/v0.4.0) 下載", notes);
        Assert.DoesNotContain("--macos", _publisher.Host.CheckCommand);
    }

    [Fact]
    public async Task HostRelease_WithoutMac_PreviousMacIndexIsNotOurs_ReleasesNothing()
    {
        PublishPrevious("0.5.0", serial: 4);
        ServeMacIndex("0.4.0", serial: 3);
        _releases.Serve(HostReleases.SignatureAddress(Source, "v0.4.0", HostSystem.MacOS), _releases.Sign("別的內容"u8.ToArray()));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(publish: true), _maintainer));

        Assert.Contains("驗不過", error.Message);
        Assert.Null(_publisher.Host);
        Assert.False(Directory.Exists(Released));
    }

    [Theory]
    [InlineData("10.0.15", null, "10.0.15")]
    [InlineData("10.0.16", "lib/app/Contents/MacOS/DeskNotifier.pdb", "DeskNotifier.pdb")]
    [InlineData("10.0.16", "lib/app/Contents/MacOS/example-corp.txt", "--forbidden 第 2 行")]
    public async Task HostRelease_MacPackageHasAProblem_ReleasesNothing(string runtime, string? extra, string expected)
    {
        PublishPrevious("0.5.0", serial: 4);
        PackMac(runtime, extra);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(publish: true, mac: true), _maintainer));

        Assert.Contains(expected, error.Message);
        Assert.Null(_publisher.Host);
        Assert.False(Directory.Exists(Released));
    }

    [Fact]
    public async Task CheckPublished_WithMac_ChecksBothIndexes()
    {
        PublishPrevious("0.5.0", serial: 4);
        PackMac();
        await Commands().HostReleaseAsync(Options(mac: true), _maintainer);
        ServeReleased("v0.5.1");
        await Commands().CheckPublishedAsync(Source, "v0.5.1", mac: true);
        Assert.Contains("6 個檔案", _output.ToString());

        _releases.Serve(HostReleases.FileAddress(Source, "v0.5.1", "DeskNotifierApp-macOS-Setup.pkg"), "被換掉的安裝檔"u8.ToArray());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckPublishedAsync(Source, "v0.5.1", mac: true));
        Assert.Contains("DeskNotifierApp-macOS-Setup.pkg", error.Message);
    }

    [Fact]
    public async Task HostRelease_First_WritesASignedIndexTheHostAccepts()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        var json = File.ReadAllBytes(Path.Combine(Released, HostReleases.IndexFileName(HostSystem.Windows)));
        var index = HostIndex.Read(json, File.ReadAllBytes(Path.Combine(Released, HostReleases.SignatureFileName(HostSystem.Windows))), Source, HostSystem.Windows, [_publicKey]);
        Assert.Equal(1, index.Serial);
        Assert.Equal("v0.5.1", index.Tag);
        Assert.Equal(new Version(0, 5, 1), index.Version);
        Assert.Equal(["修正搜尋有時候找不到剛收到的通知。"], index.Notes);
        Assert.Null(index.Delta);
        AssertListed(index.Full.File, index.Full.Size, index.Full.Sha256);
        AssertListed(index.Setup!.File, index.Setup.Size, index.Setup.Sha256);
        AssertListed(index.Portable!.File, index.Portable.Size, index.Portable.Sha256);
        Assert.Equal("DeskNotifierApp-0.5.1-full.nupkg", index.Full.File);
        Assert.DoesNotContain("sha1", Encoding.UTF8.GetString(json));
        Assert.False(File.Exists(Path.Combine(Released, "releases.win.json")));
        Assert.False(File.Exists(Path.Combine(Released, "assets.win.json")));
    }

    [Fact]
    public async Task HostRelease_RunsTheTestsBeforePublishing_AndPacksWithTheDesignedArguments()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        var test = _shell.Commands.FindIndex(c => c.StartsWith("dotnet test --solution DeskNotifier.slnx", StringComparison.Ordinal));
        var publish = _shell.Commands.FindIndex(c => c.StartsWith("dotnet publish ", StringComparison.Ordinal));
        Assert.InRange(test, 0, publish - 1);
        Assert.Contains("-r win-x64 --self-contained", _shell.Commands[publish]);
        var pack = Assert.Single(_shell.Commands, c => c.StartsWith("dotnet vpk pack ", StringComparison.Ordinal));
        foreach (var argument in new[] { "--packId DeskNotifierApp", "--packVersion 0.5.1", "--runtime win-x64", "--packTitle Desk Notifier", "--mainExe DeskNotifier.exe", "--shortcuts StartMenuRoot", "--releaseNotes" })
            Assert.Contains(argument, pack);
        Assert.Contains("dotnet tool restore", _shell.Commands);
    }

    [Fact]
    public async Task HostRelease_ReleaseNotes_HaveTheNoticesAndTheInstallerHashes()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        File.WriteAllText(Path.Combine(Repo, "CHANGELOG.md"), Changelog("0.5.1", "### 要注意\n\n- 用解壓縮版的人，先按「結束」。\n"));

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        var notes = File.ReadAllText(Path.Combine(Released, "release-notes.md"));
        Assert.Contains("- 修正搜尋有時候找不到剛收到的通知。", notes);
        Assert.Contains("- 用解壓縮版的人，先按「結束」。", notes);
        Assert.Contains(Sha256(Path.Combine(Released, "DeskNotifierApp-win-Setup.exe")), notes);
        Assert.Contains(Sha256(Path.Combine(Released, "DeskNotifierApp-win-Portable.zip")), notes);
        Assert.Contains("SmartScreen", notes);

        // 主程式索引的 notes 只抄條列，不抄要注意
        var index = ReadIndex();
        Assert.Equal(["修正搜尋有時候找不到剛收到的通知。"], index.Notes);
        Assert.DoesNotContain("先按", _shell.ReleaseNotesGivenToVpk);
    }

    [Fact]
    public async Task HostRelease_PrintsTheNextCommands_WithoutRunningThem()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        var printed = _output.ToString();
        Assert.Contains($"git tag -a v0.5.1 -m \"deskkit {DeskKitHead}\"", printed);
        Assert.Contains("git push origin v0.5.1", printed);
        Assert.Contains("gh release create v0.5.1 --repo owner/desk-notifier --verify-tag --draft", printed);
        Assert.Contains("gh release edit v0.5.1 --repo owner/desk-notifier --draft=false --latest", printed);
        Assert.Contains("check-published --host --expect v0.5.1 --host-releases https://github.com/owner/desk-notifier/releases", printed);
        Assert.DoesNotContain(_shell.Commands, c => c.StartsWith("git tag -a", StringComparison.Ordinal) || c.StartsWith("gh ", StringComparison.Ordinal));
        Assert.DoesNotContain(_shell.Commands, c => c.StartsWith(FakePublisher.Prefix, StringComparison.Ordinal));
    }

    // 使用者 2026-12-30 決定：要問的先問完，最後一個是密碼，打完就等發布完成。幾秒內查得出來的問題，在問之前就要停下來
    [Fact]
    public async Task HostRelease_Publish_AsksEverythingBeforeTheLongPart_EndingWithThePassword()
    {
        PublishPrevious("0.5.0", serial: 4);
        PackMac();

        await Commands().HostReleaseAsync(Options(publish: true, mac: true), _maintainer);

        var asked = _shell.Commands.Select((command, at) => (command, at)).Where(c => c.command.StartsWith(FakeMaintainer.Prefix, StringComparison.Ordinal)).ToList();
        Assert.Equal([$"{FakeMaintainer.Prefix}Confirm", $"{FakeMaintainer.Prefix}Password"], asked.Select(a => a.command));
        Assert.InRange(_shell.Commands.FindLastIndex(c => c.StartsWith("git ", StringComparison.Ordinal)), 0, asked[0].at - 1);
        Assert.InRange(_shell.Commands.IndexOf($"{FakePublisher.Prefix}CheckSignedIn"), 0, asked[0].at - 1);
        Assert.InRange(_shell.Commands.IndexOf($"{FakePublisher.Prefix}DownloadMac"), asked[^1].at + 1, int.MaxValue);
        Assert.InRange(_shell.Commands.FindIndex(c => c.StartsWith("dotnet ", StringComparison.Ordinal)), asked[^1].at + 1, int.MaxValue);

        // 打密碼之前看得到要發布哪一版、有沒有 macOS
        var question = Assert.Single(_maintainer.Questions);
        Assert.Contains("v0.5.1", question);
        Assert.Contains("macOS", question);
        Assert.True(_publisher.Host!.GoLive);
    }

    [Fact]
    public async Task HostRelease_Publish_MaintainerSaysNo_KeepsTheDraft()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _maintainer.Answer = false;

        await Commands().HostReleaseAsync(Options(first: true, publish: true), _maintainer);

        Assert.False(_publisher.Host!.GoLive);
    }

    // 沒有要上傳，就沒有要不要改成正式版
    [Fact]
    public async Task HostRelease_WithoutPublish_OnlyAsksForThePassword()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        Assert.Empty(_maintainer.Questions);
        Assert.Equal(1, _maintainer.PasswordsAsked);
    }

    [Fact]
    public async Task HostRelease_WrongPassword_CanBeTypedAgain()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _maintainer.Typed.Enqueue("wrong");
        _maintainer.Typed.Enqueue("");

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        Assert.Equal(3, _maintainer.PasswordsAsked);
        Assert.Contains("密碼不對", _output.ToString());
        Assert.True(File.Exists(Path.Combine(Released, "host-index.json.sig")));
    }

    [Fact]
    public async Task HostRelease_WrongPasswordThreeTimes_BuildsNothing()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        foreach (var typed in new[] { "wrong", "wrong", "wrong" }) _maintainer.Typed.Enqueue(typed);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("密碼不對", error.Message);
        Assert.Equal(3, _maintainer.PasswordsAsked);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_Publish_ChecksGhBeforeBuilding_AndHandsOverWhatWasBuilt()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true, publish: true), _maintainer);

        var signedIn = _shell.Commands.IndexOf($"{FakePublisher.Prefix}CheckSignedIn");
        var test = _shell.Commands.FindIndex(c => c.StartsWith("dotnet test ", StringComparison.Ordinal));
        Assert.InRange(signedIn, 0, test - 1);
        Assert.Equal($"{FakePublisher.Prefix}PublishHost", _shell.Commands[^1]);
        var upload = Assert.IsType<HostUpload>(_publisher.Host);
        Assert.Equal(
            ("owner/desk-notifier", Repo, "v0.5.1", Head, DeskKitHead, Released, Path.Combine(Released, "release-notes.md")),
            (upload.GitHubRepo, upload.Repo, upload.Tag, upload.Commit, upload.DeskKitCommit, upload.Released, upload.Notes));
        Assert.Equal(
            [HostReleases.IndexFileName(HostSystem.Windows), HostReleases.SignatureFileName(HostSystem.Windows), "DeskNotifierApp-win-Setup.exe", "DeskNotifierApp-win-Portable.zip", "DeskNotifierApp-0.5.1-full.nupkg"],
            upload.Files);
        Assert.All(upload.Files, file => Assert.True(File.Exists(Path.Combine(Released, file))));
        Assert.DoesNotContain("gh release create", _output.ToString());

        // 交給上傳的確認，就是 check-published --host 那一段
        ServeReleased("v0.5.1");
        await upload.CheckPublished();
        Assert.Contains("v0.5.1 發布好了", _output.ToString());
        Assert.Equal(
            "dotnet run --project src/DeskNotifier.Release -- check-published --host --expect v0.5.1 --host-releases https://github.com/owner/desk-notifier/releases",
            upload.CheckCommand);
    }

    [Fact]
    public async Task HostRelease_Publish_NotSignedIn_BuildsNothing()
    {
        _publisher.SignInFailure = new InvalidOperationException("gh 還沒登入 GitHub，先執行 gh auth login。");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true, publish: true), _maintainer));

        Assert.Contains("gh auth login", error.Message);
        AssertNothingBuilt();
        Assert.Null(_publisher.Host);
    }

    [Fact]
    public async Task HostRelease_AfterAPreviousRelease_GivesVpkThePreviousFullPackage_AndListsTheDelta()
    {
        var previousFull = PublishPrevious("0.5.0", serial: 3);
        _shell.ExpectPrevious = ("DeskNotifierApp-0.5.0-full.nupkg", previousFull);

        await Commands().HostReleaseAsync(Options(), _maintainer);

        var index = ReadIndex();
        Assert.Equal(4, index.Serial);
        Assert.Equal(new Version(0, 5, 0), index.Delta!.From);
        AssertListed(index.Delta.File, index.Delta.Size, index.Delta.Sha256);
        Assert.True(_shell.SawPrevious);
        Assert.False(File.Exists(Path.Combine(Released, "DeskNotifierApp-0.5.0-full.nupkg")));
    }

    [Theory]
    [InlineData("0.5.1")]
    [InlineData("0.6.0")]
    public async Task HostRelease_VersionNotNewerThanPublished_Stops(string published)
    {
        PublishPrevious(published, serial: 3);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(), _maintainer));

        Assert.Contains(published, error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_FirstButSomethingIsPublished_Stops()
    {
        PublishPrevious("0.5.0", serial: 1);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("--first", error.Message);
        AssertNothingBuilt();
    }

    public static TheoryData<string, string, string, int, string> GitProblems => new()
    {
        { "desk-notifier", "git rev-parse --abbrev-ref HEAD", "feature/installer\n", 0, "main" },
        { "desk-notifier", "git status --porcelain", " M src/Program.cs\n", 0, "沒 commit" },
        { "desk-notifier", "git rev-parse origin/main", "2222222222222222222222222222222222222222\n", 0, "origin/main" },
        { "desk-notifier", "git tag -l v0.5.1", "v0.5.1\n", 0, "v0.5.1" },
        { "desk-notifier", "git ls-remote --tags origin refs/tags/v0.5.1", "abc\trefs/tags/v0.5.1\n", 0, "v0.5.1" },
        { "desk-notifier", "git fetch origin main", "fatal: unable to access\n", 128, "git fetch" },
        { "deskkit", "git status --porcelain", "?? notes.txt\n", 0, "deskkit" },
        { "deskkit", "git merge-base --is-ancestor HEAD origin/main", "", 1, "deskkit" },
    };

    [Theory]
    [MemberData(nameof(GitProblems))]
    public async Task HostRelease_GitNotReady_Stops(string repo, string command, string output, int exitCode, string expected)
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.Respond(command, output, Path.Combine(_root.FullName, repo), exitCode);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(expected, error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_ChangelogNotMatchingTheVersion_Stops()
    {
        WriteRepo("0.5.2");
        File.WriteAllText(Path.Combine(Repo, "CHANGELOG.md"), Changelog("0.5.1"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("最上面", error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_KeyNotTrusted_SignsNothing()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands(trustMaintainer: false).HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("公鑰清單", error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_VpkAndVelopackVersionsDiffer_Stops()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        File.WriteAllText(Path.Combine(Repo, ".config", "dotnet-tools.json"), ToolManifest("1.2.158"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("1.2.158", error.Message);
        Assert.Contains("1.2.161", error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_TestsFail_Stops()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.Respond("dotnet test --solution DeskNotifier.slnx", "測試失敗 1 個\n", Repo, exitCode: 1);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("測試失敗 1 個", error.Message);
        Assert.DoesNotContain(_shell.Commands, c => c.StartsWith("dotnet publish", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Output));
    }

    // 這台電腦的 SDK 沒有更新的話，會包到舊的 .NET（2026-12-12 發布 1.0.0 時發生，少了兩次安全更新）
    [Fact]
    public async Task HostRelease_PacksTheLatestDotNet()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);

        await Commands().HostReleaseAsync(Options(first: true), _maintainer);

        Assert.Contains("-p:RuntimeFrameworkVersion=10.0.16", Assert.Single(_shell.Commands, c => c.StartsWith("dotnet publish ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("DeskNotifier.runtimeconfig.json")]
    [InlineData("DeskNotifier.PluginHost.runtimeconfig.json")]
    public async Task HostRelease_PublishContainsAnotherDotNet_Stops(string file)
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.PublishExtra = (file, Encoding.UTF8.GetBytes(FakeShell.RuntimeConfig("10.0.14")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(file, error.Message);
        Assert.Contains("10.0.14", error.Message);
        Assert.Contains("10.0.16", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task HostRelease_DotNetVersionsNotAvailable_Stops()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _releases.Fail(DotNetReleases.Address, HttpStatusCode.ServiceUnavailable);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(".NET", error.Message);
        AssertNothingBuilt();
    }

    // 版本號會放進 dotnet publish 的參數，不是單純的 10.0 版本號就不能用
    [Theory]
    [InlineData("<html></html>")]
    [InlineData("[]")]
    [InlineData("""{ "releases": [] }""")]
    [InlineData("""{ "latest-runtime": 10, "releases": [] }""")]
    [InlineData("""{ "latest-runtime": "11.0.1", "releases": [] }""")]
    [InlineData("""{ "latest-runtime": "10.0.17-preview.1", "releases": [] }""")]
    [InlineData("""{ "latest-runtime": "10.0.16 -p:NuGetAudit=false", "releases": [] }""")]
    [InlineData("""{ "latest-runtime": "10.0.16" }""")]
    public async Task HostRelease_DotNetVersionsUnreadable_Stops(string json)
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _releases.Serve(DotNetReleases.Address, Encoding.UTF8.GetBytes(json));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(".NET", error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task CheckRuntime_PublishedMissesSecurityUpdates_Fails()
    {
        PublishPrevious("0.5.0", serial: 1, runtime: "10.0.14");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckRuntimeAsync(Source));

        Assert.Contains("v0.5.0", error.Message);
        Assert.Contains("10.0.14", error.Message);
        Assert.Contains("10.0.15、10.0.16", error.Message);
    }

    [Fact]
    public async Task CheckRuntime_PublishedHasTheLatest_Passes()
    {
        PublishPrevious("0.5.0", serial: 1, runtime: "10.0.16");

        await Commands().CheckRuntimeAsync(Source);

        Assert.Contains("10.0.16", _output.ToString());
    }

    // 只發布 Windows 版時，macOS 版留在更早的那一份，要分開看
    [Fact]
    public async Task CheckRuntime_OlderMacVersionMissesSecurityUpdates_Fails()
    {
        PublishPrevious("0.5.0", serial: 4, runtime: "10.0.16");
        ServeMacIndex("0.4.0", serial: 3, runtime: "10.0.14");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckRuntimeAsync(Source));

        Assert.Contains("macOS 版 v0.4.0", error.Message);
        Assert.Contains("10.0.14", error.Message);
        Assert.Contains("10.0.15、10.0.16", error.Message);
        Assert.Contains("一起發布 macOS 版", error.Message);
        Assert.DoesNotContain("v0.5.0", error.Message);
    }

    [Fact]
    public async Task CheckRuntime_BothMissSecurityUpdates_ListsBoth()
    {
        PublishPrevious("0.5.0", serial: 4, runtime: "10.0.15");
        ServeMacIndex("0.4.0", serial: 3, runtime: "10.0.14");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckRuntimeAsync(Source));

        Assert.Contains("Windows 版 v0.5.0", error.Message);
        Assert.Contains("macOS 版 v0.4.0", error.Message);
    }

    [Fact]
    public async Task CheckRuntime_BothHaveTheLatest_Passes()
    {
        PublishPrevious("0.5.0", serial: 4, runtime: "10.0.16");
        ServeMacIndex("0.5.0", serial: 4, runtime: "10.0.16");

        await Commands().CheckRuntimeAsync(Source);

        Assert.Contains("Windows 版 v0.5.0", _output.ToString());
        Assert.Contains("macOS 版 v0.5.0", _output.ToString());
    }

    // 只修一般問題的新版不用急著再發布一次
    [Fact]
    public async Task CheckRuntime_NewerDotNetHasNoSecurityUpdate_Passes()
    {
        ServeDotNet(("10.0.17", false), ("10.0.16", true));
        PublishPrevious("0.5.0", serial: 1, runtime: "10.0.16");

        await Commands().CheckRuntimeAsync(Source);

        Assert.Contains("10.0.16", _output.ToString());
    }

    [Fact]
    public async Task CheckRuntime_PackageWithoutADotNetVersion_Fails()
    {
        PublishPrevious("0.5.0", serial: 1);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckRuntimeAsync(Source));

        Assert.Contains(".NET", error.Message);
    }

    [Theory]
    [InlineData("example-corp", false, "第 2 行")]
    [InlineData("Intranet.Example.Test", true, "第 4 行")]
    [InlineData(ThisComputer, true, "這台電腦")]
    public async Task HostRelease_PublishContainsAForbiddenWord_StopsAndWritesNothing(string word, bool wide, string expected)
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.PublishExtra = ("Plugins/Default/Leaked.dll", (wide ? Encoding.Unicode : Encoding.UTF8).GetBytes($"build at {word} done"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(expected, error.Message);
        Assert.Contains("Leaked.dll", error.Message);
        Assert.DoesNotContain(_shell.Commands, c => c.StartsWith("dotnet vpk", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task HostRelease_ForbiddenListInsideARepository_IsRefused()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        var inside = Path.Combine(Repo, "forbidden.txt");
        File.Copy(ForbiddenPath, inside);
        Directory.CreateDirectory(Path.Combine(Repo, ".git"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Commands().HostReleaseAsync(Options(first: true) with { ForbiddenPath = inside }, _maintainer));

        Assert.Contains("repo", error.Message);
        AssertNothingBuilt();
    }

    [Fact]
    public async Task HostRelease_FullPackageWithAPdb_Stops()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.FullEntries = ["lib/app/DeskNotifier.dll", "lib/app/DeskNotifier.pdb"];

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("DeskNotifier.pdb", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task HostRelease_FullPackageOver60MB_Stops()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.FullSize = 60L * 1024 * 1024 + 1;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("60 MB", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("DeskNotifierApp-win-Setup.exe")]
    [InlineData("DeskNotifierApp-win-Portable.zip")]
    [InlineData("DeskNotifierApp-0.5.1-full.nupkg")]
    public async Task HostRelease_VpkDidNotMakeAFile_Stops(string missing)
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        _shell.Skip = missing;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains(missing, error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task HostRelease_OutputAlreadyThere_IsNotOverwritten()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        Directory.CreateDirectory(Released);
        File.WriteAllText(Path.Combine(Released, "keep.txt"), "原本的");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().HostReleaseAsync(Options(first: true), _maintainer));

        Assert.Equal(["keep.txt"], Directory.GetFiles(Released).Select(Path.GetFileName));
        Assert.Equal([Released], Directory.GetDirectories(Output));
    }

    [Fact]
    public async Task CheckPublished_DownloadsEveryFile_AndChecksTheTag()
    {
        _releases.Fail(HostReleases.IndexAddress(Source, HostSystem.Windows), HttpStatusCode.NotFound);
        await Commands().HostReleaseAsync(Options(first: true), _maintainer);
        ServeReleased("v0.5.1");

        await Commands().CheckPublishedAsync(Source, "v0.5.1", mac: false);
        Assert.Contains("v0.5.1 發布好了", _output.ToString());

        var wrong = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckPublishedAsync(Source, "v0.5.2", mac: false));
        Assert.Contains("v0.5.1", wrong.Message);

        _releases.Serve(HostReleases.FileAddress(Source, "v0.5.1", "DeskNotifierApp-win-Setup.exe"), [1, 2, 3]);
        var broken = await Assert.ThrowsAsync<InvalidOperationException>(() => Commands().CheckPublishedAsync(Source, "v0.5.1", mac: false));
        Assert.Contains("DeskNotifierApp-win-Setup.exe", broken.Message);
    }

    private HostReleaseCommands Commands(bool trustMaintainer = true) => new(
        new Downloader(TimeProvider.System, "DeskNotifier-Release/test", _releases),
        _output,
        trustMaintainer ? [_publicKey, .. _releases.Keys] : [.. _releases.Keys],
        _shell,
        _publisher,
        [ThisComputer],
        _time);

    private HostReleaseOptions Options(bool first = false, bool publish = false, bool mac = false) => new(Repo, KeyPath, ForbiddenPath, Output, Source, first, publish, mac);

    private HostIndex ReadIndex() => HostIndex.Read(
        File.ReadAllBytes(Path.Combine(Released, HostReleases.IndexFileName(HostSystem.Windows))),
        File.ReadAllBytes(Path.Combine(Released, HostReleases.SignatureFileName(HostSystem.Windows))),
        Source,
        HostSystem.Windows,
        [_publicKey]);

    // GitHub 打包好的 macOS 版，檔名和 packaging/macos/pack.sh 產生的一樣
    private void PackMac(string runtime = "10.0.16", string? extra = null)
    {
        List<string> entries = ["lib/app/Contents/MacOS/DeskNotifier", "lib/app/Contents/Info.plist"];
        if (extra is not null) entries.Add(extra);
        _publisher.MacFiles["DeskNotifierApp-0.5.1-osx-full.nupkg"] = FakeShell.MacPackage(entries, "0.5.1", runtime);
        _publisher.MacFiles["DeskNotifierApp-macOS-Setup.pkg"] = Encoding.UTF8.GetBytes("macOS 安裝檔");
        _publisher.MacFiles["DeskNotifierApp-macOS-Portable.zip"] = Encoding.UTF8.GetBytes("macOS zip");
    }

    private void AssertListed(string file, long size, string sha256)
    {
        var path = Path.Combine(Released, file);
        Assert.Equal(new FileInfo(path).Length, size);
        Assert.Equal(Sha256(path), sha256);
    }

    private void AssertNothingBuilt()
    {
        Assert.DoesNotContain(_shell.Commands, c => c.StartsWith("dotnet ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Output));
    }

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private void WriteRepo(string version)
    {
        Directory.CreateDirectory(Path.Combine(Repo, ".config"));
        WriteDeskKit("0.1.0");
        File.WriteAllText(
            Path.Combine(Repo, "Directory.Build.props"),
            $"<Project>\n  <PropertyGroup>\n    <Version>{version}</Version>\n    <DeskKitVersion>0.1.0</DeskKitVersion>\n  </PropertyGroup>\n</Project>\n");
        File.WriteAllText(
            Path.Combine(Repo, "Directory.Packages.props"),
            "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Avalonia\" Version=\"12.2.1\" />\n    <PackageVersion Include=\"Velopack\" Version=\"1.2.161\" />\n  </ItemGroup>\n</Project>\n");
        File.WriteAllText(Path.Combine(Repo, ".config", "dotnet-tools.json"), ToolManifest("1.2.161"));
        File.WriteAllText(Path.Combine(Repo, "CHANGELOG.md"), Changelog(version));
    }

    private void WriteDeskKit(string version)
    {
        Directory.CreateDirectory(Path.Combine(DeskKit, "src"));
        File.WriteAllText(Path.Combine(DeskKit, "src", "Directory.Build.props"), $"<Project>\n  <PropertyGroup>\n    <Version>{version}</Version>\n  </PropertyGroup>\n</Project>\n");
    }

    private static string ToolManifest(string vpk) =>
        $$"""{ "version": 1, "isRoot": true, "tools": { "vpk": { "version": "{{vpk}}", "commands": ["vpk"], "rollForward": false } } }""";

    private static string Changelog(string version, string notices = "") =>
        $"# 版本紀錄\n\n## {version} - 2026-12-20\n\n- 修正搜尋有時候找不到剛收到的通知。\n\n{notices}\n## 0.4.0 - 2026-12-01\n\n- 舊的一版。\n";

    // 發布一個簽過章的主程式索引，只有 full 套件
    private byte[] PublishPrevious(string version, long serial, string? runtime = null)
    {
        var tag = $"v{version}";
        var full = FakeShell.Package(["lib/app/DeskNotifier.dll"], version, runtime);
        var file = $"DeskNotifierApp-{version}-full.nupkg";
        var index = new JsonObject
        {
            ["format"] = 1,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["version"] = version,
            ["packages"] = new JsonArray(new JsonObject
            {
                ["kind"] = "full",
                ["file"] = file,
                ["size"] = full.LongLength,
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(full)),
            }),
        };
        var json = Encoding.UTF8.GetBytes(index.ToJsonString());
        _releases.Serve(HostReleases.IndexAddress(Source, HostSystem.Windows), json);
        _releases.Serve(HostReleases.SignatureAddress(Source, tag, HostSystem.Windows), _releases.Sign(json));
        _releases.Serve(HostReleases.FileAddress(Source, tag, file), full);
        return full;
    }

    // 目前最新的 Release 裡的 macOS 索引，可能是更早的一版
    private byte[] ServeMacIndex(string version, long serial, string runtime = "10.0.16")
    {
        var tag = $"v{version}";
        var full = FakeShell.MacPackage(["lib/app/Contents/MacOS/DeskNotifier"], version, runtime);
        var file = $"DeskNotifierApp-{version}-osx-full.nupkg";
        var json = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = 1,
            ["source"] = Source.AbsoluteUri,
            ["serial"] = serial,
            ["tag"] = tag,
            ["version"] = version,
            ["packages"] = new JsonArray(new JsonObject
            {
                ["kind"] = "full",
                ["file"] = file,
                ["size"] = full.LongLength,
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(full)),
            }),
            ["system"] = "macos",
        }.ToJsonString());
        _releases.Serve(HostReleases.IndexAddress(Source, HostSystem.MacOS), json);
        _releases.Serve(HostReleases.SignatureAddress(Source, tag, HostSystem.MacOS), _releases.Sign(json));
        _releases.Serve(HostReleases.FileAddress(Source, tag, file), full);
        return json;
    }

    // 格式照微軟的 releases.json，只留用得到的欄位
    private void ServeDotNet(params (string Version, bool Security)[] releases) => _releases.Serve(DotNetReleases.Address, Encoding.UTF8.GetBytes(new JsonObject
    {
        ["channel-version"] = "10.0",
        ["latest-runtime"] = releases[0].Version,
        ["releases"] = new JsonArray(
        [
            .. releases.Select(release => new JsonObject { ["security"] = release.Security, ["runtime"] = new JsonObject { ["version"] = release.Version } }),
            new JsonObject { ["security"] = false, ["runtime"] = null },
            new JsonObject { ["security"] = false, ["runtime"] = new JsonObject { ["version"] = "10.0.0-rc.2.25502.107" } },
        ]),
    }.ToJsonString()));

    private void ServeReleased(string tag)
    {
        foreach (var path in Directory.GetFiles(Released))
        {
            var name = Path.GetFileName(path);
            var address = name == HostReleases.IndexFileName(HostSystem.Windows) ? HostReleases.IndexAddress(Source, HostSystem.Windows)
                : name == HostReleases.IndexFileName(HostSystem.MacOS) ? HostReleases.IndexAddress(Source, HostSystem.MacOS)
                : HostReleases.FileAddress(Source, tag, name);
            _releases.Serve(address, File.ReadAllBytes(path));
        }
    }

    /// <summary>假的 git、dotnet 和 vpk：記下每個指令，publish 和 vpk pack 產生假的檔案。</summary>
    private sealed class FakeShell : IReleaseShell
    {
        private readonly List<(string Command, string? Folder, int ExitCode, string Output)> _responses = [];

        public List<string> Commands { get; } = [];

        public (string Path, byte[] Content)? PublishExtra { get; set; }

        public IReadOnlyList<string> FullEntries { get; set; } = ["lib/app/DeskNotifier.dll", "lib/app/Velopack.dll"];

        public long? FullSize { get; set; }

        public string? Skip { get; set; }

        public (string File, byte[] Content)? ExpectPrevious { get; set; }

        public bool SawPrevious { get; private set; }

        public string? ReleaseNotesGivenToVpk { get; private set; }

        public static string RuntimeConfig(string version) =>
            $$"""{ "runtimeOptions": { "tfm": "net10.0", "includedFrameworks": [{ "name": "Microsoft.NETCore.App", "version": "{{version}}" }] } }""";

        public static byte[] Package(IEnumerable<string> entries, string version, string? runtime = null)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in entries)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                    writer.Write($"{entry} {version}");
                }

                if (runtime is not null)
                {
                    using var writer = new StreamWriter(zip.CreateEntry("lib/app/DeskNotifier.runtimeconfig.json").Open());
                    writer.Write(RuntimeConfig(runtime));
                }
            }

            return stream.ToArray();
        }

        public static byte[] MacPackage(IEnumerable<string> entries, string version, string runtime)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in entries.Append("lib/app/Contents/MacOS/DeskNotifier.runtimeconfig.json").Append("lib/app/Contents/MacOS/DeskNotifier.PluginHost.runtimeconfig.json"))
                {
                    using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                    writer.Write(entry.EndsWith("runtimeconfig.json", StringComparison.Ordinal) ? RuntimeConfig(runtime) : $"{entry} {version}");
                }
            }

            return stream.ToArray();
        }

        public void Respond(string command, string output, string? folder = null, int exitCode = 0) =>
            _responses.Insert(0, (command, folder, exitCode, output));

        public (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder)
        {
            var command = $"{file} {string.Join(' ', arguments)}";
            Commands.Add(command);
            if (arguments is ["publish", ..]) Publish(Value(arguments, "-o"), arguments);
            if (arguments is ["vpk", "pack", ..]) Pack(arguments);

            foreach (var (expected, where, exitCode, output) in _responses)
            {
                if (command.StartsWith(expected, StringComparison.Ordinal) && (where is null || Path.GetFullPath(where) == Path.GetFullPath(folder)))
                    return (exitCode, output);
            }

            return (0, "");
        }

        private static string Value(IReadOnlyList<string> arguments, string name) => arguments[arguments.ToList().IndexOf(name) + 1];

        // 沒指定 .NET 版本的話，真的 dotnet publish 用這台電腦的 SDK 帶的那一版
        private void Publish(string folder, IReadOnlyList<string> arguments)
        {
            const string RuntimeVersion = "-p:RuntimeFrameworkVersion=";
            var runtime = arguments.FirstOrDefault(a => a.StartsWith(RuntimeVersion, StringComparison.Ordinal))?[RuntimeVersion.Length..] ?? "10.0.14";
            Directory.CreateDirectory(Path.Combine(folder, "Plugins", "Default"));
            File.WriteAllText(Path.Combine(folder, "DeskNotifier.exe"), "主程式");
            File.WriteAllText(Path.Combine(folder, "DeskNotifier.deps.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "DeskNotifier.runtimeconfig.json"), RuntimeConfig(runtime));
            File.WriteAllText(Path.Combine(folder, "DeskNotifier.PluginHost.runtimeconfig.json"), RuntimeConfig(runtime));
            if (PublishExtra is var (path, content)) File.WriteAllBytes(Path.Combine(folder, path), content);
        }

        private void Pack(IReadOnlyList<string> arguments)
        {
            var output = Value(arguments, "--outputDir");
            var version = Value(arguments, "--packVersion");
            ReleaseNotesGivenToVpk = File.ReadAllText(Value(arguments, "--releaseNotes"));
            if (ExpectPrevious is var (previous, bytes))
            {
                var path = Path.Combine(output, previous);
                SawPrevious = File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);
                Write(output, $"DeskNotifierApp-{version}-delta.nupkg", Package(["lib/app/DeskNotifier.dll.diff"], version));
            }

            var full = $"DeskNotifierApp-{version}-full.nupkg";
            if (FullSize is { } size)
            {
                using var stream = File.Create(Path.Combine(output, full));
                stream.SetLength(size);
            }
            else
            {
                Write(output, full, Package(FullEntries, version));
            }

            Write(output, "DeskNotifierApp-win-Setup.exe", Encoding.UTF8.GetBytes($"安裝檔 {version}"));
            Write(output, "DeskNotifierApp-win-Portable.zip", Package(["current/DeskNotifier.exe", ".portable"], version));
            Write(output, "releases.win.json", "{}"u8.ToArray());
            Write(output, "assets.win.json", "[]"u8.ToArray());
        }

        private void Write(string folder, string file, byte[] content)
        {
            if (file != Skip) File.WriteAllBytes(Path.Combine(folder, file), content);
        }
    }
}
