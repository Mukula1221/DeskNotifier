using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public sealed class PluginUpdatesOfferTests : IDisposable
{
    private readonly UpdatesHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private async Task<PluginOffer?> OfferOf(string id) => (await _harness.CreateCheckedAsync()).Offers().SingleOrDefault(o => o.Latest.Id == id);

    [Fact]
    public async Task AnInstalledPlugin_WithANewerVersion_CanBeUpdated()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        var offer = Assert.Single(updates.Offers());

        Assert.Equal(JobKind.Update, offer.Kind);
        Assert.Equal(new Version(0, 1, 0), offer.Current);
        Assert.Equal(new Version(0, 2, 0), offer.Latest.Version);
        Assert.Equal(OfferState.Available, offer.State);
        Assert.Equal(1, updates.UpdateCount);
    }

    [Fact]
    public async Task AManuallyPlacedPlugin_IsNotUpdated_NorOfferedForInstall()
    {
        _harness.Install("mattermost", "0.1.0", manual: true);
        _harness.Publish(5, ("mattermost", "0.2.0"));

        Assert.Null(await OfferOf("mattermost"));
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.3.0")]
    public async Task APluginWaitingForARestart_WithTheSameOrNewerVersion_IsNotUpdated(string pending)
    {
        _harness.Install("mattermost", "0.1.0", pending: pending);
        _harness.Publish(5, ("mattermost", "0.2.0"));

        Assert.Null(await OfferOf("mattermost"));
    }

    [Fact]
    public async Task APluginWaitingForARestart_WithAnOlderVersion_CanBeUpdated()
    {
        _harness.Install("mattermost", "0.1.0", pending: "0.1.5");
        _harness.Publish(5, ("mattermost", "0.2.0"));

        var offer = await OfferOf("mattermost");

        Assert.Equal(OfferState.Available, offer!.State);
        Assert.Equal(new Version(0, 1, 0), offer.Current);
    }

    [Fact]
    public async Task ANewInstallWaitingForARestart_IsNeitherUpdatedNorOffered()
    {
        _harness.Install("mattermost", null, pending: "0.2.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));

        Assert.Null(await OfferOf("mattermost"));
    }

    [Fact]
    public async Task APluginBeingRemoved_IsNeitherUpdatedNorOffered()
    {
        _harness.Install("mattermost", "0.1.0", removing: true);
        _harness.Publish(5, ("mattermost", "0.2.0"));

        Assert.Null(await OfferOf("mattermost"));
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.3.0")]
    public async Task APluginAlreadyAtOrPastTheLatest_IsNotUpdated(string current)
    {
        _harness.Install("mattermost", current);
        _harness.Publish(5, ("mattermost", "0.2.0"));

        Assert.Null(await OfferOf("mattermost"));
    }

    [Fact]
    public async Task APluginThatIsNotInstalled_CanBeInstalled()
    {
        _harness.Publish(5, ("mail2000", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        var offer = Assert.Single(updates.Offers());

        Assert.Equal(JobKind.Install, offer.Kind);
        Assert.Null(offer.Current);
        Assert.Equal(OfferState.Available, offer.State);
        Assert.Equal(0, updates.UpdateCount);
    }

    [Fact]
    public async Task AVersionNeedingANewerApp_IsShownButNotCounted()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, _harness.Plugin(5, "mattermost", "0.3.0", minimumHostVersion: "0.5.0"));
        var updates = await _harness.CreateCheckedAsync();

        Assert.Equal(OfferState.NeedsNewerHost, Assert.Single(updates.Offers()).State);
        Assert.Equal(0, updates.UpdateCount);
    }

    [Fact]
    public void NoIndex_NoOffers()
    {
        _harness.Install("mattermost", "0.1.0");

        var updates = _harness.Create();

        Assert.Empty(updates.Offers());
        Assert.Equal(0, updates.UpdateCount);
    }

    [Fact]
    public async Task FoundNothing_IsFalse_WhenTheUsersCheckFindsAnUpdate()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = _harness.Create();

        await updates.CheckAsync(byUser: true);

        Assert.False(updates.FoundNothing);
    }

    [Fact]
    public async Task FoundNothing_IgnoresPluginsThatCanOnlyBeInstalled()
    {
        _harness.Publish(5, ("mail2000", "0.2.0"));
        var updates = _harness.Create();

        await updates.CheckAsync(byUser: true);

        Assert.True(updates.FoundNothing);
    }

    private static CandidateResult Result(string id, string? firstVersion, bool firstLoaded, string? reason, string? loadedVersion = null, bool hasFallback = true)
    {
        var folder = new Plugins.Packages.PluginFolder("x", "DemoPlugin");
        var candidate = new PluginCandidate(
            folder, hasFallback ? folder : null, id, id, firstVersion is null ? null : Version.Parse(firstVersion), hasFallback ? new Version(0, 1, 0) : null);
        var loaded = loadedVersion is null ? null : new PluginInfo(id, id, "", Version.Parse(loadedVersion), new Version(0, 1, 0), "", "");
        return new CandidateResult(candidate, firstLoaded, firstLoaded ? null : "整句說明", loaded, reason);
    }

    [Fact]
    public async Task AnUpdateThatFailedToLoad_IsNotOfferedAgain()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: false, "插件建立時出錯", loadedVersion: "0.1.0")]);

        var offer = Assert.Single(updates.Offers());
        Assert.Equal(OfferState.LoadFailed, offer.State);
        Assert.Equal("插件建立時出錯", offer.Problem);
        Assert.Equal(0, updates.UpdateCount);
    }

    [Fact]
    public async Task ANewInstallThatFailedToLoad_IsShownWithItsReason()
    {
        _harness.Publish(5, ("mail2000", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        updates.RecordLoadResults([Result("mail2000", "0.2.0", firstLoaded: false, reason: null, hasFallback: false)]);

        var offer = Assert.Single(updates.Offers());
        Assert.Equal(JobKind.Install, offer.Kind);
        Assert.Equal(OfferState.LoadFailed, offer.State);
        Assert.Equal("檔案壞了，詳細內容在 log", offer.Problem);
    }

    [Fact]
    public async Task LoadFailures_AreOnlyRecordedForQueuedVersionsOfIndexedPlugins()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();

        updates.RecordLoadResults(
        [
            // 現在用的那一份載入失敗，不是排隊的新版
            Result("mattermost", null, firstLoaded: false, "插件建立時出錯", hasFallback: false),
            Result("someone-else", "0.2.0", firstLoaded: false, "插件建立時出錯"),
        ]);

        Assert.Equal(OfferState.Available, Assert.Single(updates.Offers()).State);
        Assert.Empty(updates.State.FailedVersions);
    }

    [Fact]
    public async Task ALoadFailure_IsForgotten_WhenTheIndexHasANewerVersion()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();
        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: false, "插件建立時出錯", loadedVersion: "0.1.0")]);

        _harness.Publish(6, ("mattermost", "0.2.1"));
        await updates.CheckAsync(byUser: false);

        Assert.Equal(OfferState.Available, Assert.Single(updates.Offers()).State);
    }

    [Fact]
    public async Task ALoadFailure_IsForgotten_WhenTheSameVersionLoadsLater()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();
        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: false, "插件建立時出錯", loadedVersion: "0.1.0")]);

        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: true, reason: null, loadedVersion: "0.2.0")]);

        Assert.Empty(updates.State.FailedVersions);
    }

    [Fact]
    public async Task ALoadFailure_IsForgotten_WhenThePluginIsRemoved()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();
        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: false, "插件建立時出錯", loadedVersion: "0.1.0")]);

        updates.Forget("mattermost");

        Assert.Empty(updates.State.FailedVersions);
    }

    [Fact]
    public async Task ALoadFailure_IsForgotten_WhenTheUserTriesAgain()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Publish(5, ("mattermost", "0.2.0"));
        var updates = await _harness.CreateCheckedAsync();
        updates.RecordLoadResults([Result("mattermost", "0.2.0", firstLoaded: false, "插件建立時出錯", loadedVersion: "0.1.0")]);

        updates.Download("mattermost");
        await Eventually.Done(updates.LastWork);

        Assert.Empty(updates.State.FailedVersions);
        Assert.Contains(_harness.Installer!.Pending, p => p.Id == "mattermost" && p.Version == new Version(0, 2, 0));
    }

    [Fact]
    public void Installed_ListsEveryRecordInThePluginsFile()
    {
        _harness.Install("mattermost", "0.1.0");
        _harness.Install("mail2000", null, pending: "0.2.0");
        _harness.Create();

        Assert.Equal(["mattermost", "mail2000"], _harness.Installer!.Installed.Select(p => p.Id));
    }
}
