using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;
using DeskNotifier.Release;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class ReleaseCommandsTests : IDisposable
{
    // 測試用的假密碼
    private const string Password = "not-a-real-password";

    // 維護者這台電腦的帳號名稱，不能出現在插件檔裡
    private const string ThisComputer = "tester-account";

    // 維護者電腦上的今天，_time 的當地日期
    private const string Today = "2026.12.11";

    private const string GoodPreview = """{ "samples": [ { "title": "王小明 私訊你", "body": "測試環境好了" } ], "setup": [ "帳號和密碼" ] }""";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-release-");
    private readonly FakeReleases _releases = new();
    private readonly StringWriter _output = new();
    private readonly Dictionary<string, (string Id, string Version)> _sources = [];
    private string? _withBuildPath;
    private int _packed;
    private readonly FakePublisher _publisher = new();
    private readonly FakeMaintainer _maintainer = new(Password);
    private readonly FakeTimeProvider _time = InUtcPlus8(new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero));

    private string KeyPath => Path.Combine(_root.FullName, "keys", "signing.pem");

    private string Repo => Path.Combine(_root.FullName, "desk-notifier-plugins");

    private string Output => Path.Combine(_root.FullName, "releases");

    public void Dispose()
    {
        _output.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public void Keygen_WritesAnEncryptedKey_AndPrintsThePublicKey()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);

        var pem = File.ReadAllText(KeyPath);
        Assert.Contains("-----BEGIN ENCRYPTED PRIVATE KEY-----", pem);
        Assert.DoesNotContain(Password, pem);
        Assert.Contains(Convert.ToBase64String(publicKey), _output.ToString());
        using var key = ReleaseKey.Load(KeyPath, Password);
        Assert.Equal(publicKey, key.ExportSubjectPublicKeyInfo());
        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public void Keygen_DoesNotOverwriteAnExistingFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllText(KeyPath, "原本的金鑰");

        var error = Assert.ThrowsAny<InvalidOperationException>(() => Commands().Keygen(KeyPath, Password));

        Assert.Contains("已經存在", error.Message);
        Assert.Equal("原本的金鑰", File.ReadAllText(KeyPath));
    }

    [Fact]
    public void WrongPassword_IsExplained()
    {
        Commands().Keygen(KeyPath, Password);

        var error = Assert.ThrowsAny<InvalidOperationException>(() => ReleaseKey.Load(KeyPath, "wrong"));

        Assert.Contains("密碼", error.Message);
    }

    [Fact]
    public void KeyInsideARepository_IsRefused()
    {
        Commands().Keygen(KeyPath, Password);
        Assert.False(ReleaseKey.IsInsideRepository(KeyPath));
        var inside = Path.Combine(_root.FullName, "repo", "deep", "signing.pem");
        Directory.CreateDirectory(Path.Combine(_root.FullName, "repo", ".git"));

        Assert.True(ReleaseKey.IsInsideRepository(inside));
        Assert.ThrowsAny<InvalidOperationException>(() => Commands().Keygen(inside, Password));
        Assert.False(File.Exists(inside));

        // 已經在 repo 裡的金鑰也不能拿來簽
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.Copy(KeyPath, inside);
        Assert.ThrowsAny<InvalidOperationException>(() => ReleaseKey.Load(inside, Password));

        // worktree 和 submodule 的 .git 是檔案
        var worktree = Path.Combine(_root.FullName, "worktree");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: elsewhere");
        Assert.True(ReleaseKey.IsInsideRepository(Path.Combine(worktree, "signing.pem")));
    }

    [Fact]
    public async Task KeyNotTrustedByTheApp_SignsNothing()
    {
        Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0");

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: []).ReleaseAsync(Options(first: true), _maintainer));

        Assert.StartsWith("金鑰不在主程式的公鑰清單裡", error.Message);
        Assert.False(Directory.Exists(Output));
        Assert.Empty(_releases.Requests);
    }

    [Fact]
    public async Task FirstRelease_StartsAtOne_AndIsSignedForTheApp()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        AddPlugin("Mail2000", "mail2000", "0.1.0", "## 0.1.0\n收件匣的新信\n");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true), _maintainer);

        var folder = Path.Combine(Output, Today);
        Assert.Equal(
            ["Mail2000-0.1.0.dnplugin", "Mattermost-0.1.0.dnplugin", "plugin-index.json", "plugin-index.json.sig", "release-notes.md"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var index = ReadIndex(folder, publicKey);
        Assert.Equal((1L, Today), (index.Serial, index.Tag));
        var mattermost = Assert.Single(index.Plugins, p => p.Id == "mattermost");
        Assert.Equal(("Mattermost", "mattermost 的說明", new Version(0, 1, 0), "第一版", "Mattermost-0.1.0.dnplugin"),
            (mattermost.Name, mattermost.Description, mattermost.Version, mattermost.Notes, mattermost.File));
        var bytes = File.ReadAllBytes(Path.Combine(folder, mattermost.File));
        Assert.Equal((bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes))), (mattermost.Size, mattermost.Sha256));
        Assert.Equal("mattermost", PluginPackage.Read(bytes, PluginManager.HostVersion).Manifest.Id);

        var printed = _output.ToString();
        var upload = Assert.Single(printed.Split(Environment.NewLine), line => line.StartsWith("gh release create", StringComparison.Ordinal));
        Assert.StartsWith(
            $"gh release create {Today} --repo owner/desk-notifier-plugins --target main --latest --title \"插件 {Today}\" --notes-file {Path.Combine(folder, "release-notes.md")} ",
            upload);
        Assert.All(Directory.GetFiles(folder), file => Assert.Contains($" {file}", upload));
        Assert.Contains("check-published --expect 1 --plugin-releases https://github.com/owner/desk-notifier-plugins/releases", printed);
        Assert.Contains("Mattermost 0.1.0：第一版", File.ReadAllText(Path.Combine(folder, "release-notes.md")));
        Assert.Empty(_publisher.Calls);
    }

    [Fact]
    public async Task Release_Publish_TagsThePushedCommit_AndHandsOverTheFiles()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true) with { GoLive = true }, _maintainer);

        var folder = Path.Combine(Output, Today);
        Assert.Equal(["CheckSignedIn", $"PushedCommit {Repo}", $"Upload {Today}", $"GoLive {Today}", $"Confirm {Today}"], _publisher.OwnCalls);
        var upload = Assert.IsType<ReleaseUpload>(_publisher.Uploaded);
        Assert.Equal(
            ("owner/desk-notifier-plugins", Repo, Today, _publisher.Commit, null, folder, Path.Combine(folder, "release-notes.md")),
            (upload.GitHubRepo, upload.Repo, upload.Tag, upload.Commit, upload.DeskKitCommit, upload.Released, upload.Notes));
        Assert.Equal(["plugin-index.json", "plugin-index.json.sig", "Mattermost-0.1.0.dnplugin", "release-notes.md"], upload.Files);
        Assert.DoesNotContain("gh release create", _output.ToString());
        Assert.EndsWith(
            $"插件 {Today} 已發布{Environment.NewLine}https://github.com/owner/desk-notifier-plugins/releases/tag/{Today}{Environment.NewLine}", _output.ToString());

        // 發布完不留下進度和中間檔
        Assert.Equal([folder], Directory.GetFileSystemEntries(Output));
    }

    // 最後的確認就是 check-published 那一段，用主程式抓的網址
    [Fact]
    public async Task Release_Publish_ConfirmsWhatTheAppWouldDownload()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        _publisher.ConfirmsForReal = true;

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true) with { GoLive = true }, _maintainer));
        Assert.Equal(("confirm", $"插件 {Today} 已公開"), (Progress().Failure!.Id, Progress().Failure!.State));
        foreach (var path in Directory.GetFiles(Path.Combine(Output, Today)))
        {
            var name = Path.GetFileName(path);
            var address = name == PluginReleases.IndexFileName
                ? PluginReleases.IndexAddress(FakeReleases.Source)
                : PluginReleases.FileAddress(FakeReleases.Source, Today, name);
            _releases.Serve(address, File.ReadAllBytes(path));
        }

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true) with { Start = ReleaseStart.Resume }, _maintainer);

        Assert.Contains($"{Today} 已發布：1 個插件檔可以下載", _output.ToString());
    }

    [Fact]
    public async Task Release_Publish_NotGoingLive_KeepsTheDraft_AndSaysHowToGoOn()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true), _maintainer);

        var printed = _output.ToString();
        Assert.DoesNotContain($"GoLive {Today}", _publisher.OwnCalls);
        Assert.Contains($"插件 {Today} 的草稿已建立，尚未公開", printed);
        Assert.Contains($"gh release edit {Today} --repo owner/desk-notifier-plugins --draft=false --latest", printed);
        Assert.Contains("check-published --expect 1 --plugin-releases https://github.com/owner/desk-notifier-plugins/releases", printed);
    }

    // 使用者 2027-01-02 決定：問題全部在最前面，中間不能有等待
    [Fact]
    public async Task Release_Publish_AsksForThePassword_BeforeAnythingElse()
    {
        var calls = new List<string>();
        var (publisher, maintainer) = (new FakePublisher(calls), new FakeMaintainer(Password, calls));
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");

        await Commands(trusted: [publicKey], publisher).ReleaseAsync(Options(first: true, publish: true), maintainer);

        Assert.Equal([$"{FakeMaintainer.Prefix}Password", $"{FakePublisher.Prefix}CheckSignedIn"], calls[..2]);
        Assert.Single(calls, call => call.StartsWith(FakeMaintainer.Prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Release_Publish_PluginsRepoNotPushed_PacksNothing()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        _publisher.Fail("PushedCommit", new ReleaseProblem("插件 repo 的 main 和 origin/main 不同", "推送或拉取後再重試。"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true), _maintainer));

        Assert.Contains("origin/main", error.Message);
        Assert.Empty(_releases.Requests);
        Assert.Equal(0, _packed);
        Assert.Null(_publisher.Uploaded);
        Assert.Equal(("check", "沒有公開任何檔案"), (Progress().Failure!.Id, Progress().Failure!.State));
    }

    // 每一步停下來之後再打開，都從那一步接著做，打包過的不再打包
    [Theory]
    [InlineData("Upload", "upload")]
    [InlineData("GoLive", "live")]
    [InlineData("Confirm", "confirm")]
    public async Task Release_Publish_ResumesAtTheStepThatFailed(string what, string step)
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"), ("Mail2000", "mail2000", "0.1.0", "收件匣的新信"));
        _publisher.Fail(what, new ReleaseProblem("斷線"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(drop: ["mail2000"], publish: true) with { GoLive = true }, _maintainer));
        Assert.Equal(step, Progress().Failure!.Id);
        var before = _publisher.Calls.Count;

        // 一開始的回答照舊
        await Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true) with { Start = ReleaseStart.Resume }, _maintainer);

        string[] order = ["Upload", "GoLive", "Confirm"];
        string[] checks = what == "Confirm" ? [] : ["CheckSignedIn", $"PushedCommit {Repo}"];
        Assert.Equal([.. checks, .. order[Array.IndexOf(order, what)..].Select(call => $"{call} {Today}")], _publisher.OwnCalls.Skip(before));
        Assert.Equal(1, _packed);
        Assert.False(File.Exists(Path.Combine(Output, ReleaseProgress.FileName)));
    }

    // 打包好了、還沒簽章就停下來：接著做的時候用打包好的那一份
    [Fact]
    public async Task Release_Publish_StoppedAfterPacking_DoesNotPackAgain()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.2.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true), _maintainer));
        Assert.Equal("scan", Progress().Failure!.Id);
        File.WriteAllText(Path.Combine(Repo, "src", "Mattermost", "CHANGELOG.md"), "## 0.2.0\n修正私訊有時候不跳通知\n");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true) with { Start = ReleaseStart.Again }, _maintainer);

        Assert.Equal(1, _packed);
        Assert.Equal("修正私訊有時候不跳通知", Assert.Single(ReadIndex(Path.Combine(Output, Today), publicKey).Plugins).Notes);
    }

    [Theory]
    [InlineData(true, "插件有新的 commit")]
    [InlineData(false, "GitHub 上已經有更新的發布")]
    public async Task Release_Publish_SomethingChangedSinceThen_StartsOver(bool commit, string why)
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"));
        _publisher.Fail("Upload", new ReleaseProblem("斷線"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true), _maintainer));
        if (commit) _publisher.Commit = "5555555555555555555555555555555555555555";
        else Publish(5, ("Mattermost", "mattermost", "0.1.0", "第一版"));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(publish: true) with { Start = ReleaseStart.Again }, _maintainer);

        Assert.Contains($"{why}，從第一步重新開始", _output.ToString());
        Assert.Contains($"Discard {Today}", _publisher.OwnCalls);
        Assert.Equal(2, _packed);
        Assert.Equal(commit ? 5 : 6, ReadIndex(Path.Combine(Output, Today), publicKey).Serial);
        Assert.Equal(_publisher.Commit, _publisher.Uploaded!.Commit);
    }

    [Fact]
    public async Task Release_Publish_Restart_DiscardsWhatIsLeft()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        _publisher.Fail("Upload", new ReleaseProblem("斷線"));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true), _maintainer));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true, publish: true) with { Start = ReleaseStart.Restart }, _maintainer);

        Assert.Contains($"Discard {Today}", _publisher.OwnCalls);
        Assert.Equal(2, _packed);
    }

    [Fact]
    public async Task First_WhenSomethingIsAlreadyPublished_IsRefused()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        _releases.Publish(3);

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true), _maintainer));

        Assert.Contains("--first", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task NewerVersion_IsPacked_SameVersion_KeepsThePublishedFile()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.2.0", "## 0.2.0\n修正私訊有時候不跳通知\n\n## 0.1.0\n第一版\n");
        AddPlugin("Mail2000", "mail2000", "0.1.0", "## 0.1.0\n收件匣的新信\n");
        var oldMail = Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"), ("原本發布的名稱", "mail2000", "0.1.0", "收件匣的新信"));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer);

        var folder = Path.Combine(Output, Today);
        var index = ReadIndex(folder, publicKey);
        Assert.Equal((5L, Today), (index.Serial, index.Tag));
        var mattermost = Assert.Single(index.Plugins, p => p.Id == "mattermost");
        Assert.Equal((new Version(0, 2, 0), "修正私訊有時候不跳通知"), (mattermost.Version, mattermost.Notes));

        // zip 裡的時間每次打包都不一樣。同一版沿用原本發布的檔案，那一筆原樣抄過去
        var mail = Assert.Single(index.Plugins, p => p.Id == "mail2000");
        Assert.Equal("原本發布的名稱", mail.Name);
        Assert.Equal(oldMail, File.ReadAllBytes(Path.Combine(folder, mail.File)));

        var notes = File.ReadAllLines(Path.Combine(folder, "release-notes.md")).Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
        Assert.Equal(["- Mattermost 0.2.0：修正私訊有時候不跳通知", "- 原本發布的名稱 0.1.0：收件匣的新信（沒有變）"], notes);
    }

    [Fact]
    public async Task Tag_IsTheLocalDateOfTheMaintainersComputer()
    {
        // UTC 還是 12/11 晚上，維護者那裡已經是 12/12
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero));
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true), _maintainer);

        Assert.Equal("2026.12.12", ReadIndex(Path.Combine(Output, "2026.12.12"), publicKey).Tag);
    }

    [Fact]
    public async Task SecondReleaseOnTheSameDay_AddsACount()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.2.0", "## 0.2.0\n修正私訊有時候不跳通知\n\n## 0.1.0\n第一版\n");
        PublishTagged(4, Today, ("Mattermost", "mattermost", "0.1.0", "第一版"));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer);

        var index = ReadIndex(Path.Combine(Output, $"{Today}.2"), publicKey);
        Assert.Equal((5L, $"{Today}.2"), (index.Serial, index.Tag));
    }

    // 1.0.0 之前的標籤是 release-{serial}。發布過的 release-1 先留著，新的接著用 serial 2，看過 release-1 的電腦才會用新的
    [Fact]
    public async Task AfterTheTagUsedBefore100_SerialContinues_AndTagIsTheDate()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "1.0.0", "## 1.0.0\n第一個正式版。\n\n## 0.4.1\n同步已讀\n");
        PublishTagged(1, "release-1", ("Mattermost", "mattermost", "0.4.1", "同步已讀"));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer);

        var index = ReadIndex(Path.Combine(Output, Today), publicKey);
        Assert.Equal((2L, Today), (index.Serial, index.Tag));
    }

    [Fact]
    public async Task SameVersion_WhosePublishedFileWasChanged_StopsTheRelease()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mail2000", "mail2000", "0.1.0", "## 0.1.0\n收件匣的新信\n");
        var old = Publish(4, ("Mail2000", "mail2000", "0.1.0", "收件匣的新信"));
        _releases.Serve(PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(4), "Mail2000-0.1.0.dnplugin"), [.. old.Take(old.Length - 1), (byte)(old[^1] ^ 1)]);

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));

        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task OlderVersion_StopsTheRelease()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.2.0", "第二版"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));

        Assert.Contains("0.2.0", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task MissingPlugin_StopsTheRelease_UnlessDropped()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"), ("Mail2000", "mail2000", "0.1.0", "收件匣的新信"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));
        Assert.Contains("--drop mail2000", error.Message);
        Assert.False(Directory.Exists(Output));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(drop: ["mail2000"]), _maintainer);

        Assert.Equal(["mattermost"], ReadIndex(Path.Combine(Output, Today), publicKey).Plugins.Select(p => p.Id));
    }

    [Fact]
    public async Task Release_PutsThePreviewIntoTheIndex()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n", """
            {
              "samples": [ { "title": "王小明 私訊你", "body": "測試環境好了" }, { "title": "官網 的 pipeline 失敗", "body": "" } ],
              "setup": [ "Mattermost 的網址", "帳號和密碼" ]
            }
            """);
        AddPlugin("Mail2000", "mail2000", "0.1.0", "## 0.1.0\n第一版\n", """{ "samples": [ { "title": "王小明", "body": "週五會議" } ], "setup": [] }""");

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true), _maintainer);

        var index = ReadIndex(Path.Combine(Output, Today), publicKey);
        var mattermost = Assert.Single(index.Plugins, p => p.Id == "mattermost").Preview;
        Assert.Equal([new PluginSample("王小明 私訊你", "測試環境好了"), new PluginSample("官網 的 pipeline 失敗", "")], mattermost.Samples);
        Assert.Equal(["Mattermost 的網址", "帳號和密碼"], mattermost.Setup);
        var mail = Assert.Single(index.Plugins, p => p.Id == "mail2000").Preview;
        Assert.Equal([new PluginSample("王小明", "週五會議")], mail.Samples);
        Assert.Empty(mail.Setup);
    }

    // 不然改一句介紹也要讓使用者更新插件
    [Fact]
    public async Task SameVersion_TakesTheNewPreview_ButKeepsThePublishedFile()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n", """{ "samples": [ { "title": "新的範例", "body": "" } ], "setup": [ "新的準備" ] }""");
        var published = Publish(4, ("Mattermost", "mattermost", "0.1.0", "上次發布時寫的"));

        await Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer);

        var folder = Path.Combine(Output, Today);
        var plugin = Assert.Single(ReadIndex(folder, publicKey).Plugins);
        Assert.Equal([new PluginSample("新的範例", "")], plugin.Preview.Samples);
        Assert.Equal(["新的準備"], plugin.Preview.Setup);
        Assert.Equal(("上次發布時寫的", Convert.ToHexStringLower(SHA256.HashData(published))), (plugin.Notes, plugin.Sha256));
        Assert.Equal(published, File.ReadAllBytes(Path.Combine(folder, plugin.File)));
    }

    public static TheoryData<string, string?> BadPreviews()
    {
        static string Preview(string samples, string setup = "\"帳號和密碼\"") => $$"""{ "samples": [{{samples}}], "setup": [{{setup}}] }""";
        const string sample = """{ "title": "王小明 私訊你", "body": "好了" }""";
        return new()
        {
            { "沒有檔案", null },
            { "不是 JSON", "通知的樣子" },
            { "是 null", "null" },
            { "不認得的欄位", $$"""{ "samples": [{{sample}}], "setup": [], "prepare": [] }""" },
            { "沒有 setup", $$"""{ "samples": [{{sample}}] }""" },
            { "沒有 body", Preview("""{ "title": "王小明 私訊你" }""") },
            { "範例是 null", Preview("null") },
            { "0 則範例", Preview("") },
            { "4 則範例", Preview(string.Join(',', Enumerable.Repeat(sample, 4))) },
            { "5 項要準備的", Preview(sample, string.Join(',', Enumerable.Repeat("\"帳號\"", 5))) },
            { "標題空白", Preview("""{ "title": " ", "body": "好了" }""") },
            { "標題太長", Preview($$"""{ "title": "{{new string('長', 101)}}", "body": "" }""") },
            { "內文太長", Preview($$"""{ "title": "王小明", "body": "{{new string('長', 201)}}" }""") },
            { "要準備的太長", Preview(sample, $"\"{new string('長', 101)}\"") },
            { "要準備的空白", Preview(sample, "\"\"") },
            { "看不見的字", Preview("""{ "title": "王小明\u202E", "body": "" }""") },
        };
    }

    [Theory]
    [MemberData(nameof(BadPreviews))]
    public async Task PreviewThatIsNotRight_StopsTheRelease(string name, string? preview)
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n", preview);
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));

        Assert.True(error.Message.Contains(Path.Combine(Repo, "src", "Mattermost", "preview.json"), StringComparison.Ordinal), $"{name}：{error.Message}");
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task NewerVersion_WithoutChangelog_StopsTheRelease()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.2.0", "## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));

        Assert.Contains("CHANGELOG.md", error.Message);
        Assert.Contains("0.2.0", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    // .pdb 會記下編譯這台電腦的資料夾路徑。版本沒變的插件沿用上次發布的檔案，一樣會再公開一次，所以也要檢查
    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.1.0")]
    public async Task PluginContainingTheMaintainersAccount_StopsTheRelease(string version)
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        _withBuildPath = "mattermost";
        AddPlugin("Mattermost", "mattermost", version, "## 0.2.0\n修正私訊有時候不跳通知\n\n## 0.1.0\n第一版\n");
        Publish(4, ("Mattermost", "mattermost", "0.1.0", "第一版"));

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(), _maintainer));

        Assert.Contains("這台電腦", error.Message);
        Assert.Contains($"Mattermost-{version}.dnplugin", error.Message);
        Assert.Contains("Mattermost.pdb", error.Message);
        Assert.False(Directory.Exists(Output));
    }

    [Fact]
    public async Task ReleaseFolderThatAlreadyExists_IsNotOverwritten()
    {
        var publicKey = Commands().Keygen(KeyPath, Password);
        AddPlugin("Mattermost", "mattermost", "0.1.0", "## 0.1.0\n第一版\n");
        var folder = Directory.CreateDirectory(Path.Combine(Output, Today)).FullName;
        File.WriteAllText(Path.Combine(folder, "plugin-index.json"), "原本的");

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands(trusted: [publicKey]).ReleaseAsync(Options(first: true), _maintainer));

        Assert.Equal("原本的", File.ReadAllText(Path.Combine(folder, "plugin-index.json")));
    }

    [Fact]
    public async Task CheckPublished_ConfirmsSerialAndEveryFile()
    {
        Publish(5, ("Mattermost", "mattermost", "0.2.0", "第二版"));

        await Commands().CheckPublishedAsync(FakeReleases.Source, 5);

        Assert.Contains(FakeReleases.TagOf(5), _output.ToString());
        var wrong = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands().CheckPublishedAsync(FakeReleases.Source, 6));
        Assert.Contains("5", wrong.Message);

        _releases.Fail(PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(5), "Mattermost-0.2.0.dnplugin"), HttpStatusCode.NotFound);
        var missing = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Commands().CheckPublishedAsync(FakeReleases.Source, 5));
        Assert.Contains("Mattermost-0.2.0.dnplugin", missing.Message);
    }

    // 打包的子程序印一行 JSON 給發布的父程序讀。插件的建構式也可能印東西
    [Fact]
    public void PackedPluginDescription_SurvivesTheChildProcessOutput()
    {
        var packed = new PackedPlugin(@"C:\out\Mattermost-0.2.0.dnplugin", "私訊、提到你和頻道的新訊息", "M4 4h16v12H9l-5 4z", "#1E325C");
        var line = ProjectPacker.Describe(packed);

        Assert.True(line.All(char.IsAscii), "中文要轉成 \\u，主控台用哪一種編碼都讀得懂");
        Assert.Equal(packed, ProjectPacker.ReadDescription($"插件印的東西\r\n{line}\r\n", "Mattermost.csproj"));
        Assert.ThrowsAny<InvalidOperationException>(() => ProjectPacker.ReadDescription("dotnet 的訊息\n", "Mattermost.csproj"));
        Assert.ThrowsAny<InvalidOperationException>(() => ProjectPacker.ReadDescription("", "Mattermost.csproj"));
    }

    private ReleaseProgress Progress() => ReleaseProgress.Read(Output)!;

    private ReleaseCommands Commands(IReadOnlyList<byte[]>? trusted = null, FakePublisher? publisher = null) => new(
        new Downloader(TimeProvider.System, "DeskNotifier-Release/test", _releases),
        _output,
        new StepBoard(_output, _time, isLive: false),
        [.. (trusted ?? []).Select(k => (ReadOnlyMemory<byte>)k), .. _releases.Keys],
        Pack,
        _time,
        publisher ?? _publisher,
        [ThisComputer]);

    private ReleaseOptions Options(bool first = false, IReadOnlyList<string>? drop = null, bool publish = false) =>
        new(Repo, KeyPath, Output, FakeReleases.Source, first, drop ?? [], publish);

    // 插件 repo 裡的一個插件：src/{folder}/{folder}.csproj、CHANGELOG.md 和 preview.json
    private void AddPlugin(string folder, string id, string version, string? changelog = null, string? preview = GoodPreview)
    {
        var source = Directory.CreateDirectory(Path.Combine(Repo, "src", folder)).FullName;
        var project = Path.Combine(source, $"{folder}.csproj");
        File.WriteAllText(project, "<Project />");
        if (changelog is not null) File.WriteAllText(Path.Combine(source, "CHANGELOG.md"), $"# {folder}\n\n{changelog}");
        if (preview is not null) File.WriteAllText(Path.Combine(source, "preview.json"), preview);
        _sources[Path.GetFullPath(project)] = (id, version);
    }

    // 代替 dotnet publish 加打包：照 AddPlugin 記下的識別碼和版本產生插件檔
    private PackedPlugin Pack(string project, string output)
    {
        _packed++;
        var (id, version) = _sources[Path.GetFullPath(project)];
        var name = Path.GetFileNameWithoutExtension(project);
        Directory.CreateDirectory(output);
        var path = Path.Combine(output, $"{name}-{version}.dnplugin");
        File.WriteAllBytes(path, Package(id, version, name));
        return new PackedPlugin(path, $"{id} 的說明", null, null);
    }

    // 插件 repo 裡的資料夾名稱，也是插件檔名的開頭
    private static string Folder(string id) => id switch { "mattermost" => "Mattermost", "mail2000" => "Mail2000", _ => id };

    private byte[] Package(string id, string version, string name)
    {
        var package = PluginInstallerTests.PackageBytes(version, id, name);
        if (id != _withBuildPath) return package;

        using var stream = new MemoryStream();
        stream.Write(package);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("Mattermost.pdb").Open()))
            writer.Write($$$"""{"documents":{"C:\\Users\\{{{ThisComputer}}}\\repo\\*":"https://example.com/*"}}""");

        return stream.ToArray();
    }

    /// <summary>發布一個已經存在的 Release，插件檔也放上去。</summary>
    /// <returns>最後一個插件檔。</returns>
    private byte[] Publish(long serial, params (string Name, string Id, string Version, string Notes)[] plugins) =>
        PublishTagged(serial, FakeReleases.TagOf(serial), plugins);

    private byte[] PublishTagged(long serial, string tag, params (string Name, string Id, string Version, string Notes)[] plugins)
    {
        var bytes = Array.Empty<byte>();
        var entries = new List<JsonObject>();
        foreach (var (name, id, version, notes) in plugins)
        {
            var file = $"{Folder(id)}-{version}.dnplugin";
            bytes = Package(id, version, name);
            var entry = FakeReleases.Plugin(id, version, sha256: Convert.ToHexStringLower(SHA256.HashData(bytes)), size: bytes.Length);
            entry["name"] = name;
            entry["notes"] = notes;
            entry["file"] = file;
            entries.Add(entry);
            _releases.Serve(PluginReleases.FileAddress(FakeReleases.Source, tag, file), bytes);
        }

        _releases.PublishTagged(serial, tag, [.. entries]);
        return bytes;
    }

    private static FakeTimeProvider InUtcPlus8(DateTimeOffset now)
    {
        var time = new FakeTimeProvider(now);
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        return time;
    }

    private static PluginIndex ReadIndex(string folder, byte[] publicKey) => PluginIndex.Read(
        File.ReadAllBytes(Path.Combine(folder, "plugin-index.json")),
        File.ReadAllBytes(Path.Combine(folder, "plugin-index.json.sig")),
        FakeReleases.Source,
        [publicKey]);
}
