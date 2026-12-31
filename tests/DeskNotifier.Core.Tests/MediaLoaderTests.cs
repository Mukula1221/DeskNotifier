using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginProtocol;

namespace DeskNotifier.Core.Tests;

public class MediaLoaderTests
{
    private readonly List<string> _asked = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MediaLoader Create(long maxBytes = 1000, Func<string, Task<LoadedImage?>>? load = null) => new((connection, reference, _) =>
    {
        _asked.Add($"{connection}/{reference}");
        return load?.Invoke(reference) ?? Task.FromResult<LoadedImage?>(new LoadedImage(new ImagePixels(1, 1, new byte[400]), "png"));
    }, maxBytes);

    [Fact]
    public async Task ImagesSeenBefore_AreNotLoadedAgain_UntilThereIsNoRoom()
    {
        var loader = Create();
        Assert.Null(loader.Find("a", "1"));

        await loader.LoadAsync("a", "1", Ct);
        await loader.LoadAsync("a", "1", Ct);
        await loader.LoadAsync("b", "1", Ct);
        Assert.NotNull(loader.Find("a", "1"));

        // 放不下第三張，丟掉最久沒看的 b
        await loader.LoadAsync("a", "3", Ct);

        Assert.Equal(["a/1", "b/1", "a/3"], _asked);
        Assert.NotNull(loader.Find("a", "1"));
        Assert.Null(loader.Find("b", "1"));
    }

    [Fact]
    public async Task ImagesThatFail_AreTriedAgainNextTime()
    {
        var loader = Create(load: _ => Task.FromResult<LoadedImage?>(null));

        Assert.Null(await loader.LoadAsync("a", "1", Ct));
        Assert.Null(await loader.LoadAsync("a", "1", Ct));

        Assert.Equal(2, _asked.Count);
    }

    [Fact]
    public async Task OnlyThreeAtOnce()
    {
        var release = new TaskCompletionSource<LoadedImage?>();
        var loader = Create(load: _ => release.Task);

        var loading = Enumerable.Range(0, 5).Select(i => loader.LoadAsync("a", $"{i}", Ct)).ToList();
        Assert.Equal(3, _asked.Count);
        release.SetResult(null);
        await Task.WhenAll(loading);

        Assert.Equal(5, _asked.Count);
    }
}
