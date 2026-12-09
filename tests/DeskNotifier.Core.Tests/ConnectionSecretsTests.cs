using DeskKit.Core.Storage;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Tests;

public sealed class ConnectionSecretsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly TestSecretStore _store = new();
    private readonly FileLog _log;

    public ConnectionSecretsTests() => _log = new FileLog(_folder.FullName, TimeProvider.System);

    public void Dispose() => _folder.Delete(recursive: true);

    private string LogText => string.Join('\n', Directory.GetFiles(_folder.FullName, "*.log").Select(File.ReadAllText));

    [Fact]
    public void DeleteAll_KeepsAConnectionWithALongerId()
    {
        _store.Write("connection/demo/password", "甲");
        _store.Write("connection/demo2/password", "乙");

        var allDeleted = new ConnectionSecrets(_store, _log).DeleteAll("demo", ["demo"]);

        Assert.True(allDeleted);
        Assert.Equal(["connection/demo2/password"], _store.Names);
    }

    [Fact]
    public void DeleteAll_OneFails_DeletesTheRest_AndReturnsFalse()
    {
        _store.Write("connection/a/password", "甲");
        _store.Write("connection/b/password", "乙");
        _store.FailsToDelete = name => name.StartsWith("connection/a/", StringComparison.Ordinal);

        var allDeleted = new ConnectionSecrets(_store, _log).DeleteAll("p", ["a", "b"]);

        Assert.False(allDeleted);
        Assert.Equal(["connection/a/password"], _store.Names);
        Assert.Contains("插件 p", LogText, StringComparison.Ordinal);
    }
}
